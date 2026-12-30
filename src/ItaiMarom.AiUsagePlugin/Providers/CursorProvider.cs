using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using MacroDeck.Localization;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Cursor, experimental API-key adapter: reads the official Cursor Admin API team spending report with a
/// Team API key the user enters in the encrypted API key field (Basic auth). Each team member's
/// provider-supplied total spend and usage-based premium requests for the current billing cycle is shown
/// as its own metric; nothing is summed across members and no browser session cookie is used.
/// </summary>
internal sealed class CursorProvider : IUsageProvider
{
	public const string ProviderId = "cursor";

	public const string ApiBase = "https://api.cursor.com";

	public const int MaxPages = 10;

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
		if (connection.Secret(ConnectionKeys.ApiKey) is not { } key)
		{
			return ProviderUsageResult.Failed(FailureCategory.Configuration, "missing-api-key");
		}

		var client = _httpClientFactory.CreateClient(HttpClientNames.Provider);
		var metrics = new List<MetricSnapshot>();
		var seenMembers = new HashSet<string>(StringComparer.Ordinal);
		var seenSlugs = new HashSet<string>(StringComparer.Ordinal);
		var page = 1;
		var totalPages = 1;

		do
		{
			using var request = CreateRequest(key, page);
			using var response = await ProviderHttp
				.SendJsonAsync(client, request, _time, true, cancellationToken)
				.ConfigureAwait(false);
			if (!response.Succeeded)
			{
				return ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
			}

			if (!TryAppendPage(response.Json!.RootElement, metrics, seenMembers, seenSlugs, out totalPages))
			{
				return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-team-spend");
			}

			page++;
		}
		while (page <= totalPages && page <= MaxPages);

		return ProviderUsageResult.Success(metrics);
	}

	/// <summary>Parses the first page of a team spending response; exposed for contract tests.</summary>
	internal static ProviderUsageResult ParseTeamSpend(JsonElement root)
	{
		var metrics = new List<MetricSnapshot>();
		var seenMembers = new HashSet<string>(StringComparer.Ordinal);
		var seenSlugs = new HashSet<string>(StringComparer.Ordinal);
		return TryAppendPage(root, metrics, seenMembers, seenSlugs, out _)
			? ProviderUsageResult.Success(metrics)
			: ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-team-spend");
	}

	private static bool TryAppendPage(
		JsonElement root,
		List<MetricSnapshot> metrics,
		HashSet<string> seenMembers,
		HashSet<string> seenSlugs,
		out int totalPages)
	{
		totalPages = 1;
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("teamMemberSpend", out var members) ||
			members.ValueKind != JsonValueKind.Array)
		{
			return false;
		}

		if (root.TryGetProperty("totalPages", out var pagesElement) &&
			ProviderHttp.ReadLong(pagesElement) is { } pages &&
			pages > 1)
		{
			totalPages = (int)Math.Min(pages, 1000);
		}

		var window = LocalizedTexts.Resolve(Strings.Providers.Common.WindowBillingPeriod());
		var scope = LocalizedTexts.Resolve(Strings.Providers.Cursor.ScopeMember());
		foreach (var member in members.EnumerateArray())
		{
			if (member.ValueKind != JsonValueKind.Object)
			{
				continue;
			}

			var name = ReadString(member, "name");
			var email = ReadString(member, "email");
			var userId = ReadString(member, "userId");
			var display = name ?? email ?? userId;
			var memberKey = userId ?? email ?? display;
			if (display is null || memberKey is null || !seenMembers.Add(memberKey))
			{
				continue;
			}

			var slugBase = "member." + Slug(memberKey);
			var slug = slugBase;
			var suffix = 2;
			while (!seenSlugs.Add(slug))
			{
				slug = slugBase + "-" + suffix++;
			}

			if (member.TryGetProperty("overallSpendCents", out var spendElement) &&
				ProviderHttp.ReadDecimal(spendElement) is { } spendCents &&
				spendCents >= 0m)
			{
				metrics.Add(new MetricSnapshot
				{
					Id = slug + ".spend",
					Label = LocalizedTexts.Resolve(Strings.Providers.Cursor.MemberSpend(LocalizedText.FromLiteral(display))),
					Value = spendCents / 100m,
					Unit = "USD",
					Currency = "USD",
					Direction = MetricDirection.Used,
					WindowLabel = window,
					Scope = scope
				});
			}

			if (member.TryGetProperty("fastPremiumRequests", out var premiumElement) &&
				ProviderHttp.ReadDecimal(premiumElement) is { } premium &&
				premium >= 0m)
			{
				metrics.Add(new MetricSnapshot
				{
					Id = slug + ".premium",
					Label = LocalizedTexts.Resolve(Strings.Providers.Cursor.MemberPremiumRequests(LocalizedText.FromLiteral(display))),
					Value = premium,
					Unit = "requests",
					Direction = MetricDirection.Used,
					WindowLabel = window,
					Scope = scope
				});
			}
		}

		return true;
	}

	private static HttpRequestMessage CreateRequest(string key, int page)
	{
		var request = ProviderHttp.JsonRequest(HttpMethod.Post, new Uri(ApiBase + "/teams/spend"));
		request.Headers.Authorization = new AuthenticationHeaderValue(
			"Basic",
			Convert.ToBase64String(Encoding.UTF8.GetBytes(key + ":")));
		request.Content = new StringContent(
			"{\"page\":" + page.ToString(CultureInfo.InvariantCulture) + ",\"pageSize\":100}",
			Encoding.UTF8,
			"application/json");
		return request;
	}

	private static string? ReadString(JsonElement parent, string property)
	{
		if (!parent.TryGetProperty(property, out var element) || element.ValueKind != JsonValueKind.String)
		{
			return null;
		}

		var value = element.GetString()?.Trim();
		return string.IsNullOrEmpty(value) ? null : value;
	}

	private static string Slug(string text)
	{
		var builder = new StringBuilder(text.Length);
		foreach (var c in text.ToLowerInvariant())
		{
			if (char.IsLetterOrDigit(c) && c < 128)
			{
				builder.Append(c);
			}
			else if (builder.Length > 0 && builder[^1] != '-')
			{
				builder.Append('-');
			}
		}

		var result = builder.ToString().Trim('-');
		return result.Length == 0 ? "member" : result[..Math.Min(result.Length, 44)];
	}
}
