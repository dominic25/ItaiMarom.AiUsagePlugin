using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// xAI, experimental: reads the Management API prepaid credit balance with a team-scoped management key.
/// The validation endpoint resolves the team id from the key; the balance endpoint reports USD cents in an
/// inverted ledger (credit additions are negative), so the remaining prepaid credit is the negated amount
/// normalized from cents to USD. An organization-scoped management key without a team id is refused
/// instead of guessing a team.
/// </summary>
internal sealed class XaiProvider : IUsageProvider
{
	public const string ProviderId = "xai";

	public const string ManagementBase = "https://management-api.x.ai";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public XaiProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
	{
		_httpClientFactory = httpClientFactory;
		_time = time;
	}

	public string Id => ProviderId;

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		if (connection.Secret(ConnectionKeys.ApiKey) is not { } key)
		{
			return ProviderUsageResult.Failed(FailureCategory.Configuration, "missing-api-key");
		}

		var validation = await FetchAsync(key, ManagementBase + "/auth/management-keys/validation", cancellationToken).ConfigureAwait(false);
		if (!validation.Succeeded)
		{
			return ProviderUsageResult.Failed(validation.Failure, validation.Detail, validation.RetryAfter);
		}

		var identity = ParseValidation(validation.Json!.RootElement);
		if (identity.Error is not null)
		{
			return identity.Error;
		}

		var balance = await FetchAsync(
			key,
			$"{ManagementBase}/v1/billing/teams/{Uri.EscapeDataString(identity.TeamId!)}/prepaid/balance",
			cancellationToken).ConfigureAwait(false);
		if (!balance.Succeeded)
		{
			return ProviderUsageResult.Failed(balance.Failure, balance.Detail, balance.RetryAfter);
		}

		return ParseBalance(balance.Json!.RootElement, identity.TeamId, identity.KeyName);
	}

	private async Task<ProviderHttpResult> FetchAsync(string key, string url, CancellationToken cancellationToken)
	{
		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(url));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		return await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);
	}

	internal sealed record Identity(string? TeamId, string? KeyName, ProviderUsageResult? Error);

	internal static Identity ParseValidation(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return new Identity(null, null, ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-validation"));
		}

		var scope = ReadString(root, "scope") ?? string.Empty;
		var scopeId = ReadString(root, "scopeId");
		var legacyTeamId = ReadString(root, "teamId");
		var keyName = ReadString(root, "name");

		string? teamId;
		if (scope.Length == 0 || string.Equals(scope, "SCOPE_TEAM", StringComparison.Ordinal))
		{
			// A team-scoped key's scope id is its team id; older responses carry only teamId.
			teamId = !string.IsNullOrEmpty(scopeId) ? scopeId : legacyTeamId;
		}
		else if (string.Equals(scope, "SCOPE_ORGANIZATION", StringComparison.Ordinal))
		{
			// An organization-scoped key's scope id is the organization, not a team; only the legacy teamId
			// names a team, and without it there is no honest balance route to call.
			teamId = legacyTeamId;
		}
		else
		{
			teamId = legacyTeamId;
		}

		return string.IsNullOrEmpty(teamId)
			? new Identity(null, keyName, ProviderUsageResult.Failed(FailureCategory.Configuration, "team-scoped-management-key-required"))
			: new Identity(teamId, keyName, null);
	}

	internal static ProviderUsageResult ParseBalance(JsonElement root, string? teamId = null, string? keyName = null)
	{
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("total", out var total) ||
			total.ValueKind != JsonValueKind.Object ||
			!total.TryGetProperty("val", out var valueElement) ||
			ProviderHttp.ReadDecimal(valueElement) is not { } cents)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-balance");
		}

		// xAI's prepaid ledger stores credit additions as negative and spending as positive cents; the
		// remaining prepaid credit is therefore the negated amount, normalized from cents to USD.
		var balance = -cents / 100m;
		var inventory = new List<InventoryItem>();
		if (!string.IsNullOrWhiteSpace(keyName))
		{
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.ApiKey()), keyName));
		}

		if (!string.IsNullOrWhiteSpace(teamId))
		{
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.Team()), teamId));
		}

		return ProviderUsageResult.Success(
		[
			new MetricSnapshot
			{
				Id = "prepaid.balance",
				Label = LocalizedTexts.Resolve(Strings.Providers.Xai.PrepaidBalance()),
				Value = balance,
				Unit = "USD",
				Currency = "USD",
				Direction = MetricDirection.Remaining,
				Scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount()),
				LimitReached = balance <= 0m
			}
		], inventory);
	}

	private static string? ReadString(JsonElement parent, string property)
	{
		return parent.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
			? element.GetString()
			: null;
	}
}
