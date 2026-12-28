using System.Globalization;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Anthropic, experimental: reads the organization Usage and Cost Analytics API with an Admin API key
/// (or a key with the read:analytics scope). With no grouping and no time buckets those endpoints return a
/// single provider-aggregated row for the requested range, so month-to-date cost, tokens and requests are
/// direct supplied totals. The cost amount is reported by Anthropic in cents; the adapter normalizes that
/// exact amount to the supplied currency unit (cents / 100) and never estimates.
/// </summary>
internal sealed class AnthropicProvider : IUsageProvider
{
	public const string ProviderId = "anthropic";

	public const string ApiBase = "https://api.anthropic.com";

	public const string ApiVersion = "2026-10-21";

	public const string AnalyticsBeta = "analytics-usage-cost-2026-08-24";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public AnthropicProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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

		var now = _time.GetUtcNow().ToUniversalTime();
		var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
		var startingAt = monthStart.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
		var endingAt = now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
		var metrics = new List<MetricSnapshot>();

		var cost = await FetchAsync(key, "cost", startingAt, endingAt, cancellationToken).ConfigureAwait(false);
		if (!cost.Succeeded)
		{
			return cost;
		}

		AddCosts(metrics, cost.Metrics);

		var usage = await FetchAsync(key, "usage", startingAt, endingAt, cancellationToken).ConfigureAwait(false);
		if (!usage.Succeeded)
		{
			return usage;
		}

		AddUsage(metrics, usage.Metrics);
		return ProviderUsageResult.Success(metrics);
	}

	private async Task<ProviderUsageResult> FetchAsync(
		string key,
		string endpoint,
		string startingAt,
		string endingAt,
		CancellationToken cancellationToken)
	{
		var uri = new Uri($"{ApiBase}/v1/organizations/analytics/{endpoint}?starting_at={Uri.EscapeDataString(startingAt)}&ending_at={Uri.EscapeDataString(endingAt)}");
		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, uri);
		request.Headers.TryAddWithoutValidation("x-api-key", key);
		request.Headers.TryAddWithoutValidation("anthropic-version", ApiVersion);
		request.Headers.TryAddWithoutValidation("anthropic-beta", AnalyticsBeta);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		if (!response.Succeeded)
		{
			return ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
		}

		return endpoint == "cost"
			? ParseCostRows(response.Json!.RootElement)
			: ParseUsageRows(response.Json!.RootElement);
	}

	/// <summary>
	/// Reads the single aggregate cost row. Amounts are decimal strings in cents; normalizing cents to the
	/// currency unit is exact (divide by 100) and preserves the supplied currency code.
	/// </summary>
	internal static ProviderUsageResult ParseCostRows(JsonElement root)
	{
		if (!TryGetSingleRow(root, out var row, out var error))
		{
			return error!;
		}

		if (!row.HasValue)
		{
			return ProviderUsageResult.Success([]);
		}

		if (!row.Value.TryGetProperty("cost", out var cost) || cost.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Success([]);
		}

		if (!cost.TryGetProperty("amount", out var amountElement) || ProviderHttp.ReadDecimal(amountElement) is not { } cents)
		{
			return ProviderUsageResult.Success([]);
		}

		var currency = cost.TryGetProperty("currency", out var currencyElement) && currencyElement.ValueKind == JsonValueKind.String
			? currencyElement.GetString()?.Trim().ToUpperInvariant()
			: null;
		var window = LocalizedTexts.Resolve(Strings.Providers.Common.WindowThisMonth());
		return ProviderUsageResult.Success(
		[
			new MetricSnapshot
			{
				Id = "cost.month",
				Label = LocalizedTexts.Resolve(Strings.Providers.Anthropic.SpendThisMonth()),
				Value = cents / 100m,
				Unit = currency ?? string.Empty,
				Currency = currency,
				Direction = MetricDirection.Used,
				WindowLabel = window,
				Scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount())
			}
		]);
	}

	internal static ProviderUsageResult ParseUsageRows(JsonElement root)
	{
		if (!TryGetSingleRow(root, out var row, out var error))
		{
			return error!;
		}

		if (!row.HasValue)
		{
			return ProviderUsageResult.Success([]);
		}

		if (!row.Value.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Success([]);
		}

		var window = LocalizedTexts.Resolve(Strings.Providers.Common.WindowThisMonth());
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		var metrics = new List<MetricSnapshot>();
		if (ReadDecimal(usage, "total_tokens") is { } totalTokens)
		{
			metrics.Add(new MetricSnapshot
			{
				Id = "tokens.month",
				Label = LocalizedTexts.Resolve(Strings.Providers.Anthropic.TokensThisMonth()),
				Value = totalTokens,
				Unit = "tokens",
				Direction = MetricDirection.Used,
				WindowLabel = window,
				Scope = scope
			});
		}

		if (ReadDecimal(usage, "requests") is { } requests)
		{
			metrics.Add(new MetricSnapshot
			{
				Id = "requests.month",
				Label = LocalizedTexts.Resolve(Strings.Providers.Anthropic.RequestsThisMonth()),
				Value = requests,
				Unit = "requests",
				Direction = MetricDirection.Used,
				WindowLabel = window,
				Scope = scope
			});
		}

		return ProviderUsageResult.Success(metrics);
	}

	private static bool TryGetSingleRow(JsonElement root, out JsonElement? row, out ProviderUsageResult? error)
	{
		row = null;
		error = null;
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("data", out var data) ||
			data.ValueKind != JsonValueKind.Array)
		{
			error = ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-data");
			return false;
		}

		if (data.GetArrayLength() == 0)
		{
			return true;
		}

		if (data.GetArrayLength() > 1)
		{
			// Without grouping the Analytics API returns a single aggregate row; more than one row would
			// require adding provider rows, which this adapter deliberately never does.
			error = ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "unexpected-multiple-rows");
			return false;
		}

		row = data[0];
		return true;
	}

	private static decimal? ReadDecimal(JsonElement parent, string property)
	{
		return parent.TryGetProperty(property, out var element) ? ProviderHttp.ReadDecimal(element) : null;
	}

	private static void AddCosts(List<MetricSnapshot> metrics, IReadOnlyList<MetricSnapshot> parsed)
	{
		metrics.AddRange(parsed);
	}

	private static void AddUsage(List<MetricSnapshot> metrics, IReadOnlyList<MetricSnapshot> parsed)
	{
		metrics.AddRange(parsed);
	}
}
