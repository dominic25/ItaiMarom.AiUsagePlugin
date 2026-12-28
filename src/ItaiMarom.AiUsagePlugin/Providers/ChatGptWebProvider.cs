using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// ChatGPT web, experimental browser-session provider: uses a chatgpt.com session cookie the user copied from
/// their signed-in browser (stored only in Macro Deck's encrypted secret field) to obtain the web session token
/// and read the ChatGPT/Codex usage windows. No API key is needed. The cookie is never logged or written back;
/// the session expires and the web application may reject non-browser clients with a bot challenge.
/// </summary>
internal sealed class ChatGptWebProvider : IUsageProvider
{
	public const string ProviderId = "chatgpt-web";

	public const string SessionUrl = "https://chatgpt.com/api/auth/session";

	public const string AccountsCheckUrl = "https://chatgpt.com/backend-api/accounts/check/v4-2023-04-27";

	public const string UsageUrl = CodexProvider.UsageUrl;

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public ChatGptWebProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
	{
		_httpClientFactory = httpClientFactory;
		_time = time;
	}

	public string Id => ProviderId;

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		if (connection.Secret(ConnectionKeys.ApiKey) is not { } raw || !SessionCookie.TryNormalize(raw, out var cookie))
		{
			return ProviderUsageResult.Failed(FailureCategory.Configuration, "missing-session-cookie");
		}

		var client = _httpClientFactory.CreateClient(HttpClientNames.Provider);
		using var sessionRequest = CreateRequest(SessionUrl, cookie);
		using var session = await ProviderHttp
			.SendJsonAsync(client, sessionRequest, _time, false, cancellationToken)
			.ConfigureAwait(false);
		if (!session.Succeeded)
		{
			return session.Failure == FailureCategory.Authentication
				? ProviderUsageResult.Failed(FailureCategory.Authentication, "chatgpt-web-session-required")
				: ProviderUsageResult.Failed(session.Failure, session.Detail, session.RetryAfter);
		}

		if (session.Json!.RootElement.ValueKind != JsonValueKind.Object ||
			!session.Json.RootElement.TryGetProperty("accessToken", out var tokenElement) ||
			tokenElement.ValueKind != JsonValueKind.String ||
			tokenElement.GetString() is not { Length: > 0 } accessToken ||
			!CodexProvider.IsHeaderSafe(accessToken))
		{
			return ProviderUsageResult.Failed(FailureCategory.Authentication, "chatgpt-web-session-required");
		}

		var accountId = CodexProvider.AccountIdFromAccessToken(accessToken);
		if (accountId is null)
		{
			accountId = await TryReadAccountIdAsync(client, cookie, accessToken, cancellationToken).ConfigureAwait(false);
		}

		using var usageRequest = CreateRequest(UsageUrl, cookie);
		usageRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
		if (accountId is not null)
		{
			usageRequest.Headers.TryAddWithoutValidation("ChatGPT-Account-Id", accountId);
		}

		using var usage = await ProviderHttp
			.SendJsonAsync(client, usageRequest, _time, false, cancellationToken)
			.ConfigureAwait(false);
		if (!usage.Succeeded)
		{
			return usage.Failure == FailureCategory.Authentication
				? ProviderUsageResult.Failed(FailureCategory.Authentication, "chatgpt-web-session-required")
				: ProviderUsageResult.Failed(usage.Failure, usage.Detail, usage.RetryAfter);
		}

		return CodexProvider.ParseUsage(usage.Json!.RootElement, _time.GetUtcNow());
	}

	private static HttpRequestMessage CreateRequest(string url, string cookie)
	{
		var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(url));
		SessionCookie.Apply(request, cookie);
		request.Headers.TryAddWithoutValidation("Origin", "https://chatgpt.com");
		request.Headers.TryAddWithoutValidation("Referer", "https://chatgpt.com/");
		return request;
	}

	private async Task<string?> TryReadAccountIdAsync(
		HttpClient client,
		string cookie,
		string accessToken,
		CancellationToken cancellationToken)
	{
		using var request = CreateRequest(AccountsCheckUrl, cookie);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
		using var response = await ProviderHttp
			.SendJsonAsync(client, request, _time, false, cancellationToken)
			.ConfigureAwait(false);
		if (!response.Succeeded)
		{
			return null;
		}

		return SelectAccountId(response.Json!.RootElement);
	}

	/// <summary>Picks the account owner (or first account) from the accounts/check response.</summary>
	internal static string? SelectAccountId(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("accounts", out var accounts) ||
			accounts.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		string? first = null;
		foreach (var entry in accounts.EnumerateObject())
		{
			if (entry.Value.ValueKind != JsonValueKind.Object ||
				!entry.Value.TryGetProperty("account", out var account) ||
				account.ValueKind != JsonValueKind.Object ||
				!account.TryGetProperty("account_id", out var idElement) ||
				idElement.ValueKind != JsonValueKind.String ||
				idElement.GetString() is not { Length: > 0 } id ||
				!CodexProvider.IsHeaderSafe(id))
			{
				continue;
			}

			first ??= id;
			if (account.TryGetProperty("account_user_role", out var role) &&
				role.ValueKind == JsonValueKind.String &&
				string.Equals(role.GetString(), "account-owner", StringComparison.Ordinal))
			{
				return id;
			}
		}

		return first;
	}
}
