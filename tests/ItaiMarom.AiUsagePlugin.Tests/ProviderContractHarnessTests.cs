using System.Net;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Plugin.Testing;
using MacroDeck.Sdk;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

/// <summary>
/// Contract harness: runs every built-in provider descriptor through the real plugin pipeline (config
/// entry -> UsageService -> provider registry -> SnapshotStore) against recorded response fixtures, with
/// no account, API key or network access. Its job is to catch wiring regressions before publishing and to
/// fail when a new descriptor is added without a fixture scenario.
/// </summary>
[TestFixture]
public sealed class ProviderContractHarnessTests
{
	private const string ClaudeUsageJson = """
		{
		  "limits": [
		    { "kind": "session", "group": "session", "percent": 66, "resets_at": "2030-01-01T15:00:00Z" },
		    { "kind": "weekly_all", "group": "weekly", "percent": 23, "resets_at": "2030-01-07T18:00:00Z" },
		    { "kind": "weekly_scoped", "group": "weekly", "percent": 29, "resets_at": "2030-01-07T18:00:00Z",
		      "scope": { "model": { "id": "fable", "display_name": "Fable" } } }
		  ]
		}
		""";

	private const string WhamUsageJson = """
		{
		  "plan_type": "pro",
		  "rate_limit": {
		    "primary_window": { "used_percent": 4, "limit_window_seconds": 18000, "reset_at": 1893456000 },
		    "secondary_window": { "used_percent": 12, "limit_window_seconds": 604800, "reset_at": 1893456000 }
		  }
		}
		""";

	private const string GeminiQuotaJson = """
		{
		  "buckets": [
		    { "modelId": "gemini-2.5-pro", "tokenType": "REQUESTS", "remainingFraction": 0.7, "resetTime": "2030-01-01T00:00:00Z" }
		  ]
		}
		""";

	private const string AntigravityJson = """
		{
		  "status": "SUCCESS",
		  "command": { "data": { "groups": [
		    { "name": "Gemini", "buckets": [
		      { "id": "gemini-5h", "name": "5-hour limit", "window": "5h", "remaining_fraction": 0.8, "reset_time": "2030-01-01T00:00:00Z" },
		      { "id": "gemini-weekly", "name": "Weekly limit", "window": "weekly", "remaining_fraction": 0.25 }
		    ] }
		  ] } }
		}
		""";

	private const string CopilotJson = """
		{
		  "copilot_plan": "individual",
		  "quota_reset_date_utc": "2030-01-01T00:00:00.000Z",
		  "quota_snapshots": {
		    "chat": { "percent_remaining": 100.0, "unlimited": false, "has_quota": true, "remaining": 200, "entitlement": 200 },
		    "completions": { "percent_remaining": 100.0, "unlimited": false, "has_quota": true, "remaining": 2000, "entitlement": 2000 },
		    "premium_interactions": { "percent_remaining": 0.0, "unlimited": false, "has_quota": false, "remaining": 0, "entitlement": 0 }
		  }
		}
		""";

	private const string CursorJson = """
		{
		  "billingCycleEnd": "2030-01-01T00:00:00.000Z",
		  "membershipType": "pro",
		  "isUnlimited": false,
		  "individualUsage": { "plan": { "autoPercentUsed": 0, "apiPercentUsed": 46.444, "totalPercentUsed": 15.48 } }
		}
		""";

	private sealed record Scenario(
		string ProviderId,
		Func<HttpRequestMessage, HttpResponseMessage> Respond,
		string? Secret = "test-key",
		IReadOnlyDictionary<string, string>? Settings = null,
		IReadOnlyDictionary<string, string?>? Environment = null,
		IReadOnlyList<string>? ExpectedMetrics = null,
		bool ExpectsHttp = true,
		Action<IReadOnlyDictionary<string, MetricSnapshot>>? Verify = null);

	[Test]
	public async Task Every_provider_descriptor_completes_a_read_through_the_plugin_pipeline_with_fixtures()
	{
		var root = Path.Combine(Path.GetTempPath(), "ai-usage-contract-harness", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		try
		{
			var registry = ProviderRegistry.CreateDefault(
				new FixedHttpClientFactory(new StubHandler(_ => StubHandler.Json(HttpStatusCode.NotFound, "{}"))),
				new ManualTimeProvider());
			var scenarios = CreateScenarios(root);
			Assert.That(
				scenarios.Select(scenario => scenario.ProviderId).ToList(),
				Is.EquivalentTo(registry.Descriptors.Select(descriptor => descriptor.Id).ToList()),
				"every built-in provider needs a contract scenario with a recorded fixture");

			var failures = new List<string>();
			foreach (var scenario in scenarios)
			{
				try
				{
					await RunScenarioAsync(scenario);
				}
				catch (AssertionException exception)
				{
					failures.Add($"{scenario.ProviderId}: {exception.Message}");
				}
			}

			Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures));
		}
		finally
		{
			try
			{
				Directory.Delete(root, recursive: true);
			}
			catch (IOException)
			{
			}
		}
	}

	private static async Task RunScenarioAsync(Scenario scenario)
	{
		var previousEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);
		if (scenario.Environment is not null)
		{
			foreach (var pair in scenario.Environment)
			{
				previousEnvironment[pair.Key] = Environment.GetEnvironmentVariable(pair.Key);
				Environment.SetEnvironmentVariable(pair.Key, pair.Value);
			}
		}

		try
		{
			var handler = new StubHandler(scenario.Respond);
			await using var harness = PluginTestHarness.Create(builder =>
			{
				Composition.Register(builder.UseLocalization(Strings.LocalizationCatalog));
				builder.Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(handler));
			});

			var entry = harness.Context.Config.AddEntry("Harness " + scenario.ProviderId);
			var registry = ProviderRegistry.CreateDefault(
				new FixedHttpClientFactory(new StubHandler(_ => StubHandler.Json(HttpStatusCode.NotFound, "{}"))),
				new ManualTimeProvider());
			var groupId = registry.GroupOf(scenario.ProviderId)?.Id ?? scenario.ProviderId;
			harness.Context.Config.SeedString(entry, ConnectionKeys.ProviderGroup, groupId);
			harness.Context.Config.SeedString(entry, ConnectionKeys.Provider, scenario.ProviderId);
			harness.Context.Config.SeedString(entry, ConnectionKeys.RefreshSeconds, "3600");
			if (scenario.Settings is not null)
			{
				foreach (var pair in scenario.Settings)
				{
					harness.Context.Config.SeedString(entry, pair.Key, pair.Value);
				}
			}

			if (scenario.Secret is not null)
			{
				harness.Context.Config.SeedSecret(entry, ConnectionKeys.ApiKey, scenario.Secret);
			}

			await harness.InitializeIntegrationsAsync();
			var snapshots = harness.Services.GetRequiredService<SnapshotStore>();
			await harness.Services.GetRequiredService<UsageService>().RefreshAsync(entry, force: true, CancellationToken.None);
			await Wait.UntilAsync(
				() => snapshots.Get(entry) is { Status: ConnectionStatus.Ok or ConnectionStatus.Error or ConnectionStatus.Stale },
				TimeSpan.FromSeconds(10));

			var snapshot = snapshots.Get(entry);
			Assert.That(snapshot, Is.Not.Null);
			Assert.That(
				snapshot!.Status,
				Is.EqualTo(ConnectionStatus.Ok),
				$"{scenario.ProviderId} failed: {snapshot.Failure} ({snapshot.FailureMessage})");
			var ids = snapshot.Metrics.Select(metric => metric.Id).ToList();
			Assert.That(ids, Is.Not.Empty, $"{scenario.ProviderId} returned no metrics from its fixture");
			Assert.That(ids.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(ids.Count), $"{scenario.ProviderId} returned duplicate metric ids");
			foreach (var expected in scenario.ExpectedMetrics ?? [])
			{
				Assert.That(ids, Does.Contain(expected), $"{scenario.ProviderId} fixture did not map {expected}");
			}

			scenario.Verify?.Invoke(snapshot.Metrics.ToDictionary(metric => metric.Id, StringComparer.Ordinal));

			if (scenario.ExpectsHttp)
			{
				Assert.That(handler.Requests, Is.Not.Empty, $"{scenario.ProviderId} made no HTTP request");
			}
		}
		finally
		{
			foreach (var pair in previousEnvironment)
			{
				Environment.SetEnvironmentVariable(pair.Key, pair.Value);
			}
		}
	}

	private static List<Scenario> CreateScenarios(string root)
	{
		var claudeDir = Path.Combine(root, "claude");
		Directory.CreateDirectory(claudeDir);
		File.WriteAllText(Path.Combine(claudeDir, ".credentials.json"), $$"""
			{ "claudeAiOauth": { "accessToken": "harness-claude", "expiresAt": {{DateTimeOffset.UtcNow.AddHours(4).ToUnixTimeMilliseconds()}} } }
			""");

		var codexDir = Path.Combine(root, "codex");
		Directory.CreateDirectory(codexDir);
		File.WriteAllText(Path.Combine(codexDir, "auth.json"), """{ "tokens": { "access_token": "harness-codex", "account_id": "acct-harness" } }""");

		var geminiDir = Path.Combine(root, "gemini");
		Directory.CreateDirectory(geminiDir);
		File.WriteAllText(Path.Combine(geminiDir, "oauth_creds.json"), $$"""
			{ "access_token": "harness-gemini", "refresh_token": "harness-refresh", "expiry_date": {{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds()}} }
			""");

		var agyDir = Path.Combine(root, "agy");
		Directory.CreateDirectory(agyDir);
		File.WriteAllText(Path.Combine(agyDir, "agy-fixture.json"), AntigravityJson);
		string agyPath;
		if (OperatingSystem.IsWindows())
		{
			agyPath = Path.Combine(agyDir, "agy.cmd");
			File.WriteAllText(agyPath, "@echo off\r\ntype \"%~dp0agy-fixture.json\"\r\n");
		}
		else
		{
			agyPath = Path.Combine(agyDir, "agy");
			File.WriteAllText(agyPath, "#!/bin/sh\nexec cat \"$(dirname \"$0\")/agy-fixture.json\"\n");
			File.SetUnixFileMode(
				agyPath,
				UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
				UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
				UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
		}

		static HttpResponseMessage Ok(string json) => StubHandler.Json(HttpStatusCode.OK, json);
		static HttpResponseMessage NotFound() => StubHandler.Json(HttpStatusCode.NotFound, "{}");

		static void Check(
			MetricSnapshot metric,
			decimal? value = null,
			decimal? limit = null,
			decimal? percentUsed = null,
			string? unit = null,
			MetricDirection? direction = null,
			bool? percentIsSupplied = null,
			bool? limitReached = null,
			string? windowLabel = null)
		{
			if (value is not null) Assert.That(metric.Value, Is.EqualTo(value), $"{metric.Id}.Value");
			if (limit is not null) Assert.That(metric.Limit, Is.EqualTo(limit), $"{metric.Id}.Limit");
			if (percentUsed is not null) Assert.That(metric.PercentUsed, Is.EqualTo(percentUsed), $"{metric.Id}.PercentUsed");
			if (unit is not null) Assert.That(metric.Unit, Is.EqualTo(unit), $"{metric.Id}.Unit");
			if (direction is not null) Assert.That(metric.Direction, Is.EqualTo(direction), $"{metric.Id}.Direction");
			if (percentIsSupplied is not null) Assert.That(metric.PercentIsSupplied, Is.EqualTo(percentIsSupplied), $"{metric.Id}.PercentIsSupplied");
			if (limitReached is not null) Assert.That(metric.LimitReached, Is.EqualTo(limitReached), $"{metric.Id}.LimitReached");
			if (windowLabel is not null) Assert.That(metric.WindowLabel, Is.EqualTo(windowLabel), $"{metric.Id}.WindowLabel");
		}

		static void CheckPercent(
			IReadOnlyDictionary<string, MetricSnapshot> metrics,
			string id,
			decimal percent,
			MetricDirection direction = MetricDirection.Used)
		{
			Check(metrics[id], percentUsed: percent, percentIsSupplied: true, direction: direction);
		}

		return
		[
			new Scenario(
				OpenCodeGoProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath switch
				{
					"/inference/go/v1/usage" => Ok(Fixtures.GoUsageBody),
					"/inference/go/v1/models" => Ok(Fixtures.GoModelsBody),
					_ => NotFound()
				},
				ExpectedMetrics: ["rolling", "weekly", "monthly"],
				Verify: metrics => CheckPercent(metrics, "rolling", 30m)),
			new Scenario(
				GenericJsonProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath == "/usage" ? Ok("""{ "balance": 12.5 }""") : NotFound(),
				Secret: null,
				Settings: new Dictionary<string, string>(StringComparer.Ordinal)
				{
					[GenericKeys.Url] = "https://api.example.com/usage",
					[GenericKeys.Method] = "GET",
					[GenericKeys.Auth] = "none",
					[GenericKeys.MappingJson] = """{"version":1,"metrics":[{"id":"balance","label":"Balance","path":"$.balance","unit":"USD"}]}"""
				},
				ExpectedMetrics: ["balance"],
				Verify: metrics => Check(metrics["balance"], value: 12.5m, unit: "USD", direction: MetricDirection.Used)),
			new Scenario(
				OpenAiProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath switch
				{
					"/v1/organization/costs" => Ok(Fixtures.OpenAiCostsTodayBody),
					"/v1/organization/usage/completions" => Ok(Fixtures.OpenAiUsageTodayBody),
					_ => NotFound()
				},
				ExpectedMetrics: ["cost.today", "cost.yesterday", "tokens.input.today", "tokens.output.today", "requests.today"],
				Verify: metrics => Check(metrics["cost.today"], value: 1.25m, unit: "USD", direction: MetricDirection.Used)),
			new Scenario(
				AnthropicProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath switch
				{
					"/v1/organizations/analytics/cost" => Ok(Fixtures.AnthropicCostMonthBody),
					"/v1/organizations/analytics/usage" => Ok(Fixtures.AnthropicUsageMonthBody),
					_ => NotFound()
				},
				ExpectedMetrics: ["cost.month", "tokens.month", "requests.month"],
				Verify: metrics => Check(metrics["cost.month"], value: 412.805m, unit: "USD", direction: MetricDirection.Used)),
			new Scenario(
				ClaudeCodeProvider.ProviderId,
				request => request.RequestUri!.Host == "api.anthropic.com" ? Ok(ClaudeUsageJson) : NotFound(),
				Secret: null,
				Environment: new Dictionary<string, string?>(StringComparer.Ordinal) { ["CLAUDE_CONFIG_DIR"] = claudeDir },
				ExpectedMetrics: ["five_hour", "weekly", "weekly.fable"],
				Verify: metrics =>
				{
					CheckPercent(metrics, "five_hour", 66m);
					CheckPercent(metrics, "weekly", 23m);
					CheckPercent(metrics, "weekly.fable", 29m);
				}),
			new Scenario(
				CodexProvider.ProviderId,
				request => request.RequestUri!.Host == "chatgpt.com" ? Ok(WhamUsageJson) : NotFound(),
				Secret: null,
				Environment: new Dictionary<string, string?>(StringComparer.Ordinal) { ["CODEX_HOME"] = codexDir },
				ExpectedMetrics: ["five_hour", "weekly"],
				Verify: metrics =>
				{
					CheckPercent(metrics, "five_hour", 4m);
					CheckPercent(metrics, "weekly", 12m);
				}),
			new Scenario(
				GeminiCliProvider.ProviderId,
				request => request.RequestUri!.AbsoluteUri switch
				{
					"https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist" => Ok("""{ "cloudaicompanionProject": "proj-harness" }"""),
					"https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuota" => Ok(GeminiQuotaJson),
					_ => NotFound()
				},
				Secret: null,
				Environment: new Dictionary<string, string?>(StringComparer.Ordinal) { ["GEMINI_CONFIG_DIR"] = geminiDir },
				ExpectedMetrics: ["gemini-2-5-pro"],
				Verify: metrics =>
				{
					var metric = metrics["gemini-2-5-pro"];
					Check(metric, value: 70m, unit: "%", direction: MetricDirection.Remaining, limitReached: false);
					Assert.That(metric.PercentUsed, Is.Null, "a remaining fraction must never become a used percentage");
				}),
			new Scenario(
				AntigravityProvider.ProviderId,
				_ => NotFound(),
				Secret: null,
				Environment: new Dictionary<string, string?>(StringComparer.Ordinal) { ["AGY_BIN"] = agyPath },
				ExpectedMetrics: ["gemini-5h", "gemini-weekly"],
				ExpectsHttp: false,
				Verify: metrics =>
				{
					Check(metrics["gemini-5h"], value: 80m, unit: "%", direction: MetricDirection.Remaining, windowLabel: "5h");
					Check(metrics["gemini-weekly"], value: 25m, unit: "%", direction: MetricDirection.Remaining, windowLabel: "weekly");
					Assert.That(metrics["gemini-5h"].PercentUsed, Is.Null);
					Assert.That(metrics["gemini-weekly"].PercentUsed, Is.Null);
				}),
			new Scenario(
				ClaudeWebProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath switch
				{
					"/api/organizations" => Ok("""[ { "uuid": "org-harness", "capabilities": ["claude_pro"] } ]"""),
					"/api/organizations/org-harness/usage" => Ok(ClaudeUsageJson),
					_ => NotFound()
				},
				Secret: "sessionKey=harness",
				ExpectedMetrics: ["five_hour", "weekly", "weekly.fable"],
				Verify: metrics =>
				{
					CheckPercent(metrics, "five_hour", 66m);
					CheckPercent(metrics, "weekly", 23m);
					CheckPercent(metrics, "weekly.fable", 29m);
				}),
			new Scenario(
				ChatGptWebProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath switch
				{
					"/api/auth/session" => Ok("""{ "accessToken": "opaque-web-token" }"""),
					"/backend-api/accounts/check/v4-2023-04-27" => Ok("""{ "accounts": { "a": { "account": { "account_id": "acct-harness", "account_user_role": "account-owner" } } } }"""),
					"/backend-api/wham/usage" => Ok(WhamUsageJson),
					_ => NotFound()
				},
				Secret: "session=harness",
				ExpectedMetrics: ["five_hour", "weekly"],
				Verify: metrics =>
				{
					CheckPercent(metrics, "five_hour", 4m);
					CheckPercent(metrics, "weekly", 12m);
				}),
			new Scenario(
				GitHubCopilotProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath == "/copilot_internal/user" ? Ok(CopilotJson) : NotFound(),
				Secret: null,
				Environment: new Dictionary<string, string?>(StringComparer.Ordinal)
				{
					["GH_TOKEN"] = "harness-gh-token",
					["GH_BIN"] = Path.Combine(root, "no-gh", "gh.exe")
				},
				ExpectedMetrics: ["chat", "completions"],
				Verify: metrics =>
				{
					Check(metrics["chat"], value: 200m, limit: 200m, unit: "requests", direction: MetricDirection.Remaining, limitReached: false);
					Check(metrics["completions"], value: 2000m, limit: 2000m, unit: "requests", direction: MetricDirection.Remaining);
					Assert.That(metrics.ContainsKey("premium_interactions"), Is.False, "a pool with has_quota=false is omitted");
					Assert.That(metrics["chat"].PercentUsed, Is.Null);
				}),
			new Scenario(
				CursorProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath == "/api/usage-summary" ? Ok(CursorJson) : NotFound(),
				Secret: "WorkosCursorSessionToken=harness",
				ExpectedMetrics: ["total", "auto", "api"],
				Verify: metrics =>
				{
					CheckPercent(metrics, "total", 15.48m);
					CheckPercent(metrics, "auto", 0m);
					CheckPercent(metrics, "api", 46.444m);
				}),
			new Scenario(
				MistralProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath == "/v1/billing/budget" ? Ok(Fixtures.MistralBudgetBody) : NotFound(),
				ExpectedMetrics: ["api.budget", "vibe.budget"]),
			new Scenario(
				XaiProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath switch
				{
					"/auth/management-keys/validation" => Ok(Fixtures.XaiValidationBody),
					"/v1/billing/teams/65c1e471-205f-4566-9c5a-07198badf4ce/prepaid/balance" => Ok(Fixtures.XaiBalanceBody),
					_ => NotFound()
				},
				ExpectedMetrics: ["prepaid.balance"]),
			new Scenario(
				KimiProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath == "/v1/users/me/balance" ? Ok(Fixtures.KimiBalanceBody) : NotFound(),
				ExpectedMetrics: ["balance.available", "balance.voucher", "balance.cash"]),
			new Scenario(
				VercelAiGatewayProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath switch
				{
					"/v1/credits" => Ok(Fixtures.VercelCreditsBody),
					"/v1/models" => Ok(Fixtures.VercelModelsBody),
					_ => NotFound()
				},
				ExpectedMetrics: ["credits.balance", "credits.used", "tokenpass.remaining", "tokenpass.window"]),
			new Scenario(
				MiniMaxProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath == "/backend/account/token_plan/remains_percent" ? Ok(Fixtures.MiniMaxUsageBody) : NotFound(),
				ExpectedMetrics: ["five_hour", "weekly"]),
			new Scenario(
				MiniMaxAdminProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath == "/v1/admin/balance" ? Ok(Fixtures.MiniMaxAdminBalanceBody) : NotFound(),
				ExpectedMetrics: ["balance.available", "balance.cash", "balance.voucher"]),
			new Scenario(
				MartLlmProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath == "/v1/balance" ? Ok(Fixtures.MartLlmBalanceBody) : NotFound(),
				ExpectedMetrics: ["balance.available", "balance.total"]),
			new Scenario(
				OpenRouterProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath switch
				{
					"/api/v1/key" => Ok(Fixtures.OpenRouterKeyBody),
					"/api/v1/models" => Ok(Fixtures.OpenRouterModelsBody),
					_ => NotFound()
				},
				ExpectedMetrics: ["usage.daily", "usage.weekly", "usage.monthly", "usage.all_time", "key.limit", "free.daily", "budget.remaining"]),
			new Scenario(
				DeepSeekProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath switch
				{
					"/user/balance" => Ok(Fixtures.DeepSeekBalanceBody),
					"/models" => Ok(Fixtures.DeepSeekModelsBody),
					_ => NotFound()
				},
				ExpectedMetrics: ["balance.cny.total", "balance.cny.granted", "balance.cny.topped_up", "balance.usd.total", "balance.usd.granted", "balance.usd.topped_up"]),
			new Scenario(
				SyntheticProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath == "/v2/quotas" ? Ok(Fixtures.SyntheticQuotasBody) : NotFound(),
				ExpectedMetrics: ["subscription.requests", "search.hourly", "tool_calls.daily", "rolling.requests", "weekly.credits"]),
			new Scenario(
				GroqProvider.ProviderId,
				request => request.RequestUri!.AbsolutePath == "/openai/v1/models"
					? StubHandler.Json(HttpStatusCode.OK, Fixtures.GroqModelsBody, response =>
					{
						response.Headers.TryAddWithoutValidation("x-ratelimit-limit-requests", "14400");
						response.Headers.TryAddWithoutValidation("x-ratelimit-remaining-requests", "14370");
						response.Headers.TryAddWithoutValidation("x-ratelimit-reset-requests", "2m59.56s");
						response.Headers.TryAddWithoutValidation("x-ratelimit-limit-tokens", "18000");
						response.Headers.TryAddWithoutValidation("x-ratelimit-remaining-tokens", "17997");
						response.Headers.TryAddWithoutValidation("x-ratelimit-reset-tokens", "7.66s");
					})
					: NotFound(),
				ExpectedMetrics: ["requests.daily", "tokens.minute"]),
			new Scenario(
				ZaiProvider.GlobalProviderId,
				request => request.RequestUri!.Host == "api.z.ai" && request.RequestUri!.AbsolutePath == "/api/monitor/usage/quota/limit" ? Ok(Fixtures.ZaiQuotaBody) : NotFound(),
				ExpectedMetrics: ["five_hour", "weekly", "tools"]),
			new Scenario(
				ZaiProvider.ChinaProviderId,
				request => request.RequestUri!.Host == "open.bigmodel.cn" && request.RequestUri!.AbsolutePath == "/api/monitor/usage/quota/limit" ? Ok(Fixtures.ZaiQuotaBody) : NotFound(),
				ExpectedMetrics: ["five_hour", "weekly", "tools"])
		];
	}
}
