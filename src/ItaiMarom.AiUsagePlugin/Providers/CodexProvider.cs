using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Codex / ChatGPT plan, experimental local sign-in provider: reads the access token and account id the
/// Codex CLI already stores in its auth file (read only) and calls the ChatGPT usage endpoint the Codex CLI
/// uses for /status. No API key is needed and no credential is written or logged. The endpoint is not a
/// documented public API and may change without notice.
/// </summary>
internal sealed class CodexProvider : IUsageProvider
{
	public const string ProviderId = "codex";

	public const string UsageUrl = "https://chatgpt.com/backend-api/wham/usage";

	private const long FiveHourSeconds = 18000;

	private const long WeeklySeconds = 604800;

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public CodexProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
	{
		_httpClientFactory = httpClientFactory;
		_time = time;
	}

	public string Id => ProviderId;

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		if (await ReadAuthAsync(cancellationToken).ConfigureAwait(false) is not { } auth)
		{
			return ProviderUsageResult.Failed(FailureCategory.Authentication, "codex-sign-in-required");
		}

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(UsageUrl));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
		if (auth.AccountId is not null)
		{
			request.Headers.TryAddWithoutValidation("ChatGPT-Account-Id", auth.AccountId);
		}

		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);

		if (!response.Succeeded)
		{
			return response.Failure == FailureCategory.Authentication
				? ProviderUsageResult.Failed(FailureCategory.Authentication, "codex-sign-in-required")
				: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
		}

		return ParseUsage(response.Json!.RootElement, _time.GetUtcNow());
	}

	private static async Task<(string AccessToken, string? AccountId)?> ReadAuthAsync(CancellationToken cancellationToken)
	{
		var codexHome = LocalSignIn.Env("CODEX_HOME");
		if (codexHome is null)
		{
			var home = LocalSignIn.HomeDirectory();
			if (home.Length == 0)
			{
				return null;
			}

			codexHome = Path.Combine(home, ".codex");
		}

		var path = Path.Combine(codexHome, "auth.json");
		using var document = await LocalSignIn.ReadJsonFileAsync(path, cancellationToken).ConfigureAwait(false);
		if (document is null ||
			document.RootElement.ValueKind != JsonValueKind.Object ||
			!document.RootElement.TryGetProperty("tokens", out var tokens) ||
			tokens.ValueKind != JsonValueKind.Object ||
			!tokens.TryGetProperty("access_token", out var accessElement) ||
			accessElement.ValueKind != JsonValueKind.String ||
			accessElement.GetString() is not { Length: > 0 } accessToken)
		{
			return null;
		}

		string? accountId = null;
		if (tokens.TryGetProperty("account_id", out var accountElement) &&
			accountElement.ValueKind == JsonValueKind.String &&
			accountElement.GetString() is { Length: > 0 } stored &&
			IsHeaderSafe(stored))
		{
			accountId = stored;
		}

		accountId ??= AccountIdFromAccessToken(accessToken);
		return (accessToken, accountId);
	}

	/// <summary>Reads the ChatGPT account id from the access token's JWT claims when the caller has no stored id.</summary>
	internal static string? AccountIdFromAccessToken(string accessToken)
	{
		var parts = accessToken.Split('.');
		if (parts.Length != 3)
		{
			return null;
		}

		try
		{
			var payload = parts[1].Replace('-', '+').Replace('_', '/');
			payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
			using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object)
			{
				return null;
			}

			var candidate = ClaimString(root, "chatgpt_account_id");
			if (candidate is null &&
				root.TryGetProperty("https://api.openai.com/auth", out var auth) &&
				auth.ValueKind == JsonValueKind.Object)
			{
				candidate = ClaimString(auth, "chatgpt_account_id");
			}

			return IsHeaderSafe(candidate) ? candidate : null;
		}
		catch (Exception exception) when (exception is FormatException or JsonException or ArgumentException)
		{
			return null;
		}
	}

	internal static bool IsHeaderSafe(string? value)
	{
		if (string.IsNullOrEmpty(value) || value.Length > 8192)
		{
			return false;
		}

		foreach (var c in value)
		{
			if (c < 0x21 || c > 0x7e)
			{
				return false;
			}
		}

		return true;
	}

	private static string? ClaimString(JsonElement parent, string property)
	{
		return parent.TryGetProperty(property, out var element) &&
			element.ValueKind == JsonValueKind.String &&
			element.GetString() is { Length: > 0 } value
			? value
			: null;
	}

	internal static ProviderUsageResult ParseUsage(JsonElement root, DateTimeOffset now)
	{
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("rate_limit", out var rateLimit) ||
			rateLimit.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-usage");
		}

		var inventory = new List<InventoryItem>();
		if (root.TryGetProperty("plan_type", out var planElement) &&
			planElement.ValueKind == JsonValueKind.String &&
			planElement.GetString() is { Length: > 0 } plan)
		{
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.Plan()), plan));
		}

		var limitReached = rateLimit.TryGetProperty("limit_reached", out var reachedElement) && reachedElement.ValueKind == JsonValueKind.True;
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		var metrics = new List<MetricSnapshot>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		AddWindow(metrics, seen, rateLimit, "primary_window", "primary", string.Empty, null, LocalizedTexts.Resolve(Strings.Providers.Codex.PrimaryWindow()), limitReached, now, scope);
		AddWindow(metrics, seen, rateLimit, "secondary_window", "secondary", string.Empty, null, LocalizedTexts.Resolve(Strings.Providers.Codex.SecondaryWindow()), limitReached, now, scope);

		if (root.TryGetProperty("additional_rate_limits", out var additional) && additional.ValueKind == JsonValueKind.Array)
		{
			foreach (var extra in additional.EnumerateArray())
			{
				if (extra.ValueKind != JsonValueKind.Object ||
					!extra.TryGetProperty("limit_name", out var nameElement) ||
					nameElement.ValueKind != JsonValueKind.String ||
					nameElement.GetString() is not { Length: > 0 } limitName ||
					!extra.TryGetProperty("rate_limit", out var extraLimit) ||
					extraLimit.ValueKind != JsonValueKind.Object)
				{
					continue;
				}

				var slug = ClaudeCodeProvider.ModelSlug(limitName);
				var extraReached = extraLimit.TryGetProperty("limit_reached", out var extraReachedElement) &&
					extraReachedElement.ValueKind == JsonValueKind.True;
				AddWindow(metrics, seen, extraLimit, "primary_window", "primary", "extra." + slug + ".", limitName, LocalizedTexts.Resolve(Strings.Providers.Codex.PrimaryWindow()), extraReached, now, scope);
				AddWindow(metrics, seen, extraLimit, "secondary_window", "secondary", "extra." + slug + ".", limitName, LocalizedTexts.Resolve(Strings.Providers.Codex.SecondaryWindow()), extraReached, now, scope);
			}
		}

		return ProviderUsageResult.Success(metrics, inventory);
	}

	private static void AddWindow(
		List<MetricSnapshot> metrics,
		HashSet<string> seen,
		JsonElement rateLimit,
		string property,
		string slot,
		string idPrefix,
		string? limitName,
		string fallbackLabel,
		bool rateLimitReached,
		DateTimeOffset now,
		string scope)
	{
		if (!rateLimit.TryGetProperty(property, out var window) ||
			window.ValueKind != JsonValueKind.Object ||
			!window.TryGetProperty("used_percent", out var percentElement) ||
			ProviderHttp.ReadDecimal(percentElement) is not { } percent ||
			percent < 0m)
		{
			return;
		}

		var windowSeconds = window.TryGetProperty("limit_window_seconds", out var secondsElement)
			? ProviderHttp.ReadLong(secondsElement)
			: null;
		string suffix;
		string label;
		if (windowSeconds == FiveHourSeconds)
		{
			suffix = "five_hour";
			label = LocalizedTexts.Resolve(Strings.Providers.Codex.FiveHour());
		}
		else if (windowSeconds == WeeklySeconds)
		{
			suffix = "weekly";
			label = LocalizedTexts.Resolve(Strings.Providers.Codex.Weekly());
		}
		else
		{
			suffix = slot;
			label = fallbackLabel;
		}

		if (limitName is not null)
		{
			label = LocalizedTexts.Resolve(Strings.Providers.Codex.ExtraLimit(
				MacroDeck.Localization.LocalizedText.FromLiteral(limitName),
				MacroDeck.Localization.LocalizedText.FromLiteral(label)));
		}

		var id = idPrefix + suffix;
		if (!seen.Add(id))
		{
			id = idPrefix + slot;
			if (!seen.Add(id))
			{
				return;
			}
		}

		DateTimeOffset? resetsAt = null;
		if (window.TryGetProperty("reset_at", out var resetElement) &&
			ProviderHttp.ReadTimestamp(resetElement) is { } absoluteReset &&
			absoluteReset > now.AddMinutes(-1))
		{
			resetsAt = absoluteReset;
		}
		else if (window.TryGetProperty("reset_after_seconds", out var afterElement) &&
			ProviderHttp.ReadLong(afterElement) is > 0 and var afterSeconds)
		{
			resetsAt = now.AddSeconds(afterSeconds);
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
			Period = windowSeconds == FiveHourSeconds
				? MetricPeriod.RollingFiveHours
				: windowSeconds == WeeklySeconds ? MetricPeriod.Weekly : MetricPeriod.None,
			ResetsAt = resetsAt,
			Scope = scope,
			LimitReached = rateLimitReached || percent >= 100m
		});
	}
}
