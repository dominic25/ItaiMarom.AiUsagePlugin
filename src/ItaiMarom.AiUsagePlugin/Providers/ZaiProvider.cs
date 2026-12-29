using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Z.AI / BigModel coding-plan quota monitor, experimental: reads the quota limit endpoint the provider's
/// own coding-plan usage tools call. The endpoint is provider-internal and may change without notice, so
/// the adapter is labelled experimental. Two configurations cover the global and China hosts; they share
/// the same response shape.
/// </summary>
internal sealed class ZaiProvider : IUsageProvider
{
	public const string GlobalProviderId = "zai";

	public const string ChinaProviderId = "zhipu";

	public const string GlobalBaseUrl = "https://api.z.ai";

	public const string ChinaBaseUrl = "https://open.bigmodel.cn";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;
	private readonly string _providerId;
	private readonly string _baseUrl;

	public ZaiProvider(IHttpClientFactory httpClientFactory, TimeProvider time, string providerId, string baseUrl)
	{
		_httpClientFactory = httpClientFactory;
		_time = time;
		_providerId = providerId;
		_baseUrl = baseUrl;
	}

	public string Id => _providerId;

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		if (connection.Secret(ConnectionKeys.ApiKey) is not { } key)
		{
			return ProviderUsageResult.Failed(FailureCategory.Configuration, "missing-api-key");
		}

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(_baseUrl + "/api/monitor/usage/quota/limit"));
		// The monitor endpoint authenticates with the raw API key; a "Bearer " prefix is rejected.
		request.Headers.TryAddWithoutValidation("Authorization", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseQuota(response.Json!.RootElement)
			: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
	}

	internal static ProviderUsageResult ParseQuota(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-quota");
		}

		var explicitFailure = root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False;
		if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
		{
			return explicitFailure
				? ProviderUsageResult.Success([])
				: ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-quota");
		}

		var inventory = new List<InventoryItem>();
		if (data.TryGetProperty("level", out var levelElement) &&
			levelElement.ValueKind == JsonValueKind.String &&
			levelElement.GetString() is { Length: > 0 } level)
		{
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.Plan()), level));
		}

		if (!data.TryGetProperty("limits", out var limits) || limits.ValueKind != JsonValueKind.Array)
		{
			return explicitFailure
				? ProviderUsageResult.Success([], inventory)
				: ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-limits");
		}

		var metrics = new List<MetricSnapshot>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		foreach (var limit in limits.EnumerateArray())
		{
			if (limit.ValueKind != JsonValueKind.Object)
			{
				continue;
			}

			var type = limit.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
				? typeElement.GetString()
				: null;
			var unit = limit.TryGetProperty("unit", out var unitElement) ? ProviderHttp.ReadLong(unitElement) : null;
			var number = limit.TryGetProperty("number", out var numberElement) ? ProviderHttp.ReadLong(numberElement) : null;
			var percent = limit.TryGetProperty("percentage", out var percentElement) ? ProviderHttp.ReadDecimal(percentElement) : null;
			var resetsAt = limit.TryGetProperty("nextResetTime", out var resetElement) ? ProviderHttp.ReadTimestamp(resetElement) : null;

			if (type == "TOKENS_LIMIT")
			{
				string? id = null;
				string? label = null;
				if (unit == 3 && number == 5)
				{
					id = "five_hour";
					label = LocalizedTexts.Resolve(Strings.Providers.Zai.FiveHour());
				}
				else if (unit == 6)
				{
					id = "weekly";
					label = LocalizedTexts.Resolve(Strings.Providers.Zai.Weekly());
				}
				else if (unit is null && number is null)
				{
					// Older payloads carried one TOKENS_LIMIT row without a window pair; the usage plugin
					// reads it as the 5-hour window.
					id = "five_hour";
					label = LocalizedTexts.Resolve(Strings.Providers.Zai.FiveHour());
				}

				if (id is null || label is null || percent is not { } usedPercent || usedPercent < 0m || !seen.Add(id))
				{
					continue;
				}

				metrics.Add(new MetricSnapshot
				{
					Id = id,
					Label = label,
					Unit = "%",
					PercentUsed = usedPercent,
					PercentIsSupplied = true,
					Direction = MetricDirection.Used,
					WindowLabel = label,
					Period = id == "five_hour" ? MetricPeriod.RollingFiveHours : MetricPeriod.Weekly,
					ResetsAt = resetsAt,
					Scope = scope,
					LimitReached = usedPercent >= 100m
				});
			}
			else if (type == "TIME_LIMIT" && unit == 5 && number == 1 && seen.Add("tools"))
			{
				if (TryGetDecimal(limit, "currentValue") is not { } used || TryGetDecimal(limit, "usage") is not { } quota)
				{
					continue;
				}

				var supplied = percent is { } p && p >= 0m ? p : (decimal?)null;
				var derivedPercent = supplied ?? MetricSnapshot.PercentFrom(used, quota);
				metrics.Add(new MetricSnapshot
				{
					Id = "tools",
					Label = LocalizedTexts.Resolve(Strings.Providers.Zai.ToolCalls()),
					Value = used,
					Limit = quota,
					Unit = "requests",
					Direction = MetricDirection.Used,
					PercentUsed = derivedPercent,
					PercentIsSupplied = supplied is not null,
					WindowLabel = LocalizedTexts.Resolve(Strings.Providers.Common.WindowMonthly()),
					Period = MetricPeriod.Monthly,
					ResetsAt = resetsAt,
					Scope = scope,
					LimitReached = derivedPercent is >= 100m
				});
			}
		}

		return ProviderUsageResult.Success(metrics, inventory);
	}

	private static decimal? TryGetDecimal(JsonElement parent, string name)
	{
		return parent.TryGetProperty(name, out var element) ? ProviderHttp.ReadDecimal(element) : null;
	}
}
