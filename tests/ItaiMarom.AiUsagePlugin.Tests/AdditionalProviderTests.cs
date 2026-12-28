using System.Net;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Plugin.Testing;
using MacroDeck.Plugin.Testing.Fakes;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class AdditionalProviderTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

	private static (T Provider, StubHandler Handler) Create<T>(
		Func<IHttpClientFactory, TimeProvider, T> factory,
		Func<HttpRequestMessage, HttpResponseMessage> responder)
	{
		var handler = new StubHandler(responder);
		return (factory(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now)), handler);
	}

	[Test]
	public async Task Kimi_reads_the_documented_balance_fields_in_usd()
	{
		var (provider, handler) = Create(
			(factory, time) => new KimiProvider(factory, time),
			_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.KimiBalanceBody));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(KimiProvider.ProviderId), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://api.moonshot.ai/v1/users/me/balance"));
		Assert.That(handler.Requests.Single().Headers.Authorization?.ToString(), Is.EqualTo("Bearer test-key"));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["balance.available"].Value, Is.EqualTo(49.58894m));
			Assert.That(metrics["balance.available"].Unit, Is.EqualTo("USD"));
			Assert.That(metrics["balance.available"].Currency, Is.EqualTo("USD"));
			Assert.That(metrics["balance.available"].Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metrics["balance.voucher"].Value, Is.EqualTo(46.58893m));
			Assert.That(metrics["balance.cash"].Value, Is.EqualTo(3.00001m));
			Assert.That(result.Metrics.All(metric => metric.PercentUsed is null), Is.True, "a balance never gets a derived percentage");
		});
	}

	[Test]
	public void Kimi_omits_missing_fields_marks_empty_balance_and_maps_an_error_code()
	{
		using var partial = System.Text.Json.JsonDocument.Parse("""{ "code": 0, "data": { "available_balance": 0 } }""");
		var partialResult = KimiProvider.ParseBalance(partial.RootElement);
		Assert.That(partialResult.Succeeded, Is.True);
		Assert.That(partialResult.Metrics.Select(metric => metric.Id), Is.EqualTo(new List<string> { "balance.available" }));
		Assert.That(partialResult.Metrics.Single().LimitReached, Is.True);
		Assert.That(partialResult.Metrics.Single().Value, Is.EqualTo(0m));

		using var failed = System.Text.Json.JsonDocument.Parse("""{ "code": 4001, "data": null }""");
		var failedResult = KimiProvider.ParseBalance(failed.RootElement);
		Assert.That(failedResult.Succeeded, Is.False);
		Assert.That(failedResult.Failure, Is.EqualTo(FailureCategory.Rejected));
	}

	[Test]
	public async Task Vercel_ai_gateway_maps_credits_token_pass_and_models()
	{
		var (provider, handler) = Create(
			(factory, time) => new VercelAiGatewayProvider(factory, time),
			request => request.RequestUri!.AbsolutePath switch
			{
				"/v1/credits" => StubHandler.Json(HttpStatusCode.OK, Fixtures.VercelCreditsBody),
				_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.VercelModelsBody)
			});

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(VercelAiGatewayProvider.ProviderId), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests[0].RequestUri!.ToString(), Is.EqualTo("https://ai-gateway.vercel.sh/v1/credits"));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["credits.balance"].Value, Is.EqualTo(95.50m));
			Assert.That(metrics["credits.balance"].Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metrics["credits.used"].Value, Is.EqualTo(4.50m));
			Assert.That(metrics["credits.used"].Currency, Is.EqualTo("USD"));
			Assert.That(metrics["tokenpass.remaining"].Value, Is.EqualTo(12.34m));
			Assert.That(metrics["tokenpass.remaining"].ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)));
			Assert.That(metrics["tokenpass.window"].Value, Is.EqualTo(1.25m));
			Assert.That(metrics["tokenpass.window"].Limit, Is.EqualTo(4.00m));
			Assert.That(metrics["tokenpass.window"].PercentUsed, Is.EqualTo(31.25m));
			Assert.That(metrics["tokenpass.window"].ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 11, 15, 17, 0, 0, TimeSpan.Zero)));
		});

		var models = await provider.FetchModelsAsync(Fixtures.Keyed(VercelAiGatewayProvider.ProviderId), CancellationToken.None);
		var model = models.Models.Single();
		Assert.That(model.Id, Is.EqualTo("openai/gpt-x"));
		Assert.That(model.Name, Is.EqualTo("GPT X"));
		Assert.That(model.ContextLimit, Is.EqualTo(128000));
		Assert.That(model.OutputLimit, Is.EqualTo(64000));
		Assert.That(model.InputPricePerMillion, Is.Null);
		Assert.That(model.Notes.Any(note => note.Contains("Input price") && note.Contains("0.000002")), Is.True);
		Assert.That(model.Notes.Any(note => note.Contains("Output price") && note.Contains("0.000012")), Is.True);
	}

	[Test]
	public void Vercel_ai_gateway_tolerates_a_missing_token_pass_and_rejects_an_empty_payload()
	{
		using var noPass = System.Text.Json.JsonDocument.Parse("""{ "balance": "10.00", "token_pass": null, "total_used": "2.00" }""");
		var result = VercelAiGatewayProvider.ParseCredits(noPass.RootElement);
		Assert.That(result.Succeeded, Is.True);
		Assert.That(result.Metrics.Select(metric => metric.Id), Is.EqualTo(new List<string> { "credits.balance", "credits.used" }));

		using var empty = System.Text.Json.JsonDocument.Parse("""{ "unexpected": true }""");
		var failed = VercelAiGatewayProvider.ParseCredits(empty.RootElement);
		Assert.That(failed.Succeeded, Is.False);
		Assert.That(failed.Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	[Test]
	public async Task Synthetic_reads_the_documented_and_newer_quota_fields_without_inventing_percentages()
	{
		var (provider, handler) = Create(
			(factory, time) => new SyntheticProvider(factory, time),
			_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.SyntheticQuotasBody));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(SyntheticProvider.ProviderId), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://api.synthetic.new/v2/quotas"));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["subscription.requests"].Value, Is.EqualTo(33m));
			Assert.That(metrics["subscription.requests"].Limit, Is.EqualTo(500m));
			Assert.That(metrics["subscription.requests"].PercentUsed, Is.EqualTo(6.6m));
			Assert.That(metrics["subscription.requests"].ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 12, 23, 0, 39, 26, TimeSpan.Zero)));
			Assert.That(metrics["search.hourly"].Value, Is.EqualTo(5m));
			Assert.That(metrics["search.hourly"].Limit, Is.EqualTo(250m));
			Assert.That(metrics["tool_calls.daily"].Value, Is.EqualTo(271m));
			Assert.That(metrics["rolling.requests"].Value, Is.EqualTo(540m));
			Assert.That(metrics["rolling.requests"].Limit, Is.EqualTo(600m));
			Assert.That(metrics["rolling.requests"].Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metrics["rolling.requests"].PercentUsed, Is.Null, "a remaining value never gets a derived percentage");
			Assert.That(metrics["rolling.requests"].WindowLabel, Is.EqualTo("Rolling 5 hours"));
			Assert.That(metrics.ContainsKey("weekly.credits"), Is.True);
			Assert.That(metrics["weekly.credits"].Value, Is.EqualTo(7.71m));
			Assert.That(metrics["weekly.credits"].Limit, Is.EqualTo(24.72m));
			Assert.That(metrics["weekly.credits"].Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metrics["weekly.credits"].PercentUsed, Is.Null);
		});

		using var legacy = System.Text.Json.JsonDocument.Parse(Fixtures.SyntheticLegacyQuotasBody);
		var legacyResult = SyntheticProvider.ParseQuotas(legacy.RootElement);
		Assert.That(legacyResult.Succeeded, Is.True);
		Assert.That(legacyResult.Metrics.Select(metric => metric.Id), Is.EqualTo(new List<string> { "subscription.requests" }));
		Assert.That(legacyResult.Metrics.Single().PercentUsed, Is.EqualTo(0m));

		using var planWeekly = System.Text.Json.JsonDocument.Parse("""
			{ "planWeeklyLimit": { "nextRegenAt": "2026-12-22T20:40:06Z", "percentRemaining": 31.18, "nextRegenPercent": 2 } }
			""");
		var planResult = SyntheticProvider.ParseQuotas(planWeekly.RootElement);
		var percent = planResult.Metrics.Single();
		Assert.Multiple(() =>
		{
			Assert.That(percent.Id, Is.EqualTo("weekly.percent"));
			Assert.That(percent.Value, Is.EqualTo(31.18m));
			Assert.That(percent.Unit, Is.EqualTo("%"));
			Assert.That(percent.Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(percent.PercentUsed, Is.Null, "remaining percentage is not turned into a used percentage");
		});

		using var empty = System.Text.Json.JsonDocument.Parse("{}");
		Assert.That(SyntheticProvider.ParseQuotas(empty.RootElement).Succeeded, Is.False);
	}

	[Test]
	public async Task Zai_and_bigmodel_read_the_quota_monitor_with_the_raw_api_key()
	{
		var (global, globalHandler) = Create(
			(factory, time) => new ZaiProvider(factory, time, ZaiProvider.GlobalProviderId, ZaiProvider.GlobalBaseUrl),
			_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.ZaiQuotaBody));

		var result = await global.FetchUsageAsync(Fixtures.Keyed(ZaiProvider.GlobalProviderId, "zai-secret"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(globalHandler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://api.z.ai/api/monitor/usage/quota/limit"));
		Assert.That(globalHandler.Requests.Single().Headers.Authorization?.ToString(), Is.EqualTo("zai-secret"), "the monitor endpoint takes the raw key, not a bearer token");
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["five_hour"].PercentUsed, Is.EqualTo(1m));
			Assert.That(metrics["five_hour"].PercentIsSupplied, Is.True);
			Assert.That(metrics["five_hour"].Unit, Is.EqualTo("%"));
			Assert.That(metrics["five_hour"].ResetsAt, Is.EqualTo(DateTimeOffset.FromUnixTimeMilliseconds(1778753640304)));
			Assert.That(metrics["weekly"].PercentUsed, Is.EqualTo(12m));
			Assert.That(metrics["tools"].Value, Is.EqualTo(50m));
			Assert.That(metrics["tools"].Limit, Is.EqualTo(1000m));
			Assert.That(metrics["tools"].PercentUsed, Is.EqualTo(5m));
			Assert.That(metrics["tools"].PercentIsSupplied, Is.True);
			Assert.That(result.Inventory.Single().Kind, Is.EqualTo("Plan"));
			Assert.That(result.Inventory.Single().Label, Is.EqualTo("pro"));
		});

		var (china, chinaHandler) = Create(
			(factory, time) => new ZaiProvider(factory, time, ZaiProvider.ChinaProviderId, ZaiProvider.ChinaBaseUrl),
			_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.ZaiQuotaBody));

		var chinaResult = await china.FetchUsageAsync(Fixtures.Keyed(ZaiProvider.ChinaProviderId), CancellationToken.None);
		Assert.That(chinaResult.Succeeded, Is.True);
		Assert.That(chinaHandler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://open.bigmodel.cn/api/monitor/usage/quota/limit"));
	}

	[Test]
	public void Zai_derives_tool_percentage_when_absent_and_ignores_unknown_windows()
	{
		using var document = System.Text.Json.JsonDocument.Parse("""
			{
			  "success": true,
			  "data": {
			    "limits": [
			      { "type": "TOKENS_LIMIT", "unit": 4, "number": 1, "percentage": 50 },
			      { "type": "TIME_LIMIT", "unit": 5, "number": 1, "usage": 1000, "currentValue": 250, "remaining": 750 }
			    ]
			  }
			}
			""");
		var result = ZaiProvider.ParseQuota(document.RootElement);

		Assert.That(result.Succeeded, Is.True);
		var tool = result.Metrics.Single();
		Assert.Multiple(() =>
		{
			Assert.That(tool.Id, Is.EqualTo("tools"));
			Assert.That(tool.PercentUsed, Is.EqualTo(25m));
			Assert.That(tool.PercentIsSupplied, Is.False);
		});

		using var inactive = System.Text.Json.JsonDocument.Parse("""{ "success": false, "data": {} }""");
		var inactiveResult = ZaiProvider.ParseQuota(inactive.RootElement);
		Assert.That(inactiveResult.Succeeded, Is.True);
		Assert.That(inactiveResult.Metrics, Is.Empty);
	}

	[Test]
	public async Task Groq_maps_rate_limit_headers_as_remaining_without_inventing_percentages()
	{
		var (provider, handler) = Create(
			(factory, time) => new GroqProvider(factory, time),
			_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GroqModelsBody, response =>
			{
				response.Headers.TryAddWithoutValidation("x-ratelimit-limit-requests", "14400");
				response.Headers.TryAddWithoutValidation("x-ratelimit-remaining-requests", "14370");
				response.Headers.TryAddWithoutValidation("x-ratelimit-reset-requests", "2m59.56s");
				response.Headers.TryAddWithoutValidation("x-ratelimit-limit-tokens", "18000");
				response.Headers.TryAddWithoutValidation("x-ratelimit-remaining-tokens", "17997");
				response.Headers.TryAddWithoutValidation("x-ratelimit-reset-tokens", "7.66s");
			}));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(GroqProvider.ProviderId), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://api.groq.com/openai/v1/models"));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["requests.daily"].Value, Is.EqualTo(14370m));
			Assert.That(metrics["requests.daily"].Limit, Is.EqualTo(14400m));
			Assert.That(metrics["requests.daily"].Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metrics["requests.daily"].PercentUsed, Is.Null);
			Assert.That(metrics["requests.daily"].ResetsAt, Is.EqualTo(_now + TimeSpan.FromSeconds(179.56)));
			Assert.That(metrics["tokens.minute"].Value, Is.EqualTo(17997m));
			Assert.That(metrics["tokens.minute"].Limit, Is.EqualTo(18000m));
			Assert.That(metrics["tokens.minute"].ResetsAt, Is.EqualTo(_now + TimeSpan.FromSeconds(7.66)));
		});

		var models = await provider.FetchModelsAsync(Fixtures.Keyed(GroqProvider.ProviderId), CancellationToken.None);
		var model = models.Models.Single();
		Assert.That(model.Id, Is.EqualTo("llama-3.3-70b-versatile"));
		Assert.That(model.ContextLimit, Is.EqualTo(131072));
		Assert.That(model.OutputLimit, Is.EqualTo(32768));
	}

	[Test]
	public void Groq_headers_without_rate_limits_yield_no_metrics_and_durations_parse()
	{
		var empty = GroqProvider.ParseRateLimits(new Dictionary<string, string>(), _now);
		Assert.That(empty.Succeeded, Is.True);
		Assert.That(empty.Metrics, Is.Empty);

		var limited = GroqProvider.ParseRateLimits(
			new Dictionary<string, string>
			{
				["x-ratelimit-limit-tokens"] = "1000",
				["x-ratelimit-remaining-tokens"] = "0"
			},
			_now);
		Assert.That(limited.Metrics.Single().LimitReached, Is.True);
		Assert.That(limited.Metrics.Single().ResetsAt, Is.Null);

		Assert.Multiple(() =>
		{
			Assert.That(GroqProvider.ParseDuration("1h2m3s"), Is.EqualTo(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(3)));
			Assert.That(GroqProvider.ParseDuration("500ms"), Is.EqualTo(TimeSpan.FromMilliseconds(500)));
			Assert.That(GroqProvider.ParseDuration("soon"), Is.Null);
			Assert.That(GroqProvider.ParseDuration(null), Is.Null);
		});
	}

	[Test]
	public async Task MiniMax_m_plan_reads_the_window_percentages_and_reset_times()
	{
		var (provider, handler) = Create(
			(factory, time) => new MiniMaxProvider(factory, time),
			_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.MiniMaxUsageBody));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(MiniMaxProvider.ProviderId), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://api.minimax.io/backend/account/token_plan/remains_percent"));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["five_hour"].PercentUsed, Is.EqualTo(8m));
			Assert.That(metrics["five_hour"].PercentIsSupplied, Is.True);
			Assert.That(metrics["five_hour"].LimitReached, Is.False);
			Assert.That(metrics["five_hour"].ResetsAt, Is.EqualTo(DateTimeOffset.FromUnixTimeMilliseconds(1796731215319)));
			Assert.That(metrics["weekly"].PercentUsed, Is.EqualTo(19m));
			Assert.That(metrics["weekly"].LimitReached, Is.True, "status 2 means the window is exhausted");
			Assert.That(metrics["weekly"].ResetsAt, Is.EqualTo(DateTimeOffset.FromUnixTimeMilliseconds(1797274352477)));
		});
	}

	[Test]
	public void MiniMax_m_plan_maps_key_error_codes_and_skips_unlimited_windows()
	{
		using var invalidKey = System.Text.Json.JsonDocument.Parse("""{ "base_resp": { "status_code": 1016, "status_msg": "invalid api key" } }""");
		Assert.That(MiniMaxProvider.ParseUsage(invalidKey.RootElement).Failure, Is.EqualTo(FailureCategory.Authentication));

		using var mismatch = System.Text.Json.JsonDocument.Parse("""{ "base_resp": { "status_code": 1003, "status_msg": "GroupId mismatch" } }""");
		Assert.That(MiniMaxProvider.ParseUsage(mismatch.RootElement).Failure, Is.EqualTo(FailureCategory.Entitlement));

		using var noLimit = System.Text.Json.JsonDocument.Parse("""
			{ "model_remains": [ { "model_name": "general", "current_interval_used_percent": "0%", "current_interval_status": 3, "current_weekly_used_percent": "0%", "current_weekly_status": 3 } ], "base_resp": { "status_code": 0 } }
			""");
		var result = MiniMaxProvider.ParseUsage(noLimit.RootElement);
		Assert.That(result.Succeeded, Is.True);
		Assert.That(result.Metrics, Is.Empty);
	}

	[Test]
	public async Task MiniMax_pay_as_you_go_reads_the_admin_balance()
	{
		var (provider, handler) = Create(
			(factory, time) => new MiniMaxAdminProvider(factory, time),
			_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.MiniMaxAdminBalanceBody));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(MiniMaxAdminProvider.ProviderId, "admin-key"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://api.minimax.io/v1/admin/balance"));
		Assert.That(handler.Requests.Single().Headers.Authorization?.ToString(), Is.EqualTo("Bearer admin-key"));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["balance.available"].Value, Is.EqualTo(152.35m));
			Assert.That(metrics["balance.available"].Currency, Is.EqualTo("USD"));
			Assert.That(metrics["balance.available"].Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metrics["balance.cash"].Value, Is.EqualTo(102.35m));
			Assert.That(metrics["balance.voucher"].Value, Is.EqualTo(20.00m));
			Assert.That(result.Inventory.Single().Label, Is.EqualTo("1900000000000000001"));
		});

		using var overdue = System.Text.Json.JsonDocument.Parse("""
			{ "group_id": "g", "available_amount": "-7.30", "cash_balance": "0.00", "voucher_balance": "2.00", "currency": "USD" }
			""");
		var overdueResult = MiniMaxAdminProvider.ParseBalance(overdue.RootElement);
		Assert.That(overdueResult.Metrics.Single(metric => metric.Id == "balance.available").LimitReached, Is.True);
	}

	[Test]
	public async Task MartLlm_reads_the_balance_endpoint()
	{
		var (provider, handler) = Create(
			(factory, time) => new MartLlmProvider(factory, time),
			_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.MartLlmBalanceBody));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(MartLlmProvider.ProviderId), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://api.martllm.com/v1/balance"));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["balance.available"].Value, Is.EqualTo(12.05m));
			Assert.That(metrics["balance.available"].Currency, Is.EqualTo("USD"));
			Assert.That(metrics["balance.total"].Value, Is.EqualTo(12.4m));
			Assert.That(metrics["balance.available"].PercentUsed, Is.Null);
		});
	}

	[Test]
	public async Task OpenAi_reads_todays_and_yesterdays_cost_buckets_and_todays_usage_without_summing()
	{
		var todayStart = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
		var todayUnix = todayStart.ToUnixTimeSeconds();
		var yesterdayUnix = todayStart.AddDays(-1).ToUnixTimeSeconds();
		var nowUnix = _now.ToUnixTimeSeconds();
		var (provider, handler) = Create(
			(factory, time) => new OpenAiProvider(factory, time),
			request => request.RequestUri!.AbsolutePath switch
			{
				"/v1/organization/costs" when request.RequestUri!.Query.Contains("start_time=" + yesterdayUnix, StringComparison.Ordinal)
					=> StubHandler.Json(HttpStatusCode.OK, Fixtures.OpenAiCostsYesterdayBody),
				"/v1/organization/costs" => StubHandler.Json(HttpStatusCode.OK, Fixtures.OpenAiCostsTodayBody),
				_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.OpenAiUsageTodayBody)
			});

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(OpenAiProvider.ProviderId, "sk-admin"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests, Has.Count.EqualTo(3));
		Assert.Multiple(() =>
		{
			Assert.That(handler.Requests[0].RequestUri!.AbsolutePath, Is.EqualTo("/v1/organization/costs"));
			Assert.That(handler.Requests[0].RequestUri!.Query, Does.Contain($"start_time={todayUnix}"));
			Assert.That(handler.Requests[0].RequestUri!.Query, Does.Contain($"end_time={nowUnix}"));
			Assert.That(handler.Requests[0].RequestUri!.Query, Does.Contain("bucket_width=1d"));
			Assert.That(handler.Requests[0].Headers.Authorization?.ToString(), Is.EqualTo("Bearer sk-admin"));
			Assert.That(handler.Requests[1].RequestUri!.AbsolutePath, Is.EqualTo("/v1/organization/usage/completions"));
			Assert.That(handler.Requests[2].RequestUri!.Query, Does.Contain($"start_time={yesterdayUnix}"));
			Assert.That(handler.Requests[2].RequestUri!.Query, Does.Contain($"end_time={todayUnix}"));
		});

		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["cost.today"].Value, Is.EqualTo(1.25m));
			Assert.That(metrics["cost.today"].Currency, Is.EqualTo("USD"));
			Assert.That(metrics["cost.today"].Direction, Is.EqualTo(MetricDirection.Used));
			Assert.That(metrics["cost.today"].Label, Is.EqualTo("Spend today (UTC)"));
			Assert.That(metrics["cost.yesterday"].Value, Is.EqualTo(0.75m));
			Assert.That(metrics["cost.yesterday"].Label, Is.EqualTo("Spend yesterday (UTC)"));
			Assert.That(metrics["tokens.input.today"].Value, Is.EqualTo(1200m));
			Assert.That(metrics["tokens.input.today"].Unit, Is.EqualTo("tokens"));
			Assert.That(metrics["tokens.output.today"].Value, Is.EqualTo(340m));
			Assert.That(metrics["requests.today"].Value, Is.EqualTo(18m));
			Assert.That(metrics["requests.today"].Unit, Is.EqualTo("requests"));
		});
	}

	[Test]
	public void OpenAi_omits_a_bucket_carrying_more_than_one_result_and_handles_empty_data()
	{
		using var grouped = System.Text.Json.JsonDocument.Parse("""
			{
			  "data": [ { "start_time": 1, "end_time": 2, "results": [
			    { "amount": { "value": 1, "currency": "usd" } },
			    { "amount": { "value": 2, "currency": "usd" } }
			  ] } ]
			}
			""");
		var multi = OpenAiProvider.ParseCosts(grouped.RootElement);
		Assert.That(multi.Succeeded, Is.True);
		Assert.That(multi.Metrics, Is.Empty, "two result rows are never added up");

		using var empty = System.Text.Json.JsonDocument.Parse("""{ "data": [] }""");
		Assert.That(OpenAiProvider.ParseCosts(empty.RootElement).Metrics, Is.Empty);
		Assert.That(OpenAiProvider.ParseCounts(empty.RootElement).Metrics, Is.Empty);

		using var bad = System.Text.Json.JsonDocument.Parse("{}");
		Assert.That(OpenAiProvider.ParseCosts(bad.RootElement).Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	[Test]
	public async Task Anthropic_reads_the_month_aggregate_cost_and_usage_rows()
	{
		var (provider, handler) = Create(
			(factory, time) => new AnthropicProvider(factory, time),
			request => request.RequestUri!.AbsolutePath switch
			{
				"/v1/organizations/analytics/cost" => StubHandler.Json(HttpStatusCode.OK, Fixtures.AnthropicCostMonthBody),
				_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.AnthropicUsageMonthBody)
			});

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(AnthropicProvider.ProviderId, "sk-ant-admin"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests, Has.Count.EqualTo(2));
		Assert.Multiple(() =>
		{
			Assert.That(handler.Requests[0].RequestUri!.AbsolutePath, Is.EqualTo("/v1/organizations/analytics/cost"));
			Assert.That(handler.Requests[0].RequestUri!.Query, Does.Contain("starting_at=2026-12-01T00%3A00%3A00Z"));
			Assert.That(handler.Requests[0].RequestUri!.Query, Does.Contain("ending_at=2026-12-28T12%3A00%3A00Z"));
			Assert.That(handler.Requests[1].RequestUri!.AbsolutePath, Is.EqualTo("/v1/organizations/analytics/usage"));
			Assert.That(handler.Requests[0].Headers.GetValues("x-api-key").Single(), Is.EqualTo("sk-ant-admin"));
			Assert.That(handler.Requests[0].Headers.GetValues("anthropic-version").Single(), Is.EqualTo("2026-10-21"));
			Assert.That(handler.Requests[0].Headers.GetValues("anthropic-beta").Single(), Is.EqualTo("analytics-usage-cost-2026-08-24"));
			Assert.That(handler.Requests[0].RequestUri!.Query, Does.Not.Contain("group_by"));
			Assert.That(handler.Requests[0].RequestUri!.Query, Does.Not.Contain("time_bucket_width"));
		});

		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["cost.month"].Value, Is.EqualTo(412.805m), "cents are normalized exactly to USD");
			Assert.That(metrics["cost.month"].Currency, Is.EqualTo("USD"));
			Assert.That(metrics["cost.month"].Unit, Is.EqualTo("USD"));
			Assert.That(metrics["cost.month"].Direction, Is.EqualTo(MetricDirection.Used));
			Assert.That(metrics["cost.month"].WindowLabel, Is.EqualTo("This month (UTC)"));
			Assert.That(metrics["tokens.month"].Value, Is.EqualTo(5590800m));
			Assert.That(metrics["tokens.month"].Unit, Is.EqualTo("tokens"));
			Assert.That(metrics["requests.month"].Value, Is.EqualTo(4210m));
		});
	}

	[Test]
	public void Anthropic_refuses_multiple_aggregate_rows_and_tolerates_an_empty_range()
	{
		using var multiple = System.Text.Json.JsonDocument.Parse("""
			{ "data": [ { "cost": { "amount": "100", "currency": "USD" } }, { "cost": { "amount": "200", "currency": "USD" } } ] }
			""");
		var failed = AnthropicProvider.ParseCostRows(multiple.RootElement);
		Assert.That(failed.Succeeded, Is.False);
		Assert.That(failed.Failure, Is.EqualTo(FailureCategory.InvalidResponse));

		using var empty = System.Text.Json.JsonDocument.Parse("""{ "data": [] }""");
		Assert.That(AnthropicProvider.ParseCostRows(empty.RootElement).Succeeded, Is.True);
		Assert.That(AnthropicProvider.ParseCostRows(empty.RootElement).Metrics, Is.Empty);
		Assert.That(AnthropicProvider.ParseUsageRows(empty.RootElement).Metrics, Is.Empty);
	}

	[Test]
	public async Task Mistral_reads_the_provider_budget_percentages()
	{
		var (provider, handler) = Create(
			(factory, time) => new MistralProvider(factory, time),
			_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.MistralBudgetBody));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(MistralProvider.ProviderId, "mistral-key"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://api.mistral.ai/v1/billing/budget"));
		Assert.That(handler.Requests.Single().Headers.GetValues("x-api-key").Single(), Is.EqualTo("mistral-key"));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["api.budget"].PercentUsed, Is.EqualTo(42.5m));
			Assert.That(metrics["api.budget"].PercentIsSupplied, Is.True);
			Assert.That(metrics["api.budget"].Unit, Is.EqualTo("%"));
			Assert.That(metrics["api.budget"].Direction, Is.EqualTo(MetricDirection.Used));
			Assert.That(metrics["api.budget"].ResetsAt, Is.EqualTo(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)));
			Assert.That(metrics["vibe.budget"].PercentUsed, Is.EqualTo(12m));
			Assert.That(metrics["vibe.budget"].LimitReached, Is.False);
		});

		using var unconfigured = System.Text.Json.JsonDocument.Parse("""
			{ "api_budget": { "usage_percentage": 0, "initial_budget": 0, "currency": null, "reset_at": "2027-01-01T00:00:00Z" }, "vibe_budget": null }
			""");
		var none = MistralProvider.ParseBudget(unconfigured.RootElement);
		Assert.That(none.Succeeded, Is.True);
		Assert.That(none.Metrics, Is.Empty);

		using var empty = System.Text.Json.JsonDocument.Parse("{}");
		Assert.That(MistralProvider.ParseBudget(empty.RootElement).Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	[Test]
	public async Task Xai_resolves_the_team_from_a_team_scoped_management_key_and_reads_the_prepaid_balance()
	{
		var (provider, handler) = Create(
			(factory, time) => new XaiProvider(factory, time),
			request => request.RequestUri!.AbsolutePath switch
			{
				"/auth/management-keys/validation" => StubHandler.Json(HttpStatusCode.OK, Fixtures.XaiValidationBody),
				_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.XaiBalanceBody)
			});

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(XaiProvider.ProviderId, "xai-mgmt"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests, Has.Count.EqualTo(2));
		Assert.Multiple(() =>
		{
			Assert.That(handler.Requests[0].RequestUri!.ToString(), Is.EqualTo("https://management-api.x.ai/auth/management-keys/validation"));
			Assert.That(handler.Requests[1].RequestUri!.AbsolutePath, Is.EqualTo("/v1/billing/teams/65c1e471-205f-4566-9c5a-07198badf4ce/prepaid/balance"));
			Assert.That(handler.Requests.All(request => request.Headers.Authorization?.ToString() == "Bearer xai-mgmt"), Is.True);
		});

		var metric = result.Metrics.Single();
		Assert.Multiple(() =>
		{
			Assert.That(metric.Id, Is.EqualTo("prepaid.balance"));
			Assert.That(metric.Value, Is.EqualTo(24.33m), "the inverted ledger balance is negated and normalized from cents");
			Assert.That(metric.Unit, Is.EqualTo("USD"));
			Assert.That(metric.Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metric.LimitReached, Is.False);
			Assert.That(result.Inventory.Select(item => $"{item.Kind}:{item.Label}"), Does.Contain("API key:Billing reader"));
			Assert.That(result.Inventory.Select(item => $"{item.Kind}:{item.Label}"), Does.Contain("Team:65c1e471-205f-4566-9c5a-07198badf4ce"));
		});
	}

	[Test]
	public void Xai_refuses_an_organization_key_without_a_team_and_handles_zero_and_positive_ledgers()
	{
		using var organization = System.Text.Json.JsonDocument.Parse("""{ "scope": "SCOPE_ORGANIZATION", "scopeId": "org-123", "name": "Org key" }""");
		var refused = XaiProvider.ParseValidation(organization.RootElement);
		Assert.That(refused.Error, Is.Not.Null);
		Assert.That(refused.Error!.Failure, Is.EqualTo(FailureCategory.Configuration));

		using var legacy = System.Text.Json.JsonDocument.Parse("""{ "teamId": "legacy-team", "name": "Old key" }""");
		Assert.That(XaiProvider.ParseValidation(legacy.RootElement).TeamId, Is.EqualTo("legacy-team"));

		using var zero = System.Text.Json.JsonDocument.Parse("""{ "total": { "val": "0" } }""");
		Assert.That(XaiProvider.ParseBalance(zero.RootElement).Metrics.Single().Value, Is.EqualTo(0m));

		using var owed = System.Text.Json.JsonDocument.Parse("""{ "total": { "val": "500" } }""");
		var owedMetric = XaiProvider.ParseBalance(owed.RootElement).Metrics.Single();
		Assert.That(owedMetric.Value, Is.EqualTo(-5m));
		Assert.That(owedMetric.LimitReached, Is.True);

		using var malformed = System.Text.Json.JsonDocument.Parse("""{ "changes": [] }""");
		Assert.That(XaiProvider.ParseBalance(malformed.RootElement).Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	[Test]
	public void Every_provider_declares_static_metrics_matching_its_parser()
	{
		Assert.Multiple(() =>
		{
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(OpenAiProvider.ProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "cost.today", "cost.yesterday", "tokens.input.today", "tokens.output.today", "requests.today" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(AnthropicProvider.ProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "cost.month", "tokens.month", "requests.month" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(MistralProvider.ProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "api.budget", "vibe.budget" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(XaiProvider.ProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "prepaid.balance" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(OpenRouterProvider.ProviderId)).Select(metric => metric.Id),
				Is.EquivalentTo(new List<string> { "usage.daily", "usage.weekly", "usage.monthly", "usage.all_time", "key.limit", "free.daily", "budget.remaining" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(KimiProvider.ProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "balance.available", "balance.voucher", "balance.cash" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(VercelAiGatewayProvider.ProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "credits.balance", "credits.used", "tokenpass.remaining", "tokenpass.window" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(SyntheticProvider.ProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "subscription.requests", "search.hourly", "tool_calls.daily", "rolling.requests", "weekly.credits", "weekly.percent" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(ZaiProvider.GlobalProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "five_hour", "weekly", "tools" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(ZaiProvider.ChinaProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "five_hour", "weekly", "tools" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(GroqProvider.ProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "requests.daily", "tokens.minute" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(MiniMaxProvider.ProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "five_hour", "weekly" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(MiniMaxAdminProvider.ProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "balance.available", "balance.cash", "balance.voucher" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(MartLlmProvider.ProviderId)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "balance.available", "balance.total" }));
		});
	}

	[Test]
	public void Every_new_experimental_provider_is_labelled_in_its_descriptor()
	{
		var experimental = new[]
		{
			ProviderRegistry.OpenAi(),
			ProviderRegistry.Anthropic(),
			ProviderRegistry.Mistral(),
			ProviderRegistry.Xai(),
			ProviderRegistry.Kimi(),
			ProviderRegistry.VercelAiGateway(),
			ProviderRegistry.Synthetic(),
			ProviderRegistry.Zai(),
			ProviderRegistry.Zhipu(),
			ProviderRegistry.Groq(),
			ProviderRegistry.MiniMax(),
			ProviderRegistry.MiniMaxAdmin(),
			ProviderRegistry.MartLlm(),
			ProviderRegistry.ClaudeCode(),
			ProviderRegistry.Codex(),
			ProviderRegistry.GeminiCli(),
			ProviderRegistry.Antigravity(),
			ProviderRegistry.ClaudeWeb(),
			ProviderRegistry.ChatGptWeb(),
			ProviderRegistry.GitHubCopilot(),
			ProviderRegistry.Cursor()
		};

		Assert.Multiple(() =>
		{
			foreach (var descriptor in experimental)
			{
				Assert.That(descriptor.Experimental, Is.True, descriptor.Id);
				Assert.That(LocalizedTexts.Resolve(descriptor.DisplayName), Does.Contain("experimental"), descriptor.Id);
				Assert.That(LocalizedTexts.Resolve(descriptor.Description), Does.StartWith("Experimental:"), descriptor.Id);
				Assert.That(descriptor.MinimumRefreshSeconds, Is.GreaterThanOrEqualTo(60), descriptor.Id);
			}
		});

		var registry = ProviderRegistry.CreateDefault(new FixedHttpClientFactory(new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, "{}"))), new ManualTimeProvider(_now));
		Assert.That(registry.Descriptors.Select(descriptor => descriptor.Id).Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(registry.Descriptors.Count));
		Assert.That(registry.Descriptors.Count, Is.EqualTo(25));
		Assert.That(registry.FindDescriptor(ClaudeCodeProvider.ProviderId)!.Credential, Is.EqualTo(ProviderCredentialKind.LocalSignIn));
		Assert.That(registry.FindDescriptor(CodexProvider.ProviderId)!.Credential, Is.EqualTo(ProviderCredentialKind.LocalSignIn));
		Assert.That(registry.FindDescriptor(GeminiCliProvider.ProviderId)!.Credential, Is.EqualTo(ProviderCredentialKind.LocalSignIn));
		Assert.That(registry.FindDescriptor(AntigravityProvider.ProviderId)!.Credential, Is.EqualTo(ProviderCredentialKind.LocalSignIn));
		Assert.That(registry.FindDescriptor(ClaudeWebProvider.ProviderId)!.Credential, Is.EqualTo(ProviderCredentialKind.SessionCookie));
		Assert.That(registry.FindDescriptor(ChatGptWebProvider.ProviderId)!.Credential, Is.EqualTo(ProviderCredentialKind.SessionCookie));
		Assert.That(registry.FindDescriptor(GitHubCopilotProvider.ProviderId)!.Credential, Is.EqualTo(ProviderCredentialKind.LocalSignIn));
		Assert.That(registry.FindDescriptor(CursorProvider.ProviderId)!.Credential, Is.EqualTo(ProviderCredentialKind.SessionCookie));
		Assert.That(registry.FindDescriptor(OpenCodeGoProvider.ProviderId)!.Credential, Is.EqualTo(ProviderCredentialKind.ApiKey));
	}
}
