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
/// No API key is needed. An expired or missing access token is refreshed in memory with Claude Code's
/// public OAuth client; the credential file is never written by this plugin. When the refresh token is
/// also expired or rejected, signing in with Claude Code again is required. The endpoint is not a
/// documented public API.
/// </summary>
internal sealed class ClaudeCodeProvider : IUsageProvider
{
	public const string ProviderId = "claude-code";

	public const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";

	public const string OAuthBeta = "oauth-2025-04-20";

	public const string TokenUrl = "https://platform.claude.com/v1/oauth/token";

	// Claude Code's public OAuth client id; the token endpoint accepts refresh grants for it. Used only
	// to refresh the user's own refresh token in memory; the refreshed token is never written anywhere.
	private const string OAuthClientId = "9d1c250a-e61b-44d9-88ed-5944d1962f5e";

	private const long ExpiryLeewayMilliseconds = 60_000;

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;
	private readonly object _refreshGate = new();
	private string? _cachedAccessToken;
	private DateTimeOffset _cachedUntil;
	private string? _cachedRefreshToken;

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
		var now = _time.GetUtcNow();
		var credentials = await ReadCredentialsAsync(cancellationToken).ConfigureAwait(false);
		var resolved = await ResolveAccessTokenAsync(credentials, now, forceRefresh: false, cancellationToken).ConfigureAwait(false);
		if (!resolved.Succeeded)
		{
			return resolved.Failure!;
		}

		var result = await SendUsageAsync(resolved.Token!, cancellationToken).ConfigureAwait(false);
		if (!result.Succeeded &&
			result.Failure == FailureCategory.Authentication &&
			credentials?.RefreshToken is { Length: > 0 })
		{
			// A cached refreshed token may have been revoked before its lifetime ended; refresh once more.
			InvalidateCachedToken();
			var retry = await ResolveAccessTokenAsync(credentials, now, forceRefresh: true, cancellationToken).ConfigureAwait(false);
			if (retry.Succeeded)
			{
				result = await SendUsageAsync(retry.Token!, cancellationToken).ConfigureAwait(false);
			}
		}

		if (!result.Succeeded && result.Failure == FailureCategory.Authentication)
		{
			return ProviderUsageResult.Failed(FailureCategory.Authentication, "claude-code-sign-in-required");
		}

		return result;
	}

	private async Task<ProviderUsageResult> SendUsageAsync(string token, CancellationToken cancellationToken)
	{
		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(UsageUrl));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		request.Headers.TryAddWithoutValidation("anthropic-beta", OAuthBeta);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);

		if (!response.Succeeded)
		{
			return ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
		}

		return ParseUsage(response.Json!.RootElement);
	}

	private static async Task<ClaudeCredentials?> ReadCredentialsAsync(CancellationToken cancellationToken)
	{
		var configuredDir = LocalSignIn.Env("CLAUDE_CONFIG_DIR");
		var configDir = configuredDir;
		if (configDir is null)
		{
			var home = LocalSignIn.HomeDirectory();
			configDir = home.Length > 0 ? Path.Combine(home, ".claude") : null;
		}

		if (configDir is not null)
		{
			var path = Path.Combine(configDir, ".credentials.json");
			using var document = await LocalSignIn.ReadJsonFileAsync(path, cancellationToken).ConfigureAwait(false);
			if (CredentialsFrom(document?.RootElement) is { } credentials)
			{
				return credentials;
			}
		}

		// An explicit CLAUDE_CONFIG_DIR selects that credential folder only. The default macOS Claude
		// Code setup keeps its login in the login Keychain, so fall back there only when the dir is unset.
		if (configuredDir is not null || !OperatingSystem.IsMacOS())
		{
			return null;
		}

		// Claude Code on macOS stores the same JSON in the login Keychain. Reading it never writes it.
		var output = await LocalSignIn.RunAsync(
			"/usr/bin/security",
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
			return CredentialsFrom(keychain.RootElement);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static ClaudeCredentials? CredentialsFrom(JsonElement? root)
	{
		if (root is not { ValueKind: JsonValueKind.Object } document ||
			!document.TryGetProperty("claudeAiOauth", out var oauth) ||
			oauth.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		var accessToken = ReadString(oauth, "accessToken");
		var refreshToken = ReadString(oauth, "refreshToken");
		if (accessToken is null && refreshToken is null)
		{
			return null;
		}

		long? expiresAt = ReadLong(oauth, "expiresAt");
		long? refreshExpiresAt = ReadLong(oauth, "refreshTokenExpiresAt");
		return new ClaudeCredentials(
			accessToken,
			refreshToken,
			expiresAt is > 0 ? expiresAt : null,
			refreshExpiresAt is > 0 ? refreshExpiresAt : null);
	}

	private static string? ReadString(JsonElement parent, string property)
	{
		return parent.TryGetProperty(property, out var element) &&
			element.ValueKind == JsonValueKind.String &&
			element.GetString() is { Length: > 0 } value
			? value
			: null;
	}

	private static long? ReadLong(JsonElement parent, string property)
	{
		return parent.TryGetProperty(property, out var element) ? ProviderHttp.ReadLong(element) : null;
	}

	private async Task<TokenResolution> ResolveAccessTokenAsync(
		ClaudeCredentials? credentials,
		DateTimeOffset now,
		bool forceRefresh,
		CancellationToken cancellationToken)
	{
		if (credentials is null)
		{
			return new TokenResolution(null, ProviderUsageResult.Failed(FailureCategory.Authentication, "claude-code-sign-in-required"));
		}

		var nowMillis = now.ToUnixTimeMilliseconds();
		var accessToken = credentials.Value.AccessToken;
		var expiry = credentials.Value.ExpiresAt;
		if (!forceRefresh &&
			accessToken is { Length: > 0 } &&
			(expiry is null || nowMillis < expiry - ExpiryLeewayMilliseconds))
		{
			return new TokenResolution(accessToken, null);
		}

		var refreshToken = credentials.Value.RefreshToken;
		if (refreshToken is null)
		{
			return new TokenResolution(null, ProviderUsageResult.Failed(FailureCategory.Authentication, "claude-code-sign-in-required"));
		}

		if (credentials.Value.RefreshTokenExpiresAt is { } refreshExpiry && nowMillis >= refreshExpiry - ExpiryLeewayMilliseconds)
		{
			return new TokenResolution(null, ProviderUsageResult.Failed(FailureCategory.Authentication, "claude-code-sign-in-required"));
		}

		if (!forceRefresh)
		{
			lock (_refreshGate)
			{
				if (_cachedAccessToken is { Length: > 0 } cached &&
					_cachedUntil > now.AddSeconds(30) &&
					_cachedRefreshToken == refreshToken)
				{
					return new TokenResolution(cached, null);
				}
			}
		}

		using var request = ProviderHttp.JsonRequest(HttpMethod.Post, new Uri(TokenUrl));
		request.Content = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["grant_type"] = "refresh_token",
			["refresh_token"] = refreshToken,
			["client_id"] = OAuthClientId
		});
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);
		if (!response.Succeeded)
		{
			return response.Failure is FailureCategory.Rejected or FailureCategory.Entitlement or FailureCategory.Authentication
				? new TokenResolution(null, ProviderUsageResult.Failed(FailureCategory.Authentication, "claude-code-sign-in-required"))
				: new TokenResolution(null, ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter));
		}

		var root = response.Json!.RootElement;
		if (root.ValueKind != JsonValueKind.Object ||
			ReadString(root, "access_token") is not { Length: > 0 } refreshed)
		{
			return new TokenResolution(null, ProviderUsageResult.Failed(FailureCategory.Authentication, "claude-code-sign-in-required"));
		}

		var expiresIn = ReadLong(root, "expires_in") is { } seconds
			? TimeSpan.FromSeconds(Math.Clamp(seconds, 60, 86400))
			: TimeSpan.FromMinutes(50);
		lock (_refreshGate)
		{
			_cachedAccessToken = refreshed;
			_cachedUntil = now + expiresIn;
			_cachedRefreshToken = refreshToken;
		}

		return new TokenResolution(refreshed, null);
	}

	private void InvalidateCachedToken()
	{
		lock (_refreshGate)
		{
			_cachedAccessToken = null;
			_cachedUntil = default;
			_cachedRefreshToken = null;
		}
	}

	private readonly record struct ClaudeCredentials(
		string? AccessToken,
		string? RefreshToken,
		long? ExpiresAt,
		long? RefreshTokenExpiresAt);

	private readonly record struct TokenResolution(string? Token, ProviderUsageResult? Failure)
	{
		public bool Succeeded => Failure is null && Token is not null;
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
					if (ScopedLimit(limit) is not { } scoped)
					{
						continue;
					}

					AddPercent(
						metrics,
						seen,
						"weekly." + ModelSlug(scoped.IdSource),
						LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.WeeklyModelLimit(LocalizedText.FromLiteral(scoped.Name))),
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
			Period = id == "five_hour"
				? MetricPeriod.RollingFiveHours
				: id.StartsWith("weekly", StringComparison.Ordinal) ? MetricPeriod.Weekly : MetricPeriod.None,
			ResetsAt = resetsAt,
			Scope = scope,
			LimitReached = percent >= 100m
		});
	}

	private static (string Name, string IdSource)? ScopedLimit(JsonElement limit)
	{
		if (!limit.TryGetProperty("scope", out var scope) || scope.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		string? modelId = null;
		string? displayName = null;
		if (scope.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.Object)
		{
			modelId = ReadString(model, "id");
			displayName = ReadString(model, "display_name");
		}

		var surface = ReadString(scope, "surface");
		var name = displayName ?? surface;
		return name is null ? null : (name, modelId ?? name);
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
