using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Mistral AI, experimental: reads the published Beta Billing budget endpoint with a normal Mistral API key
/// that can see organization inference usage. Each monthly budget reports its own provider-supplied
/// consumed percentage, so no amount arithmetic is needed and no currency conversion happens.
/// </summary>
internal sealed class MistralProvider : IUsageProvider
{
	public const string ProviderId = "mistral";

	public const string ApiBase = "https://api.mistral.ai";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public MistralProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/v1/billing/budget"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		request.Headers.TryAddWithoutValidation("x-api-key", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseBudget(response.Json!.RootElement)
			: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
	}

	internal static ProviderUsageResult ParseBudget(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object ||
			(!root.TryGetProperty("api_budget", out _) && !root.TryGetProperty("vibe_budget", out _)))
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-budget");
		}

		var metrics = new List<MetricSnapshot>();
		AddBudget(metrics, root, "api_budget", "api.budget", LocalizedTexts.Resolve(Strings.Providers.Mistral.ApiBudgetUsed()));
		AddBudget(metrics, root, "vibe_budget", "vibe.budget", LocalizedTexts.Resolve(Strings.Providers.Mistral.VibeBudgetUsed()));
		return ProviderUsageResult.Success(metrics);
	}

	private static void AddBudget(List<MetricSnapshot> metrics, JsonElement root, string property, string id, string label)
	{
		if (!root.TryGetProperty(property, out var budget) || budget.ValueKind != JsonValueKind.Object)
		{
			return;
		}

		// A zero or negative initial budget means no budget is configured for that category.
		if (budget.TryGetProperty("initial_budget", out var initialElement) &&
			ProviderHttp.ReadDecimal(initialElement) is { } initial &&
			initial <= 0m)
		{
			return;
		}

		if (!budget.TryGetProperty("usage_percentage", out var percentElement) ||
			ProviderHttp.ReadDecimal(percentElement) is not { } percent ||
			percent < 0m)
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
			WindowLabel = LocalizedTexts.Resolve(Strings.Providers.Common.WindowMonthly()),
			Period = MetricPeriod.Monthly,
			ResetsAt = budget.TryGetProperty("reset_at", out var resetElement) ? ProviderHttp.ReadTimestamp(resetElement) : null,
			Scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount()),
			LimitReached = percent >= 100m
		});
	}
}
