using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Gemini CLI, experimental local sign-in provider: reads the Google OAuth credentials Gemini CLI already
/// stores on this computer (read only; refreshed tokens stay in memory and are never written back) and calls
/// the Cloud Code Assist quota endpoint the Gemini CLI uses for its /stats view. No API key is needed. The
/// endpoint is an internal v1internal endpoint and may change without notice. Quota buckets are reported as
/// provider-supplied remaining fractions (shown as remaining percent, never converted into a used percent).
/// </summary>
internal sealed class GeminiCliProvider : IUsageProvider
{
	public const string ProviderId = "gemini-cli";

	public const string CodeAssistBase = "https://cloudcode-pa.googleapis.com/v1internal";

	public const string TokenUrl = "https://oauth2.googleapis.com/token";

	// Public installed-application OAuth client values shipped by the open-source Gemini CLI for the
	// device/loopback login flow; they are not a private secret and are used here only to refresh the
	// user's own refresh token in memory.
	private const string OAuthClientId = "681255809395-oo8ft2oprdrnp9e3aqf6av3hmdib135j.apps.googleusercontent.com";

	private const string OAuthClientSecret = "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";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;
	private readonly object _refreshGate = new();
	private string? _cachedAccessToken;
	private DateTimeOffset _cachedUntil;
	private string? _cachedRefreshToken;
	private readonly Dictionary<string, string> _projectIds = new(StringComparer.Ordinal);

	public GeminiCliProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
	{
		_httpClientFactory = httpClientFactory;
		_time = time;
	}

	public string Id => ProviderId;

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		var credentials = await ReadCredentialsAsync(cancellationToken).ConfigureAwait(false);
		if (credentials is null || (string.IsNullOrEmpty(credentials.Value.AccessToken) && string.IsNullOrEmpty(credentials.Value.RefreshToken)))
		{
			return ProviderUsageResult.Failed(FailureCategory.Authentication, "gemini-cli-sign-in-required");
		}

		var now = _time.GetUtcNow();
		var resolved = await ResolveTokenAsync(credentials.Value, now, forceRefresh: false, cancellationToken).ConfigureAwait(false);
		if (!resolved.Succeeded)
		{
			return resolved.Failure!;
		}

		var token = resolved.Token!;
		var credentialKey = credentials.Value.RefreshToken ?? credentials.Value.AccessToken ?? string.Empty;
		var project = await ResolveProjectAsync(token, credentialKey, cancellationToken).ConfigureAwait(false);
		if (project.Error is not null)
		{
			return project.Error;
		}

		var quota = await FetchQuotaAsync(token, project.ProjectId, cancellationToken).ConfigureAwait(false);
		if (quota.Error?.Failure == FailureCategory.Authentication && !string.IsNullOrEmpty(credentials.Value.RefreshToken))
		{
			// The stored access token may have been revoked before its expiry; refresh once in memory.
			var refreshed = await ResolveTokenAsync(credentials.Value, now, forceRefresh: true, cancellationToken).ConfigureAwait(false);
			if (!refreshed.Succeeded)
			{
				return refreshed.Failure!;
			}

			quota = await FetchQuotaAsync(refreshed.Token!, project.ProjectId, cancellationToken).ConfigureAwait(false);
		}

		if (quota.Error is not null)
		{
			if (quota.Error.Failure == FailureCategory.Authentication)
			{
				return ProviderUsageResult.Failed(FailureCategory.Authentication, "gemini-cli-sign-in-required");
			}

			return project.DeferredFailure ?? quota.Error;
		}

		var parsed = ParseQuota(quota.RootElement);
		return !parsed.Succeeded && project.DeferredFailure is not null ? project.DeferredFailure : parsed;
	}

	private static async Task<GeminiCredentials?> ReadCredentialsAsync(CancellationToken cancellationToken)
	{
		var configDir = LocalSignIn.Env("GEMINI_CONFIG_DIR");
		if (configDir is null)
		{
			var home = LocalSignIn.HomeDirectory();
			if (home.Length == 0)
			{
				return null;
			}

			configDir = Path.Combine(home, ".gemini");
		}

		var path = Path.Combine(configDir, "oauth_creds.json");
		using var document = await LocalSignIn.ReadJsonFileAsync(path, cancellationToken).ConfigureAwait(false);
		if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		var root = document.RootElement;
		var accessToken = root.TryGetProperty("access_token", out var accessElement) && accessElement.ValueKind == JsonValueKind.String
			? accessElement.GetString()
			: null;
		var refreshToken = root.TryGetProperty("refresh_token", out var refreshElement) && refreshElement.ValueKind == JsonValueKind.String
			? refreshElement.GetString()
			: null;
		var expiry = root.TryGetProperty("expiry_date", out var expiryElement) && ProviderHttp.ReadLong(expiryElement) is { } millis
			? DateTimeOffset.FromUnixTimeMilliseconds(millis)
			: (DateTimeOffset?)null;
		return new GeminiCredentials(
			string.IsNullOrEmpty(accessToken) ? null : accessToken,
			string.IsNullOrEmpty(refreshToken) ? null : refreshToken,
			expiry);
	}

	private async Task<TokenResolution> ResolveTokenAsync(
		GeminiCredentials credentials,
		DateTimeOffset now,
		bool forceRefresh,
		CancellationToken cancellationToken)
	{
		if (!forceRefresh &&
			credentials.AccessToken is { Length: > 0 } fileToken &&
			(credentials.Expiry is not { } expiry || expiry > now.AddSeconds(60)))
		{
			return new TokenResolution(fileToken, null);
		}

		if (!forceRefresh && credentials.RefreshToken is { Length: > 0 })
		{
			lock (_refreshGate)
			{
				if (_cachedAccessToken is { Length: > 0 } cached &&
					_cachedUntil > now.AddSeconds(30) &&
					string.Equals(_cachedRefreshToken, credentials.RefreshToken, StringComparison.Ordinal))
				{
					return new TokenResolution(cached, null);
				}
			}
		}

		if (string.IsNullOrEmpty(credentials.RefreshToken))
		{
			// No refresh token: an access token that has not expired yet is still usable.
			return !forceRefresh && credentials.AccessToken is { Length: > 0 } fallback && (credentials.Expiry is not { } fallbackExpiry || fallbackExpiry > now)
				? new TokenResolution(fallback, null)
				: new TokenResolution(null, ProviderUsageResult.Failed(FailureCategory.Authentication, "gemini-cli-sign-in-required"));
		}

		using var request = ProviderHttp.JsonRequest(HttpMethod.Post, new Uri(TokenUrl));
		request.Content = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["grant_type"] = "refresh_token",
			["client_id"] = OAuthClientId,
			["client_secret"] = OAuthClientSecret,
			["refresh_token"] = credentials.RefreshToken
		});
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);
		if (!response.Succeeded)
		{
			return response.Failure is FailureCategory.Rejected or FailureCategory.Entitlement or FailureCategory.Authentication
				? new TokenResolution(null, ProviderUsageResult.Failed(FailureCategory.Authentication, "gemini-cli-sign-in-required"))
				: new TokenResolution(null, ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter));
		}

		var root = response.Json!.RootElement;
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("access_token", out var tokenElement) ||
			tokenElement.ValueKind != JsonValueKind.String ||
			tokenElement.GetString() is not { Length: > 0 } accessToken)
		{
			return new TokenResolution(null, ProviderUsageResult.Failed(FailureCategory.Authentication, "gemini-cli-sign-in-required"));
		}

		var expiresIn = root.TryGetProperty("expires_in", out var expiresElement) && ProviderHttp.ReadLong(expiresElement) is { } seconds
			? TimeSpan.FromSeconds(Math.Clamp(seconds, 60, 86400))
			: TimeSpan.FromMinutes(50);
		lock (_refreshGate)
		{
			_cachedAccessToken = accessToken;
			_cachedUntil = now + expiresIn;
			_cachedRefreshToken = credentials.RefreshToken;
		}

		return new TokenResolution(accessToken, null);
	}

	private async Task<ProjectResolution> ResolveProjectAsync(string token, string credentialKey, CancellationToken cancellationToken)
	{
		if (LocalSignIn.Env("GOOGLE_CLOUD_PROJECT") is { } envProject)
		{
			return new ProjectResolution(envProject, null, null);
		}

		if (LocalSignIn.Env("GOOGLE_CLOUD_PROJECT_ID") is { } envProjectId)
		{
			return new ProjectResolution(envProjectId, null, null);
		}

		lock (_refreshGate)
		{
			if (_projectIds.TryGetValue(credentialKey, out var cached) && cached.Length > 0)
			{
				return new ProjectResolution(cached, null, null);
			}
		}

		var body = """{"metadata":{"ideType":"IDE_UNSPECIFIED","platform":"PLATFORM_UNSPECIFIED","pluginType":"GEMINI"}}""";
		using var request = ProviderHttp.JsonRequest(HttpMethod.Post, new Uri(CodeAssistBase + ":loadCodeAssist"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		request.Content = new StringContent(body, Encoding.UTF8, "application/json");
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);
		if (!response.Succeeded)
		{
			if (response.Failure == FailureCategory.Authentication)
			{
				return new ProjectResolution(null, ProviderUsageResult.Failed(FailureCategory.Authentication, "gemini-cli-sign-in-required"), null);
			}

			// A missing project is not always fatal: retrieveUserQuota may still answer. Remember the
			// original failure so a later empty/failed quota response stays a transient (stale-capable) error.
			return new ProjectResolution(null, null, ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter));
		}

		if (response.Json!.RootElement.ValueKind == JsonValueKind.Object &&
			response.Json.RootElement.TryGetProperty("cloudaicompanionProject", out var projectElement) &&
			projectElement.ValueKind == JsonValueKind.String &&
			projectElement.GetString() is { Length: > 0 } project)
		{
			lock (_refreshGate)
			{
				_projectIds[credentialKey] = project;
			}

			return new ProjectResolution(project, null, null);
		}

		return new ProjectResolution(null, null, null);
	}

	private readonly record struct ProjectResolution(
		string? ProjectId,
		ProviderUsageResult? Error,
		ProviderUsageResult? DeferredFailure);

	private async Task<QuotaResponse> FetchQuotaAsync(string token, string? projectId, CancellationToken cancellationToken)
	{
		var body = projectId is null
			? "{}"
			: JsonSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal) { ["project"] = projectId });
		using var request = ProviderHttp.JsonRequest(HttpMethod.Post, new Uri(CodeAssistBase + ":retrieveUserQuota"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		request.Content = new StringContent(body, Encoding.UTF8, "application/json");
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);
		if (!response.Succeeded)
		{
			return new QuotaResponse(default, ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter));
		}

		// JsonDocument is owned by the disposed response's result; copy the root so parse can run after disposal.
		var root = response.Json!.RootElement.Clone();
		return new QuotaResponse(root, null);
	}

	internal static ProviderUsageResult ParseQuota(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("buckets", out var buckets) ||
			buckets.ValueKind != JsonValueKind.Array)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-quota");
		}

		var metrics = new List<MetricSnapshot>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		foreach (var bucket in buckets.EnumerateArray())
		{
			if (bucket.ValueKind != JsonValueKind.Object ||
				!bucket.TryGetProperty("modelId", out var modelElement) ||
				modelElement.ValueKind != JsonValueKind.String ||
				modelElement.GetString() is not { Length: > 0 } modelId ||
				modelId.EndsWith("_vertex", StringComparison.OrdinalIgnoreCase) ||
				!bucket.TryGetProperty("remainingFraction", out var fractionElement) ||
				ProviderHttp.ReadDecimal(fractionElement) is not { } fraction ||
				fraction < 0m || fraction > 1m)
			{
				continue;
			}

			var id = ClaudeCodeProvider.ModelSlug(modelId);
			if (!seen.Add(id))
			{
				continue;
			}

			var tokenType = bucket.TryGetProperty("tokenType", out var tokenElement) && tokenElement.ValueKind == JsonValueKind.String
				? tokenElement.GetString()
				: null;
			var window = string.IsNullOrEmpty(tokenType) ? null : tokenType;
			metrics.Add(new MetricSnapshot
			{
				Id = id,
				Label = LocalizedTexts.Resolve(Strings.Providers.GeminiCli.ModelRemaining(MacroDeck.Localization.LocalizedText.FromLiteral(modelId))),
				Value = fraction * 100m,
				Unit = "%",
				Direction = MetricDirection.Remaining,
				WindowLabel = window,
				ResetsAt = bucket.TryGetProperty("resetTime", out var resetElement) ? ProviderHttp.ReadTimestamp(resetElement) : null,
				Scope = scope,
				LimitReached = fraction <= 0m
			});
		}

		return ProviderUsageResult.Success(metrics);
	}

	private readonly record struct GeminiCredentials(string? AccessToken, string? RefreshToken, DateTimeOffset? Expiry);

	private readonly record struct TokenResolution(string? Token, ProviderUsageResult? Failure)
	{
		public bool Succeeded => Failure is null && Token is not null;
	}

	private readonly record struct QuotaResponse(JsonElement RootElement, ProviderUsageResult? Error);
}
