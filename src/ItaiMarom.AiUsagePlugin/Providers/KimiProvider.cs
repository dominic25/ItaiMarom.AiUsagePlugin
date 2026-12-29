using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Moonshot Kimi, experimental: reads the published GET /v1/users/me/balance endpoint. Only live-verified
/// once someone runs it against a real key; until then the picker labels it experimental.
/// </summary>
internal sealed class KimiProvider : IUsageProvider
{
	public const string ProviderId = "kimi";

	public const string ApiBase = "https://api.moonshot.ai";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public KimiProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/v1/users/me/balance"));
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

		if (root.TryGetProperty("code", out var codeElement) &&
			ProviderHttp.ReadLong(codeElement) is { } code &&
			code != 0)
		{
			return ProviderUsageResult.Failed(FailureCategory.Rejected, "kimi-code-" + code.ToString(System.Globalization.CultureInfo.InvariantCulture));
		}

		if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-balance");
		}

		var metrics = new List<MetricSnapshot>();
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		AddBalance(metrics, data, "available_balance", "balance.available", LocalizedTexts.Resolve(Strings.Providers.Kimi.AvailableBalance()), scope, markLimit: true);
		AddBalance(metrics, data, "voucher_balance", "balance.voucher", LocalizedTexts.Resolve(Strings.Providers.Kimi.VoucherBalance()), scope, markLimit: false);
		AddBalance(metrics, data, "cash_balance", "balance.cash", LocalizedTexts.Resolve(Strings.Providers.Kimi.CashBalance()), scope, markLimit: false);

		return ProviderUsageResult.Success(metrics);
	}

	private static void AddBalance(
		List<MetricSnapshot> metrics,
		JsonElement data,
		string property,
		string id,
		string label,
		string scope,
		bool markLimit)
	{
		if (!data.TryGetProperty(property, out var element) || ProviderHttp.ReadDecimal(element) is not { } value)
		{
			return;
		}

		metrics.Add(new MetricSnapshot
		{
			Id = id,
			Label = label,
			Value = value,
			Unit = "USD",
			Currency = "USD",
			Direction = MetricDirection.Remaining,
			Scope = scope,
			LimitReached = markLimit && value <= 0m,
			ProviderStatus = markLimit ? (value <= 0m ? "depleted" : "active") : null
		});
	}
}
