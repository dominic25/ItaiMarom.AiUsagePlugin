using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Cursor, experimental browser-session provider: uses the cursor.com session cookie the user copied from
/// their signed-in browser (stored only in Macro Deck's encrypted secret field) to read the same usage
/// summary the Cursor dashboard calls. No API key is needed. The endpoint is unofficial, the session expires
/// and the dashboard API may change without notice.
/// </summary>
internal sealed class CursorProvider : IUsageProvider
{
	public const string ProviderId = "cursor";

	public const string UsageUrl = "https://cursor.com/api/usage-summary";

	public const string SessionCookieName = "WorkosCursorSessionToken";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public CursorProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
	{
		_httpClientFactory = httpClientFactory;
		_time = time;
	}

	public string Id => ProviderId;

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		if (connection.Secret(ConnectionKeys.ApiKey) is not { } raw || !SessionCookie.TryNormalize(raw, out var normalized))
		{
			return ProviderUsageResult.Failed(FailureCategory.Configuration, "missing-session-cookie");
		}

		var cookie = NormalizeCookie(normalized);
		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(UsageUrl));
		SessionCookie.Apply(request, cookie);
		request.Headers.TryAddWithoutValidation("Origin", "https://cursor.com");
		request.Headers.TryAddWithoutValidation("Referer", "https://cursor.com/dashboard/usage");
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);

		if (!response.Succeeded)
		{
			return response.Failure == FailureCategory.Authentication
				? ProviderUsageResult.Failed(FailureCategory.Authentication, "cursor-session-required")
				: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
		}

		return ParseUsage(response.Json!.RootElement);
	}

	/// <summary>Accepts a full Cookie header, the named cookie, or the bare WorkosCursorSessionToken value.</summary>
	internal static string NormalizeCookie(string cookie)
	{
		if (cookie.Contains(SessionCookieName + "=", StringComparison.OrdinalIgnoreCase) ||
			cookie.Contains('=') ||
			cookie.Contains(';'))
		{
			return cookie;
		}

		return cookie.StartsWith("user_", StringComparison.Ordinal) ||
			cookie.Contains("::", StringComparison.Ordinal) ||
			cookie.Contains("%3A%3A", StringComparison.OrdinalIgnoreCase)
			? SessionCookieName + "=" + cookie
			: cookie;
	}

	internal static ProviderUsageResult ParseUsage(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-usage");
		}

		var inventory = new List<InventoryItem>();
		string? membershipType = null;
		if (root.TryGetProperty("membershipType", out var membershipElement) &&
			membershipElement.ValueKind == JsonValueKind.String &&
			membershipElement.GetString() is { Length: > 0 } membership)
		{
			membershipType = membership;
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.Plan()), membership));
		}

		var plan = default(JsonElement?);
		if (root.TryGetProperty("individualUsage", out var individual) &&
			individual.ValueKind == JsonValueKind.Object &&
			individual.TryGetProperty("plan", out var individualPlan) &&
			individualPlan.ValueKind == JsonValueKind.Object)
		{
			plan = individualPlan;
		}
		else if (root.TryGetProperty("planUsage", out var currentPlan) && currentPlan.ValueKind == JsonValueKind.Object)
		{
			plan = currentPlan;
		}

		DateTimeOffset? resetsAt = null;
		if (root.TryGetProperty("billingCycleEnd", out var cycleEnd))
		{
			resetsAt = ProviderHttp.ReadTimestamp(cycleEnd);
		}

		var metrics = new List<MetricSnapshot>();
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		var window = LocalizedTexts.Resolve(Strings.Providers.Common.WindowBillingPeriod());
		if (plan is { } planObject)
		{
			AddPercent(metrics, planObject, "totalPercentUsed", "total", LocalizedTexts.Resolve(Strings.Providers.Cursor.TotalUsage()), resetsAt, window, scope);
			AddPercent(metrics, planObject, "autoPercentUsed", "auto", LocalizedTexts.Resolve(Strings.Providers.Cursor.AutoUsage()), resetsAt, window, scope);
			AddPercent(metrics, planObject, "apiPercentUsed", "api", LocalizedTexts.Resolve(Strings.Providers.Cursor.ApiUsage()), resetsAt, window, scope);
		}

		var unlimited = root.TryGetProperty("isUnlimited", out var unlimitedElement) && unlimitedElement.ValueKind == JsonValueKind.True;
		if (metrics.Count == 0 && !unlimited)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-usage");
		}

		return ProviderUsageResult.Success(metrics, inventory);
	}

	private static void AddPercent(
		List<MetricSnapshot> metrics,
		JsonElement plan,
		string property,
		string id,
		string label,
		DateTimeOffset? resetsAt,
		string window,
		string scope)
	{
		if (!plan.TryGetProperty(property, out var element) ||
			ProviderHttp.ReadDecimal(element) is not { } percent ||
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
			WindowLabel = window,
			Period = MetricPeriod.Monthly,
			ResetsAt = resetsAt,
			Scope = scope,
			LimitReached = percent >= 100m
		});
	}
}
