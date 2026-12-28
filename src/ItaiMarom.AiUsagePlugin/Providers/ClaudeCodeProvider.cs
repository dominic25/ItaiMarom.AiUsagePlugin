using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using MacroDeck.Localization;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Claude Code, experimental local sign-in provider: uses the OAuth token Claude Code already stores on
/// this computer (credential file or macOS Keychain, read only) and calls Anthropic's OAuth usage endpoint.
/// No API key is needed. The endpoint is not a documented public API and the credential is never refreshed
/// or written by this plugin; when the token expires, signing in with Claude Code again refreshes it.
/// </summary>
internal sealed class ClaudeCodeProvider : IUsageProvider
{
	public const string ProviderId = "claude-code";

	public const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";

	public const string OAuthBeta = "oauth-2025-04-20";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public ClaudeCodeProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
	{
		_httpClientFactory = httpClientFactory;
		_time = time;
	}

	public string Id => ProviderId;

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		if (await ReadAccessTokenAsync(_time.GetUtcNow(), cancellationToken).ConfigureAwait(false) is not { } token)
		{
			return ProviderUsageResult.Failed(FailureCategory.Authentication, "claude-code-sign-in-required");
		}

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(UsageUrl));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		request.Headers.TryAddWithoutValidation("anthropic-beta", OAuthBeta);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);

		if (!response.Succeeded)
		{
			return response.Failure == FailureCategory.Authentication
				? ProviderUsageResult.Failed(FailureCategory.Authentication, "claude-code-sign-in-required")
				: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
		}

		return ParseUsage(response.Json!.RootElement);
	}

	private static async Task<string?> ReadAccessTokenAsync(DateTimeOffset now, CancellationToken cancellationToken)
	{
		var configDir = LocalSignIn.Env("CLAUDE_CONFIG_DIR") ?? Path.Combine(LocalSignIn.HomeDirectory(), ".claude");
		var path = Path.Combine(configDir, ".credentials.json");
		using (var document = await LocalSignIn.ReadJsonFileAsync(path, cancellationToken).ConfigureAwait(false))
		{
			if (TokenFrom(document?.RootElement, now) is { } token)
			{
				return token;
			}
		}

		if (!OperatingSystem.IsMacOS())
		{
			return null;
		}

		// Claude Code on macOS stores the same JSON in the login Keychain. Reading it never writes it.
		var output = await LocalSignIn.RunAsync(
			"security",
			["find-generic-password", "-s", "Claude Code-credentials", "-w"],
			null,
			TimeSpan.FromSeconds(4),
			cancellationToken).ConfigureAwait(false);
		if (!output.Started || output.ExitCode != 0 || string.IsNullOrWhiteSpace(output.StandardOutput))
		{
			return null;
		}

		try
		{
			using var keychain = JsonDocument.Parse(output.StandardOutput);
			return TokenFrom(keychain.RootElement, now);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static string? TokenFrom(JsonElement? root, DateTimeOffset now)
	{
		if (root is not { ValueKind: JsonValueKind.Object } document ||
			!document.TryGetProperty("claudeAiOauth", out var oauth) ||
			oauth.ValueKind != JsonValueKind.Object ||
			!oauth.TryGetProperty("accessToken", out var tokenElement) ||
			tokenElement.ValueKind != JsonValueKind.String ||
			tokenElement.GetString() is not { Length: > 0 } token)
		{
			return null;
		}

		if (oauth.TryGetProperty("expiresAt", out var expiresElement) &&
			ProviderHttp.ReadLong(expiresElement) is { } expiresAt &&
			expiresAt > 0 &&
			now.ToUnixTimeMilliseconds() >= expiresAt - 60_000)
		{
			return null;
		}

		return token;
	}

	internal static ProviderUsageResult ParseUsage(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-usage");
		}

		var hasKnownShape = root.TryGetProperty("limits", out _) ||
			root.TryGetProperty("five_hour", out _) ||
			root.TryGetProperty("seven_day", out _) ||
			root.TryGetProperty("seven_day_opus", out _) ||
			root.TryGetProperty("seven_day_sonnet", out _);
		if (!hasKnownShape)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-usage");
		}

		var metrics = new List<MetricSnapshot>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());

		if (root.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array)
		{
			foreach (var limit in limits.EnumerateArray())
			{
				if (limit.ValueKind != JsonValueKind.Object ||
					!limit.TryGetProperty("kind", out var kindElement) ||
					kindElement.ValueKind != JsonValueKind.String ||
					!limit.TryGetProperty("percent", out var percentElement) ||
					ProviderHttp.ReadDecimal(percentElement) is not { } percent ||
					percent < 0m)
				{
					continue;
				}

				var resetsAt = limit.TryGetProperty("resets_at", out var resetElement) ? ProviderHttp.ReadTimestamp(resetElement) : null;
				var kind = kindElement.GetString();
				if (kind == "session")
				{
					AddPercent(metrics, seen, "five_hour", LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.FiveHour()), percent, resetsAt, scope);
				}
				else if (kind == "weekly_all")
				{
					AddPercent(metrics, seen, "weekly", LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.Weekly()), percent, resetsAt, scope);
				}
				else if (kind == "weekly_scoped")
				{
					var modelName = ScopedModelName(limit);
					if (modelName is null)
					{
						continue;
					}

					AddPercent(
						metrics,
						seen,
						"weekly." + ModelSlug(modelName),
						LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.WeeklyModelLimit(LocalizedText.FromLiteral(modelName))),
						percent,
						resetsAt,
						scope);
				}
			}
		}

		AddTopLevel(metrics, seen, root, "five_hour", "five_hour", LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.FiveHour()), scope);
		AddTopLevel(metrics, seen, root, "seven_day", "weekly", LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.Weekly()), scope);
		AddTopLevel(
			metrics,
			seen,
			root,
			"seven_day_opus",
			"weekly.opus",
			LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.WeeklyModelLimit(LocalizedText.FromLiteral("Opus"))),
			scope);
		AddTopLevel(
			metrics,
			seen,
			root,
			"seven_day_sonnet",
			"weekly.sonnet",
			LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.WeeklyModelLimit(LocalizedText.FromLiteral("Sonnet"))),
			scope);
		return ProviderUsageResult.Success(metrics);
	}

	private static void AddTopLevel(
		List<MetricSnapshot> metrics,
		HashSet<string> seen,
		JsonElement root,
		string property,
		string id,
		string label,
		string scope)
	{
		if (!root.TryGetProperty(property, out var window) ||
			window.ValueKind != JsonValueKind.Object ||
			!window.TryGetProperty("utilization", out var utilizationElement) ||
			ProviderHttp.ReadDecimal(utilizationElement) is not { } utilization ||
			utilization < 0m)
		{
			return;
		}

		var resetsAt = window.TryGetProperty("resets_at", out var resetElement) ? ProviderHttp.ReadTimestamp(resetElement) : null;
		AddPercent(metrics, seen, id, label, utilization, resetsAt, scope);
	}

	private static void AddPercent(
		List<MetricSnapshot> metrics,
		HashSet<string> seen,
		string id,
		string label,
		decimal percent,
		DateTimeOffset? resetsAt,
		string scope)
	{
		if (!seen.Add(id))
		{
			return;
		}

		metrics.Add(new MetricSnapshot
		{
			Id = id,
			Label = label,
			Unit = "%",
			PercentUsed = percent,
			PercentIsSupplied = true,
			Direction = MetricDirection.Used,
			WindowLabel = label,
			ResetsAt = resetsAt,
			Scope = scope,
			LimitReached = percent >= 100m
		});
	}

	private static string? ScopedModelName(JsonElement limit)
	{
		if (!limit.TryGetProperty("scope", out var scope) || scope.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		if (scope.TryGetProperty("model", out var model) &&
			model.ValueKind == JsonValueKind.Object &&
			model.TryGetProperty("display_name", out var name) &&
			name.ValueKind == JsonValueKind.String &&
			name.GetString() is { Length: > 0 } displayName)
		{
			return displayName.Trim();
		}

		if (scope.TryGetProperty("surface", out var surface) &&
			surface.ValueKind == JsonValueKind.String &&
			surface.GetString() is { Length: > 0 } surfaceName)
		{
			return surfaceName.Trim();
		}

		return null;
	}

	internal static string ModelSlug(string text)
	{
		var builder = new StringBuilder(text.Length);
		foreach (var c in text.ToLowerInvariant())
		{
			if (char.IsLetterOrDigit(c) && c < 128)
			{
				builder.Append(c);
			}
			else if (builder.Length > 0 && builder[^1] != '-')
			{
				builder.Append('-');
			}
		}

		var result = builder.ToString().Trim('-');
		return result.Length == 0 ? "model" : result[..Math.Min(result.Length, 40)];
	}
}
