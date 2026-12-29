using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// MiniMax Admin API balance, experimental: reads the published GET /v1/admin/balance endpoint with an Admin
/// API key (a regular inference key is rejected by MiniMax). Pay-as-you-go wallet only; M Plan quotas are
/// read by the separate MiniMax M Plan provider.
/// </summary>
internal sealed class MiniMaxAdminProvider : IUsageProvider
{
	public const string ProviderId = "minimax-admin";

	public const string ApiBase = "https://api.minimax.io";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public MiniMaxAdminProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/v1/admin/balance"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseBalance(response.Json!.RootElement)
			: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
	}

	internal static ProviderUsageResult ParseBalance(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-balance");
		}

		var currency = root.TryGetProperty("currency", out var currencyElement) && currencyElement.ValueKind == JsonValueKind.String
			? currencyElement.GetString() ?? string.Empty
			: string.Empty;
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		var metrics = new List<MetricSnapshot>();
		AddAmount(metrics, root, "available_amount", "balance.available", LocalizedTexts.Resolve(Strings.Providers.MiniMaxAdmin.Available()), currency, scope, markLimit: true);
		AddAmount(metrics, root, "cash_balance", "balance.cash", LocalizedTexts.Resolve(Strings.Providers.MiniMaxAdmin.Cash()), currency, scope, markLimit: false);
		AddAmount(metrics, root, "voucher_balance", "balance.voucher", LocalizedTexts.Resolve(Strings.Providers.MiniMaxAdmin.Voucher()), currency, scope, markLimit: false);

		if (metrics.Count == 0)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-balance");
		}

		var inventory = new List<InventoryItem>();
		if (root.TryGetProperty("group_id", out var groupElement) &&
			groupElement.ValueKind == JsonValueKind.String &&
			groupElement.GetString() is { Length: > 0 } groupId)
		{
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.Workspace()), groupId));
		}

		return ProviderUsageResult.Success(metrics, inventory);
	}

	private static void AddAmount(
		List<MetricSnapshot> metrics,
		JsonElement root,
		string property,
		string id,
		string label,
		string currency,
		string scope,
		bool markLimit)
	{
		if (!root.TryGetProperty(property, out var element) || ProviderHttp.ReadDecimal(element) is not { } value)
		{
			return;
		}

		metrics.Add(new MetricSnapshot
		{
			Id = id,
			Label = label,
			Value = value,
			Unit = currency,
			Currency = string.IsNullOrEmpty(currency) ? null : currency,
			Direction = MetricDirection.Remaining,
			Scope = scope,
			LimitReached = markLimit && value <= 0m
		});
	}
}
