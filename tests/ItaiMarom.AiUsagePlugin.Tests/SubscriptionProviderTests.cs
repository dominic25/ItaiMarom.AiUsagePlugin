using System.Net;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Plugin.Testing;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

/// <summary>Subscription-plan providers that need no AI API key: GitHub Copilot (gh sign-in) and Cursor (web session).</summary>
[TestFixture]
public sealed class SubscriptionProviderTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

	private const string CopilotLiveShape = """
		{
		  "copilot_plan": "individual",
		  "quota_reset_date": "2027-01-01",
		  "quota_reset_date_utc": "2027-01-01T00:00:00.000Z",
		  "token_based_billing": true,
		  "quota_snapshots": {
		    "chat": { "overage_count": 0, "overage_permitted": false, "percent_remaining": 100.0, "quota_id": "chat", "quota_remaining": 200.0, "unlimited": false, "has_quota": true, "credits_used": 0, "remaining": 200, "entitlement": 200 },
		    "completions": { "overage_count": 0, "overage_permitted": false, "percent_remaining": 100.0, "quota_id": "completions", "quota_remaining": 2000.0, "unlimited": false, "has_quota": true, "credits_used": 0, "remaining": 2000, "entitlement": 2000 },
		    "premium_interactions": { "overage_count": 0, "overage_permitted": false, "percent_remaining": 0.0, "quota_id": "premium_interactions", "quota_remaining": 0.0, "unlimited": false, "has_quota": false, "credits_used": 0, "remaining": 0, "entitlement": 0 }
		  }
		}
		""";

	private static async Task WithEnvAsync(string name, string? value, Func<Task> body)
	{
		var previous = Environment.GetEnvironmentVariable(name);
		Environment.SetEnvironmentVariable(name, value);
		try
		{
			await body().ConfigureAwait(false);
		}
		finally
		{
			Environment.SetEnvironmentVariable(name, previous);
		}
	}

	// ----- GitHub Copilot -----

	[Test]
	public void Copilot_parses_the_live_shaped_quota_snapshots_and_skips_pools_without_quota()
	{
		using var document = JsonDocument.Parse(CopilotLiveShape);
		var result = GitHubCopilotProvider.ParseUsage(document.RootElement);

		Assert.That(result.Succeeded, Is.True);
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics.Keys, Is.EquivalentTo(new List<string> { "chat", "completions" }), "premium_interactions has_quota=false is not shown as a 0 quota");
			Assert.That(metrics["chat"].Value, Is.EqualTo(200m));
			Assert.That(metrics["chat"].Limit, Is.EqualTo(200m));
			Assert.That(metrics["chat"].Unit, Is.EqualTo("requests"));
			Assert.That(metrics["chat"].Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metrics["chat"].Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.GitHubCopilot.ChatRequestsRemaining())));
			Assert.That(metrics["chat"].ResetsAt, Is.EqualTo(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)));
			Assert.That(metrics["chat"].WindowLabel, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.GitHubCopilot.WindowMonthly())));
			Assert.That(metrics["chat"].LimitReached, Is.False);
			Assert.That(metrics["completions"].Value, Is.EqualTo(2000m));
			Assert.That(metrics["completions"].Limit, Is.EqualTo(2000m));
			Assert.That(result.Inventory.Single().Kind, Is.EqualTo(LocalizedTexts.Resolve(Strings.Inventory.Plan())));
			Assert.That(result.Inventory.Single().Label, Is.EqualTo("individual"));
		});
	}

	[Test]
	public void Copilot_handles_legacy_premium_requests_unlimited_and_percent_only_snapshots()
	{
		using var document = JsonDocument.Parse("""
			{
			  "copilot_plan": "pro",
			  "quota_reset_date": "2027-02-01",
			  "quota_snapshots": {
			    "premium_interactions": { "entitlement": 300, "remaining": 149, "percent_remaining": 49.67, "unlimited": false },
			    "chat": { "unlimited": true, "entitlement": 0, "remaining": 0 },
			    "completions": { "percent_remaining": 12.5, "has_quota": true }
			  }
			}
			""");
		var result = GitHubCopilotProvider.ParseUsage(document.RootElement);
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics.Keys, Is.EquivalentTo(new List<string> { "premium_interactions", "completions" }));
			Assert.That(metrics["premium_interactions"].Value, Is.EqualTo(149m));
			Assert.That(metrics["premium_interactions"].Limit, Is.EqualTo(300m));
			Assert.That(metrics["premium_interactions"].ResetsAt, Is.EqualTo(new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero)));
			Assert.That(metrics["completions"].Value, Is.EqualTo(12.5m));
			Assert.That(metrics["completions"].Unit, Is.EqualTo("%"));
			Assert.That(metrics["completions"].Limit, Is.Null);
		});

		using var zero = JsonDocument.Parse("""
			{ "copilot_plan": "pro", "quota_snapshots": { "premium_interactions": { "entitlement": 300, "remaining": 0, "has_quota": true } } }
			""");
		Assert.That(GitHubCopilotProvider.ParseUsage(zero.RootElement).Metrics.Single().LimitReached, Is.True);

		using var zeroWithoutEntitlement = JsonDocument.Parse("""
			{ "copilot_plan": "pro", "quota_snapshots": { "premium_interactions": { "remaining": 0, "has_quota": true } } }
			""");
		Assert.That(GitHubCopilotProvider.ParseUsage(zeroWithoutEntitlement.RootElement).Metrics.Single().LimitReached, Is.True, "a zero remaining count is exhausted even when no entitlement is supplied");

		using var empty = JsonDocument.Parse("{}");
		Assert.That(GitHubCopilotProvider.ParseUsage(empty.RootElement).Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	[Test]
	public async Task Copilot_reads_a_github_token_from_the_environment_or_gh_and_calls_the_user_endpoint()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, CopilotLiveShape));
		var provider = new GitHubCopilotProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Copilot", ProviderId = GitHubCopilotProvider.ProviderId };

		await WithEnvAsync("GH_TOKEN", "gh-test-token", async () =>
		{
			await WithEnvAsync("GH_BIN", Path.Combine(Path.GetTempPath(), "ai-usage-no-such-gh", "gh.exe"), async () =>
			{
				var result = await provider.FetchUsageAsync(connection, CancellationToken.None);
				Assert.That(result.Succeeded, Is.True, result.FailureDetail);
				Assert.That(result.Metrics, Has.Count.EqualTo(2));
			});
		});

		var request = handler.Requests.Single();
		Assert.That(request.RequestUri!.AbsoluteUri, Is.EqualTo("https://api.github.com/copilot_internal/user"));
		Assert.That(request.Headers.Authorization?.Scheme, Is.EqualTo("token"));
		Assert.That(request.Headers.Authorization?.Parameter, Is.EqualTo("gh-test-token"));
	}

	[Test]
	public async Task Copilot_reports_configuration_when_gh_is_missing_and_sign_in_required_when_rejected()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.Unauthorized, "{}"));
		var provider = new GitHubCopilotProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Copilot", ProviderId = GitHubCopilotProvider.ProviderId };

		await WithEnvAsync("GH_TOKEN", null, async () =>
		{
			await WithEnvAsync("GITHUB_TOKEN", null, async () =>
			{
				await WithEnvAsync("GH_BIN", Path.Combine(Path.GetTempPath(), "ai-usage-no-such-gh", "gh.exe"), async () =>
				{
					var missing = await provider.FetchUsageAsync(connection, CancellationToken.None);
					Assert.That(missing.Failure, Is.EqualTo(FailureCategory.Configuration));
					Assert.That(missing.FailureDetail, Is.EqualTo("copilot-gh-not-found"));
				});
			});
		});
		Assert.That(handler.CallCount, Is.EqualTo(0));

		await WithEnvAsync("GH_TOKEN", "rejected-token", async () =>
		{
			var rejected = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(rejected.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(rejected.FailureDetail, Is.EqualTo("copilot-sign-in-required"));
		});
	}

	// ----- Cursor -----

	[Test]
	public async Task Cursor_reads_the_usage_summary_with_the_session_cookie()
	{
		const string body = """
			{
			  "billingCycleStart": "2026-12-01T00:00:00.000Z",
			  "billingCycleEnd": "2027-01-01T00:00:00.000Z",
			  "membershipType": "pro",
			  "isUnlimited": false,
			  "individualUsage": {
			    "plan": { "used": 1234, "limit": 8000, "remaining": 6766, "autoPercentUsed": 0, "apiPercentUsed": 46.444, "totalPercentUsed": 15.48 }
			  }
			}
			""";
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, body));
		var provider = new CursorProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(CursorProvider.ProviderId, "user_abc%3A%3Ajwt-token"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True, result.FailureDetail);
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics.Keys, Is.EquivalentTo(new List<string> { "total", "auto", "api" }));
			Assert.That(metrics["total"].PercentUsed, Is.EqualTo(15.48m));
			Assert.That(metrics["total"].PercentIsSupplied, Is.True);
			Assert.That(metrics["total"].Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.Cursor.TotalUsage())));
			Assert.That(metrics["total"].WindowLabel, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.Common.WindowBillingPeriod())));
			Assert.That(metrics["total"].ResetsAt, Is.EqualTo(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)));
			Assert.That(metrics["total"].LimitReached, Is.False);
			Assert.That(metrics["auto"].PercentUsed, Is.EqualTo(0m), "a supplied zero is kept");
			Assert.That(metrics["api"].PercentUsed, Is.EqualTo(46.444m));
			Assert.That(result.Inventory.Single().Label, Is.EqualTo("pro"));
		});

		var request = handler.Requests.Single();
		Assert.That(request.RequestUri!.AbsoluteUri, Is.EqualTo("https://cursor.com/api/usage-summary"));
		Assert.That(request.Headers.GetValues("Cookie").Single(), Is.EqualTo("WorkosCursorSessionToken=user_abc%3A%3Ajwt-token"));
		Assert.That(request.Headers.GetValues("Origin").Single(), Is.EqualTo("https://cursor.com"));
	}

	[Test]
	public void Cursor_accepts_full_cookies_named_cookies_and_bare_tokens_and_parses_both_plan_shapes()
	{
		Assert.That(CursorProvider.NormalizeCookie("WorkosCursorSessionToken=abc; workos_id=1"), Is.EqualTo("WorkosCursorSessionToken=abc; workos_id=1"));
		Assert.That(CursorProvider.NormalizeCookie("user_abc%3A%3Ajwt"), Is.EqualTo("WorkosCursorSessionToken=user_abc%3A%3Ajwt"));
		Assert.That(CursorProvider.NormalizeCookie("user_abc::jwt"), Is.EqualTo("WorkosCursorSessionToken=user_abc::jwt"));
		Assert.That(CursorProvider.NormalizeCookie("workos_id=1; foo=a::b"), Is.EqualTo("workos_id=1; foo=a::b"), "a full cookie header is never prefixed");

		using var perPoolLimit = JsonDocument.Parse("""
			{ "membershipType": "pro", "individualUsage": { "plan": { "autoPercentUsed": 100, "apiPercentUsed": 50, "totalPercentUsed": 60 } } }
			""");
		var perPool = CursorProvider.ParseUsage(perPoolLimit.RootElement).Metrics.ToDictionary(metric => metric.Id);
		Assert.That(perPool["auto"].LimitReached, Is.True, "any supplied per-pool 100% marks that pool reached");
		Assert.That(perPool["api"].LimitReached, Is.False);
		Assert.That(perPool["total"].LimitReached, Is.False);

		using var currentShape = JsonDocument.Parse("""
			{ "membershipType": "pro", "billingCycleEnd": "2027-01-01T00:00:00Z", "planUsage": { "totalPercentUsed": 100, "apiPercentUsed": 72.5 } }
			""");
		var current = CursorProvider.ParseUsage(currentShape.RootElement);
		var currentMetrics = current.Metrics.ToDictionary(metric => metric.Id);
		Assert.That(currentMetrics.Keys, Is.EquivalentTo(new List<string> { "total", "api" }));
		Assert.That(currentMetrics["total"].LimitReached, Is.True);
		Assert.That(currentMetrics["api"].PercentUsed, Is.EqualTo(72.5m));

		using var unlimited = JsonDocument.Parse("""{ "membershipType": "business", "isUnlimited": true }""");
		Assert.That(CursorProvider.ParseUsage(unlimited.RootElement).Succeeded, Is.True);

		using var bad = JsonDocument.Parse("""{ "foo": 1 }""");
		var failure = CursorProvider.ParseUsage(bad.RootElement);
		Assert.That(failure.Failure, Is.EqualTo(FailureCategory.InvalidResponse));
		Assert.That(failure.FailureDetail, Is.EqualTo("missing-usage"));
	}

	[Test]
	public async Task Cursor_reports_missing_sessions_and_rejected_sessions()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.Unauthorized, "{}"));
		var provider = new CursorProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var missing = await provider.FetchUsageAsync(Fixtures.Keyed(CursorProvider.ProviderId, null), CancellationToken.None);
		Assert.That(missing.Failure, Is.EqualTo(FailureCategory.Configuration));
		Assert.That(missing.FailureDetail, Is.EqualTo("missing-session-cookie"));

		var rejected = await provider.FetchUsageAsync(Fixtures.Keyed(CursorProvider.ProviderId, "WorkosCursorSessionToken=expired"), CancellationToken.None);
		Assert.That(rejected.Failure, Is.EqualTo(FailureCategory.Authentication));
		Assert.That(rejected.FailureDetail, Is.EqualTo("cursor-session-required"));
	}

	[Test]
	public void New_subscription_providers_declare_static_metrics()
	{
		Assert.Multiple(() =>
		{
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(GitHubCopilotProvider.ProviderId, null)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "premium_interactions", "chat", "completions" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(CursorProvider.ProviderId, "WorkosCursorSessionToken=x")).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "total", "auto", "api" }));
		});
	}
}
