using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Synthetic, experimental: reads the published GET /v2/quotas endpoint. The documented subscription
/// counter and the newer weekly, rolling, search and tool-call fields the endpoint returns are mapped as
/// supplied; a missing field is omitted, never zero. Only live-verified once someone runs it against a real key.
/// </summary>
internal sealed class SyntheticProvider : IUsageProvider
{
	public const string ProviderId = "synthetic";

	public const string ApiBase = "https://api.synthetic.new";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public SyntheticProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/v2/quotas"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseQuotas(response.Json!.RootElement)
			: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
	}

	internal static ProviderUsageResult ParseQuotas(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-quotas");
		}

		var source = root.TryGetProperty("data", out var wrapped) && wrapped.ValueKind == JsonValueKind.Object
			? wrapped
			: root;
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		var metrics = new List<MetricSnapshot>();
		var seen = new HashSet<string>(StringComparer.Ordinal);

		if (TryGetObject(source, "subscription", out var subscription))
		{
			AddUsed(metrics, seen, subscription, "subscription.requests", LocalizedTexts.Resolve(Strings.Providers.Synthetic.SubscriptionRequests()), "requests", LocalizedTexts.Resolve(Strings.Providers.Common.WindowBillingPeriod()), MetricPeriod.Monthly, scope);
		}

		if (TryGetObject(source, "search", out var search) && TryGetObject(search, "hourly", out var hourly))
		{
			AddUsed(metrics, seen, hourly, "search.hourly", LocalizedTexts.Resolve(Strings.Providers.Synthetic.SearchHourly()), "requests", LocalizedTexts.Resolve(Strings.Providers.Common.WindowHourly()), MetricPeriod.Hourly, scope);
		}

		foreach (var name in new[] { "freeToolCalls", "toolCallDiscounts" })
		{
			if (TryGetObject(source, name, out var toolCalls))
			{
				AddUsed(metrics, seen, toolCalls, "tool_calls.daily", LocalizedTexts.Resolve(Strings.Providers.Synthetic.FreeToolCalls()), "requests", LocalizedTexts.Resolve(Strings.Providers.Common.WindowDaily()), MetricPeriod.Daily, scope);
				break;
			}
		}

		if (TryGetObject(source, "rollingFiveHourLimit", out var rolling) &&
			TryGetDecimal(rolling, "remaining") is { } rollingRemaining &&
			TryGetDecimal(rolling, "max") is { } rollingMax &&
			seen.Add("rolling.requests"))
		{
			metrics.Add(new MetricSnapshot
			{
				Id = "rolling.requests",
				Label = LocalizedTexts.Resolve(Strings.Providers.Synthetic.RollingRequests()),
				Value = rollingRemaining,
				Limit = rollingMax,
				Unit = "requests",
				Direction = MetricDirection.Remaining,
				WindowLabel = LocalizedTexts.Resolve(Strings.Providers.Common.WindowRollingFiveHours()),
				Period = MetricPeriod.RollingFiveHours,
				Scope = scope,
				LimitReached = rolling.TryGetProperty("limited", out var limited) && limited.ValueKind == JsonValueKind.True
			});
		}

		var weeklyCredits = false;
		if (TryGetObject(source, "weeklyTokenLimit", out var weekly) &&
			TryGetDecimal(weekly, "remainingCredits") is { } remainingCredits &&
			TryGetDecimal(weekly, "maxCredits") is { } maxCredits &&
			seen.Add("weekly.credits"))
		{
			weeklyCredits = true;
			metrics.Add(new MetricSnapshot
			{
				Id = "weekly.credits",
				Label = LocalizedTexts.Resolve(Strings.Providers.Synthetic.WeeklyCredits()),
				Value = remainingCredits,
				Limit = maxCredits,
				Unit = "credits",
				Direction = MetricDirection.Remaining,
				WindowLabel = LocalizedTexts.Resolve(Strings.Providers.Common.WindowWeekly()),
				Period = MetricPeriod.Weekly,
				ResetsAt = weekly.TryGetProperty("nextRegenAt", out var weeklyReset) ? ProviderHttp.ReadTimestamp(weeklyReset) : null,
				Scope = scope
			});
		}

		if (!weeklyCredits &&
			TryGetObject(source, "planWeeklyLimit", out var planWeekly) &&
			TryGetDecimal(planWeekly, "percentRemaining") is { } percentRemaining &&
			seen.Add("weekly.percent"))
		{
			metrics.Add(new MetricSnapshot
			{
				Id = "weekly.percent",
				Label = LocalizedTexts.Resolve(Strings.Providers.Synthetic.WeeklyPercentRemaining()),
				Value = percentRemaining,
				Unit = "%",
				Direction = MetricDirection.Remaining,
				WindowLabel = LocalizedTexts.Resolve(Strings.Providers.Common.WindowWeekly()),
				Period = MetricPeriod.Weekly,
				ResetsAt = planWeekly.TryGetProperty("nextRegenAt", out var planReset) ? ProviderHttp.ReadTimestamp(planReset) : null,
				Scope = scope
			});
		}

		if (metrics.Count == 0)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-quotas");
		}

		return ProviderUsageResult.Success(metrics);
	}

	private static void AddUsed(
		List<MetricSnapshot> metrics,
		HashSet<string> seen,
		JsonElement item,
		string id,
		string label,
		string unit,
		string window,
		MetricPeriod period,
		string scope)
	{
		if (!seen.Add(id) ||
			TryGetDecimal(item, "requests") is not { } used ||
			TryGetDecimal(item, "limit") is not { } limit)
		{
			return;
		}

		metrics.Add(new MetricSnapshot
		{
			Id = id,
			Label = label,
			Value = used,
			Limit = limit,
			Unit = unit,
			Direction = MetricDirection.Used,
			WindowLabel = window,
			Period = period,
			ResetsAt = item.TryGetProperty("renewsAt", out var renews) ? ProviderHttp.ReadTimestamp(renews) : null,
			Scope = scope
		}.WithDerivedPercent());
	}

	private static bool TryGetObject(JsonElement parent, string name, out JsonElement value)
	{
		if (parent.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object)
		{
			return true;
		}

		value = default;
		return false;
	}

	private static decimal? TryGetDecimal(JsonElement parent, string name)
	{
		return parent.TryGetProperty(name, out var element) ? ProviderHttp.ReadDecimal(element) : null;
	}
}
