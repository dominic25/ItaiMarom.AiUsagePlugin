using System.Net;
using System.Text;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using MacroDeck.Localization;
using MacroDeck.Plugin.Testing;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class CursorProviderTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

	private const string PageOneBody = """
		{
		  "teamMemberSpend": [
		    {
		      "userId": "user_alex",
		      "name": "Alex",
		      "email": "developer@company.com",
		      "role": "member",
		      "spendCents": 2450.125487,
		      "includedSpendCents": 0,
		      "overallSpendCents": 2450.125487,
		      "fastPremiumRequests": 1250,
		      "hardLimitOverrideDollars": 100,
		      "monthlyLimitDollars": 200,
		      "effectivePerUserLimitDollars": 100
		    },
		    {
		      "userId": "user_sam",
		      "name": "Sam",
		      "email": "admin@company.com",
		      "role": "owner",
		      "spendCents": 1875.500123,
		      "overallSpendCents": 3200.750456,
		      "fastPremiumRequests": 980,
		      "monthlyLimitDollars": null
		    }
		  ],
		  "period": { "startDate": 1790812800000, "endDate": 1793491200000 },
		  "subscriptionCycleStart": 1790812800000,
		  "totalMembers": 2,
		  "totalPages": 1,
		  "limitedUsersCount": 0,
		  "maxUserSpendCents": 3200.750456
		}
		""";

	[Test]
	public void Parses_team_member_spend_and_premium_requests_per_member_without_summing()
	{
		using var document = JsonDocument.Parse(PageOneBody);
		var result = CursorProvider.ParseTeamSpend(document.RootElement);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(result.Metrics, Has.Count.EqualTo(4));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics.Keys, Is.EquivalentTo(new List<string>
			{
				"member.user-alex.spend", "member.user-alex.premium", "member.user-sam.spend", "member.user-sam.premium"
			}));
			var alexSpend = metrics["member.user-alex.spend"];
			Assert.That(alexSpend.Value, Is.EqualTo(24.50125487m), "cents are normalized exactly to USD");
			Assert.That(alexSpend.Unit, Is.EqualTo("USD"));
			Assert.That(alexSpend.Currency, Is.EqualTo("USD"));
			Assert.That(alexSpend.Direction, Is.EqualTo(MetricDirection.Used));
			Assert.That(alexSpend.Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.Cursor.MemberSpend(LocalizedText.FromLiteral("Alex")))));
			Assert.That(alexSpend.WindowLabel, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.Common.WindowBillingPeriod())));
			Assert.That(alexSpend.Scope, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.Cursor.ScopeMember())));
			Assert.That(alexSpend.PercentUsed, Is.Null, "the API supplies no comparable limit for overall spend");
			Assert.That(alexSpend.Limit, Is.Null);
			var alexPremium = metrics["member.user-alex.premium"];
			Assert.That(alexPremium.Value, Is.EqualTo(1250m));
			Assert.That(alexPremium.Unit, Is.EqualTo("requests"));
			Assert.That(alexPremium.Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.Cursor.MemberPremiumRequests(LocalizedText.FromLiteral("Alex")))));
			Assert.That(metrics["member.user-sam.spend"].Value, Is.EqualTo(32.00750456m));
			Assert.That(metrics["member.user-sam.premium"].Value, Is.EqualTo(980m));
		});
	}

	[Test]
	public void Falls_back_to_email_or_user_id_and_deduplicates_slugs_and_members()
	{
		using var document = JsonDocument.Parse("""
			{
			  "teamMemberSpend": [
			    { "userId": "user_1", "email": "first@example.com", "overallSpendCents": 100 },
			    { "userId": "user_1", "email": "first@example.com", "overallSpendCents": 999 },
			    { "userId": "user_2", "email": "second@example.com", "fastPremiumRequests": 4 },
			    { "userId": "user_3", "name": "", "email": "", "fastPremiumRequests": 5 }
			  ]
			}
			""");
		var result = CursorProvider.ParseTeamSpend(document.RootElement);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(result.Metrics.Select(metric => metric.Id), Is.EqualTo(new List<string> { "member.user-1.spend", "member.user-2.premium", "member.user-3.premium" }));
		Assert.That(result.Metrics[1].Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.Cursor.MemberPremiumRequests(LocalizedText.FromLiteral("second@example.com")))));
		Assert.That(result.Metrics[2].Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.Cursor.MemberPremiumRequests(LocalizedText.FromLiteral("user_3")))));

		using var slugCollision = JsonDocument.Parse("""
			{ "teamMemberSpend": [
			  { "userId": "user-a", "name": "One", "fastPremiumRequests": 1 },
			  { "userId": "user_a", "name": "Two", "fastPremiumRequests": 2 }
			] }
			""");
		var collisions = CursorProvider.ParseTeamSpend(slugCollision.RootElement);
		Assert.That(collisions.Metrics.Select(metric => metric.Id), Is.EqualTo(new List<string> { "member.user-a.premium", "member.user-a-2.premium" }));
	}

	[Test]
	public void Empty_report_is_valid_and_bad_shapes_fail()
	{
		using var empty = JsonDocument.Parse("""{ "teamMemberSpend": [] }""");
		var emptyResult = CursorProvider.ParseTeamSpend(empty.RootElement);
		Assert.That(emptyResult.Succeeded, Is.True);
		Assert.That(emptyResult.Metrics, Is.Empty);

		using var missing = JsonDocument.Parse("""{ "totalMembers": 0 }""");
		Assert.That(CursorProvider.ParseTeamSpend(missing.RootElement).Failure, Is.EqualTo(FailureCategory.InvalidResponse));

		using var array = JsonDocument.Parse("[]");
		Assert.That(CursorProvider.ParseTeamSpend(array.RootElement).Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	[Test]
	public async Task Fetch_posts_to_teams_spend_with_basic_auth_and_follows_pages()
	{
		var handler = new StubHandler(async (request, cancellationToken) =>
		{
			var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
			return body.Contains("\"page\":2", StringComparison.Ordinal)
				? StubHandler.Json(HttpStatusCode.OK, """{ "teamMemberSpend": [ { "userId": "user_b", "name": "Sam", "overallSpendCents": 250, "fastPremiumRequests": 3 } ], "totalMembers": 2, "totalPages": 2 }""")
				: StubHandler.Json(HttpStatusCode.OK, """{ "teamMemberSpend": [ { "userId": "user_a", "name": "Alex", "overallSpendCents": 100, "fastPremiumRequests": 2 } ], "totalMembers": 2, "totalPages": 2 }""");
		});
		var provider = new CursorProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(CursorProvider.ProviderId, "crsr_test"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.CallCount, Is.EqualTo(2));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.That(metrics.Keys, Is.EquivalentTo(new List<string>
		{
			"member.user-a.spend", "member.user-a.premium", "member.user-b.spend", "member.user-b.premium"
		}));
		Assert.That(metrics["member.user-a.spend"].Value, Is.EqualTo(1m));
		Assert.That(metrics["member.user-b.spend"].Value, Is.EqualTo(2.5m));
		Assert.That(metrics["member.user-b.premium"].Value, Is.EqualTo(3m));
		Assert.That(handler.RequestBodies, Is.EqualTo(new List<string> { "{\"page\":1,\"pageSize\":100}", "{\"page\":2,\"pageSize\":100}" }));
		var expectedAuth = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("crsr_test:"));
		Assert.Multiple(() =>
		{
			foreach (var request in handler.Requests)
			{
				Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
				Assert.That(request.RequestUri!.AbsoluteUri, Is.EqualTo("https://api.cursor.com/teams/spend"));
				Assert.That(request.Headers.Authorization!.ToString(), Is.EqualTo(expectedAuth));
				Assert.That(request.Content!.Headers.ContentType!.MediaType, Is.EqualTo("application/json"));
			}
		});
	}

	[Test]
	public async Task Missing_key_and_http_failures_are_reported_honestly()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.Unauthorized, """{ "error": "Unauthorized" }"""));
		var provider = new CursorProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var missingKey = await provider.FetchUsageAsync(Fixtures.Keyed(CursorProvider.ProviderId, null), CancellationToken.None);
		Assert.That(missingKey.Failure, Is.EqualTo(FailureCategory.Configuration));
		Assert.That(handler.CallCount, Is.EqualTo(0));

		var unauthorized = await provider.FetchUsageAsync(Fixtures.Keyed(CursorProvider.ProviderId, "crsr_bad"), CancellationToken.None);
		Assert.That(unauthorized.Failure, Is.EqualTo(FailureCategory.Authentication));

		var forbiddenHandler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.Forbidden, "{}"));
		var forbidden = await new CursorProvider(new FixedHttpClientFactory(forbiddenHandler), new ManualTimeProvider(_now))
			.FetchUsageAsync(Fixtures.Keyed(CursorProvider.ProviderId, "crsr_bad"), CancellationToken.None);
		Assert.That(forbidden.Failure, Is.EqualTo(FailureCategory.Entitlement));

		var malformedHandler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, """{ "unexpected": true }"""));
		var malformed = await new CursorProvider(new FixedHttpClientFactory(malformedHandler), new ManualTimeProvider(_now))
			.FetchUsageAsync(Fixtures.Keyed(CursorProvider.ProviderId, "crsr_ok"), CancellationToken.None);
		Assert.That(malformed.Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	[Test]
	public async Task A_failing_later_page_fails_the_fetch_instead_of_returning_partial_data()
	{
		var handler = new StubHandler(async (request, cancellationToken) =>
		{
			var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
			return body.Contains("\"page\":2", StringComparison.Ordinal)
				? StubHandler.Json(HttpStatusCode.ServiceUnavailable, "{}")
				: StubHandler.Json(HttpStatusCode.OK, """{ "teamMemberSpend": [ { "userId": "user_a", "name": "Alex", "overallSpendCents": 100 } ], "totalMembers": 2, "totalPages": 2 }""");
		});
		var provider = new CursorProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(CursorProvider.ProviderId, "crsr_ok"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.False);
		Assert.That(result.Failure, Is.EqualTo(FailureCategory.ProviderError));
		Assert.That(result.Metrics, Is.Empty);
	}
}
