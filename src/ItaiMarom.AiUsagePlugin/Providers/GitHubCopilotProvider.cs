using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// GitHub Copilot, experimental local sign-in provider: reads the token of the GitHub CLI (gh) sign-in on
/// this computer (read only, in memory for the request only) or GH_TOKEN / GITHUB_TOKEN when set, and calls
/// the GitHub Copilot user endpoint the Copilot clients use. No AI API key is needed; the token is never
/// stored by the plugin, written to logs or copied into configuration. The endpoint is unofficial and may
/// change without notice.
/// </summary>
internal sealed class GitHubCopilotProvider : IUsageProvider
{
	public const string ProviderId = "github-copilot";

	public const string UsageUrl = "https://api.github.com/copilot_internal/user";

	private static readonly TimeSpan _ghTimeout = TimeSpan.FromSeconds(10);

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public GitHubCopilotProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
	{
		_httpClientFactory = httpClientFactory;
		_time = time;
	}

	public string Id => ProviderId;

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		var (token, failure) = await ReadTokenAsync(cancellationToken).ConfigureAwait(false);
		if (token is null)
		{
			return failure ?? ProviderUsageResult.Failed(FailureCategory.Authentication, "copilot-sign-in-required");
		}

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(UsageUrl));
		request.Headers.Authorization = new AuthenticationHeaderValue("token", token);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);

		if (!response.Succeeded)
		{
			return response.Failure == FailureCategory.Authentication
				? ProviderUsageResult.Failed(FailureCategory.Authentication, "copilot-sign-in-required")
				: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
		}

		return ParseUsage(response.Json!.RootElement);
	}

	internal static async Task<(string? Token, ProviderUsageResult? Failure)> ReadTokenAsync(CancellationToken cancellationToken)
	{
		if (LocalSignIn.Env("GH_TOKEN") is { Length: > 0 } ghToken && CodexProvider.IsHeaderSafe(ghToken))
		{
			return (ghToken, null);
		}

		if (LocalSignIn.Env("GITHUB_TOKEN") is { Length: > 0 } githubToken && CodexProvider.IsHeaderSafe(githubToken))
		{
			return (githubToken, null);
		}

		var started = false;
		foreach (var binary in GhCandidates())
		{
			var output = await LocalSignIn
				.RunAsync(binary, ["auth", "token", "--hostname", "github.com"], null, _ghTimeout, cancellationToken)
				.ConfigureAwait(false);
			if (!output.Started)
			{
				continue;
			}

			started = true;
			if (output.TimedOut)
			{
				return (null, ProviderUsageResult.Failed(FailureCategory.Network, "copilot-gh-timeout"));
			}

			if (output.ExitCode != 0)
			{
				return (null, ProviderUsageResult.Failed(FailureCategory.Authentication, "copilot-sign-in-required"));
			}

			var token = output.StandardOutput.Trim();
			if (token.Length == 0 || !CodexProvider.IsHeaderSafe(token))
			{
				return (null, ProviderUsageResult.Failed(FailureCategory.Authentication, "copilot-sign-in-required"));
			}

			return (token, null);
		}

		return (null, ProviderUsageResult.Failed(
			FailureCategory.Configuration,
			started ? "copilot-gh-failed" : "copilot-gh-not-found"));
	}

	private static List<string> GhCandidates()
	{
		if (LocalSignIn.Env("GH_BIN") is { Length: > 0 } configured)
		{
			return [LocalSignIn.ExpandHome(configured)];
		}

		var executable = OperatingSystem.IsWindows() ? "gh.exe" : "gh";
		var candidates = new List<string> { executable };
		if (OperatingSystem.IsWindows())
		{
			foreach (var folder in new[]
			{
				Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
				Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
			})
			{
				if (!string.IsNullOrEmpty(folder))
				{
					candidates.Add(Path.Combine(folder, "GitHub CLI", executable));
				}
			}
		}
		else
		{
			candidates.Add("/opt/homebrew/bin/gh");
			candidates.Add("/usr/local/bin/gh");
			candidates.Add("/usr/bin/gh");
		}

		return candidates;
	}

	internal static ProviderUsageResult ParseUsage(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-usage");
		}

		var inventory = new List<InventoryItem>();
		string? plan = null;
		if (root.TryGetProperty("copilot_plan", out var planElement) &&
			planElement.ValueKind == JsonValueKind.String &&
			planElement.GetString() is { Length: > 0 } planValue)
		{
			plan = planValue;
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.Plan()), planValue));
		}

		DateTimeOffset? resetsAt = null;
		if (root.TryGetProperty("quota_reset_date_utc", out var resetUtc) && ProviderHttp.ReadTimestamp(resetUtc) is { } absoluteReset)
		{
			resetsAt = absoluteReset;
		}
		else if (root.TryGetProperty("quota_reset_date", out var resetDate) && ProviderHttp.ReadTimestamp(resetDate) is { } dateReset)
		{
			resetsAt = dateReset;
		}

		if (!root.TryGetProperty("quota_snapshots", out var snapshots) || snapshots.ValueKind != JsonValueKind.Object)
		{
			return plan is null
				? ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-usage")
				: ProviderUsageResult.Success([], inventory);
		}

		var metrics = new List<MetricSnapshot>();
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		var window = LocalizedTexts.Resolve(Strings.Providers.GitHubCopilot.WindowMonthly());
		AddSnapshot(metrics, snapshots, "premium_interactions", LocalizedTexts.Resolve(Strings.Providers.GitHubCopilot.PremiumRequestsRemaining()), resetsAt, window, scope);
		AddSnapshot(metrics, snapshots, "chat", LocalizedTexts.Resolve(Strings.Providers.GitHubCopilot.ChatRequestsRemaining()), resetsAt, window, scope);
		AddSnapshot(metrics, snapshots, "completions", LocalizedTexts.Resolve(Strings.Providers.GitHubCopilot.CompletionsRemaining()), resetsAt, window, scope);
		return ProviderUsageResult.Success(metrics, inventory);
	}

	private static void AddSnapshot(
		List<MetricSnapshot> metrics,
		JsonElement snapshots,
		string property,
		string label,
		DateTimeOffset? resetsAt,
		string window,
		string scope)
	{
		if (!snapshots.TryGetProperty(property, out var snapshot) || snapshot.ValueKind != JsonValueKind.Object)
		{
			return;
		}

		if (snapshot.TryGetProperty("unlimited", out var unlimited) && unlimited.ValueKind == JsonValueKind.True)
		{
			return;
		}

		if (snapshot.TryGetProperty("has_quota", out var hasQuota) && hasQuota.ValueKind == JsonValueKind.False)
		{
			// The account's plan does not include this pool (for example premium requests under AI credits billing).
			return;
		}

		var remaining = ReadDecimal(snapshot, "remaining") ?? ReadDecimal(snapshot, "quota_remaining");
		var entitlement = ReadDecimal(snapshot, "entitlement");
		var percentRemaining = ReadDecimal(snapshot, "percent_remaining");
		if (remaining is null && entitlement is null && percentRemaining is null)
		{
			return;
		}

		decimal? value;
		decimal? limit;
		string unit;
		if (remaining is not null || entitlement is not null)
		{
			value = remaining;
			limit = entitlement;
			unit = "requests";
		}
		else
		{
			value = percentRemaining;
			limit = null;
			unit = "%";
		}

		metrics.Add(new MetricSnapshot
		{
			Id = property,
			Label = label,
			Value = value,
			Limit = limit,
			Unit = unit,
			Direction = MetricDirection.Remaining,
			WindowLabel = window,
			ResetsAt = resetsAt,
			Scope = scope,
			LimitReached = remaining is not null
				? remaining <= 0m && (entitlement is null || entitlement > 0m)
				: percentRemaining <= 0m
		});
	}

	private static decimal? ReadDecimal(JsonElement parent, string property)
	{
		return parent.TryGetProperty(property, out var element) ? ProviderHttp.ReadDecimal(element) : null;
	}
}
