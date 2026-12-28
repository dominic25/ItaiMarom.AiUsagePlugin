using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Claude web, experimental browser-session provider: uses a claude.ai session cookie the user copied from
/// their signed-in browser (stored only in Macro Deck's encrypted secret field) to read the same organization
/// usage endpoint the Claude web usage page calls. No API key is needed. The endpoint is unofficial, the
/// session expires after a few weeks and the web application may require a bot-check cookie alongside it.
/// </summary>
internal sealed class ClaudeWebProvider : IUsageProvider
{
	public const string ProviderId = "claude-web";

	public const string OrganizationsUrl = "https://claude.ai/api/organizations";

	public const string UsageUrlPrefix = "https://claude.ai/api/organizations/";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public ClaudeWebProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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
		using var organizationsRequest = CreateRequest(OrganizationsUrl, cookie);
		using var organizations = await ProviderHttp
			.SendJsonAsync(client, organizationsRequest, _time, false, cancellationToken)
			.ConfigureAwait(false);
		if (!organizations.Succeeded)
		{
			return organizations.Failure is FailureCategory.Authentication or FailureCategory.Entitlement
				? ProviderUsageResult.Failed(FailureCategory.Authentication, "claude-web-session-required")
				: ProviderUsageResult.Failed(organizations.Failure, organizations.Detail, organizations.RetryAfter);
		}

		var organizationId = SelectOrganizationId(organizations.Json!.RootElement);
		if (organizationId is null)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-organization");
		}

		using var usageRequest = CreateRequest(UsageUrlPrefix + Uri.EscapeDataString(organizationId) + "/usage", cookie);
		using var usage = await ProviderHttp
			.SendJsonAsync(client, usageRequest, _time, false, cancellationToken)
			.ConfigureAwait(false);
		if (!usage.Succeeded)
		{
			return usage.Failure == FailureCategory.Authentication
				? ProviderUsageResult.Failed(FailureCategory.Authentication, "claude-web-session-required")
				: ProviderUsageResult.Failed(usage.Failure, usage.Detail, usage.RetryAfter);
		}

		return ClaudeCodeProvider.ParseUsage(usage.Json!.RootElement);
	}

	private static HttpRequestMessage CreateRequest(string url, string cookie)
	{
		var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(url));
		SessionCookie.Apply(request, cookie);
		request.Headers.TryAddWithoutValidation("anthropic-client-platform", "web_claude_ai");
		request.Headers.TryAddWithoutValidation("Origin", "https://claude.ai");
		request.Headers.TryAddWithoutValidation("Referer", "https://claude.ai/");
		return request;
	}

	/// <summary>
	/// Picks one organization from the claude.ai organizations response: the first with a subscription plan
	/// capability, otherwise the first entry with a valid uuid. Never sums across organizations.
	/// </summary>
	internal static string? SelectOrganizationId(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Array)
		{
			return null;
		}

		var fallback = default(string);
		foreach (var item in root.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Object ||
				!item.TryGetProperty("uuid", out var uuidElement) ||
				uuidElement.ValueKind != JsonValueKind.String ||
				uuidElement.GetString() is not { Length: > 0 } uuid ||
				!IsUuidLike(uuid))
			{
				continue;
			}

			fallback ??= uuid;
			if (!item.TryGetProperty("capabilities", out var capabilities) || capabilities.ValueKind != JsonValueKind.Array)
			{
				continue;
			}

			foreach (var capability in capabilities.EnumerateArray())
			{
				if (capability.ValueKind != JsonValueKind.String)
				{
					continue;
				}

				var name = capability.GetString();
				if (name is "claude_pro" or "claude_max" or "claude_team" or "claude_enterprise")
				{
					return uuid;
				}
			}
		}

		return fallback;
	}

	private static bool IsUuidLike(string value)
	{
		if (value.Length is < 1 or > 64)
		{
			return false;
		}

		foreach (var c in value)
		{
			if (!char.IsAsciiLetterOrDigit(c) && c != '-')
			{
				return false;
			}
		}

		return true;
	}
}
