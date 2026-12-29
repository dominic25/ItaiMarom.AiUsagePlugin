using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// MiniMax M Plan, experimental: reads the published token-plan usage endpoint that reports the 5-hour and
/// weekly window used percentages and their reset times. Only live-verified once someone runs it with a real
/// M Plan key; until then the picker labels it experimental.
/// </summary>
internal sealed class MiniMaxProvider : IUsageProvider
{
	public const string ProviderId = "minimax";

	public const string ApiBase = "https://api.minimax.io";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public MiniMaxProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/backend/account/token_plan/remains_percent"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseUsage(response.Json!.RootElement)
			: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
	}

	internal static ProviderUsageResult ParseUsage(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-usage");
		}

		if (root.TryGetProperty("base_resp", out var baseResp) &&
			baseResp.ValueKind == JsonValueKind.Object &&
			baseResp.TryGetProperty("status_code", out var statusElement) &&
			ProviderHttp.ReadLong(statusElement) is { } statusCode &&
			statusCode != 0)
		{
			return statusCode switch
			{
				1016 => ProviderUsageResult.Failed(FailureCategory.Authentication),
				1003 => ProviderUsageResult.Failed(FailureCategory.Entitlement),
				_ => ProviderUsageResult.Failed(FailureCategory.Rejected, "minimax-status-" + statusCode.ToString(CultureInfo.InvariantCulture))
			};
		}

		if (!root.TryGetProperty("model_remains", out var remains) || remains.ValueKind != JsonValueKind.Array)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-usage");
		}

		var entry = default(JsonElement);
		var found = false;
		foreach (var item in remains.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Object)
			{
				continue;
			}

			if (!found)
			{
				entry = item;
				found = true;
			}

			if (item.TryGetProperty("model_name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() == "general")
			{
				entry = item;
				break;
			}
		}

		if (!found)
		{
			return ProviderUsageResult.Success([]);
		}

		var metrics = new List<MetricSnapshot>();
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		AddWindow(
			metrics,
			entry,
			usedProperty: "current_interval_used_percent",
			statusProperty: "current_interval_status",
			endProperty: "end_time",
			id: "five_hour",
			label: LocalizedTexts.Resolve(Strings.Providers.MiniMax.FiveHour()),
			scope: scope);
		AddWindow(
			metrics,
			entry,
			usedProperty: "current_weekly_used_percent",
			statusProperty: "current_weekly_status",
			endProperty: "weekly_end_time",
			id: "weekly",
			label: LocalizedTexts.Resolve(Strings.Providers.MiniMax.Weekly()),
			scope: scope);
		return ProviderUsageResult.Success(metrics);
	}

	private static void AddWindow(
		List<MetricSnapshot> metrics,
		JsonElement entry,
		string usedProperty,
		string statusProperty,
		string endProperty,
		string id,
		string label,
		string scope)
	{
		var used = ReadPercent(entry, usedProperty);
		var status = entry.TryGetProperty(statusProperty, out var statusElement) ? ProviderHttp.ReadLong(statusElement) : null;
		if (used is not { } percent || percent < 0m || status == 3)
		{
			return;
		}

		var resetsAt = entry.TryGetProperty(endProperty, out var endElement) ? ProviderHttp.ReadTimestamp(endElement) : null;
		metrics.Add(new MetricSnapshot
		{
			Id = id,
			Label = label,
			Unit = "%",
			PercentUsed = percent,
			PercentIsSupplied = true,
			Direction = MetricDirection.Used,
			WindowLabel = label,
			Period = id == "five_hour"
				? MetricPeriod.RollingFiveHours
				: id == "weekly" ? MetricPeriod.Weekly : MetricPeriod.None,
			ResetsAt = resetsAt,
			Scope = scope,
			LimitReached = status == 2 || percent >= 100m
		});
	}

	private static decimal? ReadPercent(JsonElement parent, string property)
	{
		if (!parent.TryGetProperty(property, out var element))
		{
			return null;
		}

		if (ProviderHttp.ReadDecimal(element) is { } direct)
		{
			return direct;
		}

		if (element.ValueKind != JsonValueKind.String || element.GetString() is not { } text)
		{
			return null;
		}

		var trimmed = text.Trim();
		if (trimmed.EndsWith('%'))
		{
			trimmed = trimmed[..^1].Trim();
		}

		return decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
	}
}
