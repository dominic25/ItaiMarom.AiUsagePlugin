using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// OpenAI, experimental: reads the organization Costs and Usage Admin APIs with an Admin API key. The
/// Costs endpoint only returns daily UTC buckets, so the adapter reads today's and yesterday's single
/// supplied bucket totals and never sums buckets into a fabricated monthly total. Usage reads today's
/// aggregated token and request counts from the completions usage endpoint.
/// </summary>
internal sealed class OpenAiProvider : IUsageProvider
{
	public const string ProviderId = "openai";

	public const string ApiBase = "https://api.openai.com/v1";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public OpenAiProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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
		var todayStart = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
		var todayStartUnix = todayStart.ToUnixTimeSeconds();
		var todayEndUnix = Math.Max(now.ToUnixTimeSeconds(), todayStartUnix + 1);
		var metrics = new List<MetricSnapshot>();

		var todayCosts = await FetchCostsAsync(key, todayStartUnix, todayEndUnix, cancellationToken).ConfigureAwait(false);
		if (!todayCosts.Succeeded)
		{
			return todayCosts;
		}

		AddCost(metrics, todayCosts.Metrics, "cost.today", LocalizedTexts.Resolve(Strings.Providers.OpenAi.SpendToday()), LocalizedTexts.Resolve(Strings.Providers.Common.WindowTodayUtc()));

		var usage = await FetchUsageCountsAsync(key, todayStartUnix, todayEndUnix, cancellationToken).ConfigureAwait(false);
		if (!usage.Succeeded)
		{
			return usage;
		}

		AddCounts(metrics, usage.Metrics);

		var yesterdayStartUnix = todayStart.AddDays(-1).ToUnixTimeSeconds();
		var yesterdayCosts = await FetchCostsAsync(key, yesterdayStartUnix, todayStartUnix, cancellationToken).ConfigureAwait(false);
		if (yesterdayCosts.Succeeded)
		{
			AddCost(metrics, yesterdayCosts.Metrics, "cost.yesterday", LocalizedTexts.Resolve(Strings.Providers.OpenAi.SpendYesterday()), LocalizedTexts.Resolve(Strings.Providers.OpenAi.WindowYesterdayUtc()));
		}

		return ProviderUsageResult.Success(metrics);
	}

	private async Task<ProviderUsageResult> FetchCostsAsync(
		string key,
		long startUnix,
		long endUnix,
		CancellationToken cancellationToken)
	{
		var uri = new Uri($"{ApiBase}/organization/costs?start_time={startUnix.ToString(CultureInfo.InvariantCulture)}&end_time={endUnix.ToString(CultureInfo.InvariantCulture)}&bucket_width=1d&limit=1");
		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, uri);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseCosts(response.Json!.RootElement)
			: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
	}

	private async Task<ProviderUsageResult> FetchUsageCountsAsync(
		string key,
		long startUnix,
		long endUnix,
		CancellationToken cancellationToken)
	{
		var uri = new Uri($"{ApiBase}/organization/usage/completions?start_time={startUnix.ToString(CultureInfo.InvariantCulture)}&end_time={endUnix.ToString(CultureInfo.InvariantCulture)}&bucket_width=1d&limit=1");
		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, uri);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseCounts(response.Json!.RootElement)
			: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
	}

	/// <summary>
	/// Reads one supplied daily cost bucket. Without grouping the Costs API returns one result per bucket;
	/// if a response carries more than one result the adapter omits the metric rather than adding them.
	/// </summary>
	internal static ProviderUsageResult ParseCosts(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("data", out var data) ||
			data.ValueKind != JsonValueKind.Array)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-costs");
		}

		foreach (var bucket in data.EnumerateArray())
		{
			if (bucket.ValueKind != JsonValueKind.Object ||
				!bucket.TryGetProperty("results", out var results) ||
				results.ValueKind != JsonValueKind.Array ||
				results.GetArrayLength() != 1)
			{
				continue;
			}

			var result = results[0];
			if (result.ValueKind != JsonValueKind.Object ||
				!result.TryGetProperty("amount", out var amount) ||
				amount.ValueKind != JsonValueKind.Object ||
				!amount.TryGetProperty("value", out var valueElement) ||
				ProviderHttp.ReadDecimal(valueElement) is not { } value)
			{
				continue;
			}

			var currency = amount.TryGetProperty("currency", out var currencyElement) && currencyElement.ValueKind == JsonValueKind.String
				? currencyElement.GetString()?.Trim().ToUpperInvariant()
				: null;
			var range = string.Empty;
			if (bucket.TryGetProperty("start_time", out var startElement) && bucket.TryGetProperty("end_time", out var endElement) &&
				ProviderHttp.ReadLong(startElement) is { } start && ProviderHttp.ReadLong(endElement) is { } end)
			{
				range = $"{DateTimeOffset.FromUnixTimeSeconds(start).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}/{DateTimeOffset.FromUnixTimeSeconds(end).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
			}

			return ProviderUsageResult.Success(
			[
				new MetricSnapshot
				{
					Id = "cost.bucket",
					Label = "Daily cost",
					Value = value,
					Unit = currency ?? string.Empty,
					Currency = currency,
					Direction = MetricDirection.Used,
					Scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount()),
					WindowLabel = range.Length > 0 ? range : null
				}
			]);
		}

		return ProviderUsageResult.Success([]);
	}

	internal static ProviderUsageResult ParseCounts(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("data", out var data) ||
			data.ValueKind != JsonValueKind.Array)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-usage");
		}

		foreach (var bucket in data.EnumerateArray())
		{
			if (bucket.ValueKind != JsonValueKind.Object ||
				!bucket.TryGetProperty("results", out var results) ||
				results.ValueKind != JsonValueKind.Array ||
				results.GetArrayLength() != 1)
			{
				continue;
			}

			var result = results[0];
			if (result.ValueKind != JsonValueKind.Object)
			{
				continue;
			}

			var metrics = new List<MetricSnapshot>();
			var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
			var window = LocalizedTexts.Resolve(Strings.Providers.Common.WindowTodayUtc());
			if (ReadDecimal(result, "input_tokens") is { } inputTokens)
			{
				metrics.Add(new MetricSnapshot
				{
					Id = "tokens.input.today",
					Label = LocalizedTexts.Resolve(Strings.Providers.OpenAi.InputTokensToday()),
					Value = inputTokens,
					Unit = "tokens",
					Direction = MetricDirection.Used,
					WindowLabel = window,
					Scope = scope
				});
			}

			if (ReadDecimal(result, "output_tokens") is { } outputTokens)
			{
				metrics.Add(new MetricSnapshot
				{
					Id = "tokens.output.today",
					Label = LocalizedTexts.Resolve(Strings.Providers.OpenAi.OutputTokensToday()),
					Value = outputTokens,
					Unit = "tokens",
					Direction = MetricDirection.Used,
					WindowLabel = window,
					Scope = scope
				});
			}

			if (ReadDecimal(result, "num_model_requests") is { } requests)
			{
				metrics.Add(new MetricSnapshot
				{
					Id = "requests.today",
					Label = LocalizedTexts.Resolve(Strings.Providers.OpenAi.RequestsToday()),
					Value = requests,
					Unit = "requests",
					Direction = MetricDirection.Used,
					WindowLabel = window,
					Scope = scope
				});
			}

			return ProviderUsageResult.Success(metrics);
		}

		return ProviderUsageResult.Success([]);
	}

	private static decimal? ReadDecimal(JsonElement parent, string property)
	{
		return parent.TryGetProperty(property, out var element) ? ProviderHttp.ReadDecimal(element) : null;
	}

	private static void AddCost(List<MetricSnapshot> metrics, IReadOnlyList<MetricSnapshot> parsed, string id, string label, string window)
	{
		if (parsed.Count != 1)
		{
			return;
		}

		var source = parsed[0];
		metrics.Add(new MetricSnapshot
		{
			Id = id,
			Label = label,
			Value = source.Value,
			Unit = source.Unit,
			Currency = source.Currency,
			Direction = MetricDirection.Used,
			WindowLabel = window,
			Scope = source.Scope
		});
	}

	private static void AddCounts(List<MetricSnapshot> metrics, IReadOnlyList<MetricSnapshot> parsed)
	{
		metrics.AddRange(parsed);
	}
}
