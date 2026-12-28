using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// MartLLM, experimental: reads the published GET /v1/balance endpoint. The total and the amount available to
/// new requests are mapped as supplied; the held amount is not treated as spendable. Only live-verified once
/// someone runs it against a real key; until then the picker labels it experimental.
/// </summary>
internal sealed class MartLlmProvider : IUsageProvider
{
	public const string ProviderId = "martllm";

	public const string ApiBase = "https://api.martllm.com";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public MartLlmProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/v1/balance"));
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

		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		var metrics = new List<MetricSnapshot>();
		if (root.TryGetProperty("available_usd", out var availableElement) && ProviderHttp.ReadDecimal(availableElement) is { } available)
		{
			metrics.Add(new MetricSnapshot
			{
				Id = "balance.available",
				Label = LocalizedTexts.Resolve(Strings.Providers.MartLlm.AvailableBalance()),
				Value = available,
				Unit = "USD",
				Currency = "USD",
				Direction = MetricDirection.Remaining,
				Scope = scope,
				LimitReached = available <= 0m
			});
		}

		if (root.TryGetProperty("balance_usd", out var totalElement) && ProviderHttp.ReadDecimal(totalElement) is { } total)
		{
			metrics.Add(new MetricSnapshot
			{
				Id = "balance.total",
				Label = LocalizedTexts.Resolve(Strings.Providers.MartLlm.TotalBalance()),
				Value = total,
				Unit = "USD",
				Currency = "USD",
				Direction = MetricDirection.Remaining,
				Scope = scope
			});
		}

		return metrics.Count == 0
			? ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-balance")
			: ProviderUsageResult.Success(metrics);
	}
}
