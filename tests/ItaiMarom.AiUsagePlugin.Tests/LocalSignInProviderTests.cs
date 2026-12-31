using System.Net;
using System.Text;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.ConfigFlow;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Plugin.Testing;
using MacroDeck.Sdk.ConfigFlow;
using MacroDeck.Sdk.Http;
using NUnit.Framework;
using Serilog;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class LocalSignInProviderTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

	private static readonly ILogger _logger = new LoggerConfiguration().CreateLogger();

	[OneTimeTearDown]
	public void DisposeLogger()
	{
		(_logger as IDisposable)?.Dispose();
	}

	private static string TempDir()
	{
		var path = Path.Combine(Path.GetTempPath(), "ai-usage-hub-tests", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(path);
		return path;
	}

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

	private static string Jwt(object payload)
	{
		static string Encode(string value)
		{
			return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
		}

		return Encode("""{"alg":"none"}""") + "." + Encode(JsonSerializer.Serialize(payload)) + ".signature";
	}

	private static string WhamBody(DateTimeOffset now)
	{
		var resetAt = now.AddHours(3).ToUnixTimeSeconds();
		return $$"""
			{
			  "plan_type": "pro",
			  "rate_limit": {
			    "primary_window": { "used_percent": 4.0, "limit_window_seconds": 18000, "reset_at": {{resetAt}} },
			    "secondary_window": { "used_percent": 12.0, "limit_window_seconds": 604800, "reset_after_seconds": 3600 },
			    "limit_reached": false
			  },
			  "additional_rate_limits": [
			    { "limit_name": "Spark", "rate_limit": {
			      "primary_window": { "used_percent": 50.0, "limit_window_seconds": 18000, "reset_at": {{resetAt}} }
			    } }
			  ]
			}
			""";
	}

	// ----- Codex (local sign-in) -----

	[Test]
	public async Task Codex_reads_auth_file_derives_the_account_id_from_the_token_and_parses_windows()
	{
		var dir = TempDir();
		var token = Jwt(new Dictionary<string, object>
		{
			["https://api.openai.com/auth"] = new Dictionary<string, string> { ["chatgpt_account_id"] = "acct-123" }
		});
		await File.WriteAllTextAsync(Path.Combine(dir, "auth.json"), JsonSerializer.Serialize(new Dictionary<string, object>
		{
			["tokens"] = new Dictionary<string, string> { ["access_token"] = token }
		}));
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, WhamBody(_now)));
		var provider = new CodexProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Codex", ProviderId = CodexProvider.ProviderId };

		await WithEnvAsync("CODEX_HOME", dir, async () =>
		{
			var result = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(result.Succeeded, Is.True);
			var metrics = result.Metrics.ToDictionary(metric => metric.Id);
			Assert.Multiple(() =>
			{
				Assert.That(metrics.Keys, Is.EquivalentTo(new List<string> { "five_hour", "weekly", "extra.spark.five_hour" }));
				Assert.That(metrics["five_hour"].PercentUsed, Is.EqualTo(4m));
				Assert.That(metrics["five_hour"].Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.Codex.FiveHour())));
				Assert.That(metrics["five_hour"].ResetsAt, Is.EqualTo(_now.AddHours(3)));
				Assert.That(metrics["weekly"].PercentUsed, Is.EqualTo(12m));
				Assert.That(metrics["weekly"].ResetsAt, Is.EqualTo(_now.AddSeconds(3600)));
				Assert.That(metrics["extra.spark.five_hour"].PercentUsed, Is.EqualTo(50m));
				Assert.That(metrics["extra.spark.five_hour"].Label, Is.EqualTo(LocalizedTexts.Resolve(
					Strings.Providers.Codex.ExtraLimit(LocalizedText.FromLiteral("Spark"), Strings.Providers.Codex.FiveHour()))));
				Assert.That(result.Inventory.Single().Label, Is.EqualTo("pro"));
			});

			var request = handler.Requests.Single();
			Assert.That(request.RequestUri!.ToString(), Is.EqualTo("https://chatgpt.com/backend-api/wham/usage"));
			Assert.That(request.Headers.Authorization?.ToString(), Is.EqualTo("Bearer " + token));
			Assert.That(request.Headers.GetValues("ChatGPT-Account-Id").Single(), Is.EqualTo("acct-123"));
		});
	}

	[Test]
	public async Task Codex_reports_sign_in_required_when_its_auth_file_is_missing_or_rejected()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.Unauthorized, "{}"));
		var provider = new CodexProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Codex", ProviderId = CodexProvider.ProviderId };

		await WithEnvAsync("CODEX_HOME", TempDir(), async () =>
		{
			var missing = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(missing.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(missing.FailureDetail, Is.EqualTo("codex-sign-in-required"));
		});
		Assert.That(handler.CallCount, Is.EqualTo(0));

		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, "auth.json"), """{ "tokens": { "access_token": "opaque", "account_id": "acct-stored" } }""");
		await WithEnvAsync("CODEX_HOME", dir, async () =>
		{
			var rejected = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(rejected.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(rejected.FailureDetail, Is.EqualTo("codex-sign-in-required"));
		});
		Assert.That(handler.Requests.Single().Headers.GetValues("ChatGPT-Account-Id").Single(), Is.EqualTo("acct-stored"));
	}

	[Test]
	public void Codex_account_id_claims_are_validated_and_malformed_responses_fail()
	{
		Assert.That(CodexProvider.AccountIdFromAccessToken(Jwt(new { chatgpt_account_id = "direct" })), Is.EqualTo("direct"));
		Assert.That(CodexProvider.AccountIdFromAccessToken("not-a-jwt"), Is.Null);
		Assert.That(CodexProvider.AccountIdFromAccessToken("a.b.c"), Is.Null);

		using var malformed = JsonDocument.Parse("""{ "rate_limit": null }""");
		var result = CodexProvider.ParseUsage(malformed.RootElement, _now);
		Assert.That(result.Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	// ----- Antigravity CLI -----

	[Test]
	public void Antigravity_parses_groups_buckets_and_remaining_fractions()
	{
		using var document = JsonDocument.Parse("""
			{
			  "status": "SUCCESS",
			  "command": { "data": { "groups": [
			    { "name": "Gemini", "buckets": [
			      { "id": "gemini-5h", "name": "5-hour limit remaining", "window": "5h", "remaining_fraction": 0.8, "reset_time": "2026-12-28T20:00:00Z" },
			      { "id": "gemini-weekly", "name": "Weekly limit", "remaining_fraction": 0.25 },
			      { "id": "bad-fraction", "remaining_fraction": 1.5 }
			    ] },
			    { "name": "Third party", "buckets": [
			      { "id": "3p-5h", "remaining_fraction": 0 }
			    ] }
			  ] } }
			}
			""");
		var result = AntigravityProvider.ParseOutput(document.RootElement);

		Assert.That(result.Succeeded, Is.True);
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics.Keys, Is.EquivalentTo(new List<string> { "gemini-5h", "gemini-weekly", "3p-5h" }));
			Assert.That(metrics["gemini-5h"].Value, Is.EqualTo(80m));
			Assert.That(metrics["gemini-5h"].Unit, Is.EqualTo("%"));
			Assert.That(metrics["gemini-5h"].Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metrics["gemini-5h"].ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 12, 28, 20, 0, 0, TimeSpan.Zero)));
			Assert.That(metrics["gemini-5h"].Label, Is.EqualTo(LocalizedTexts.Resolve(
				Strings.Providers.Antigravity.BucketRemaining(LocalizedText.FromLiteral("Gemini"), LocalizedText.FromLiteral("5-hour limit")))));
			Assert.That(metrics["gemini-5h"].WindowLabel, Is.EqualTo("5h"));
			Assert.That(metrics["gemini-weekly"].WindowLabel, Is.EqualTo("Gemini"));
			Assert.That(metrics["gemini-weekly"].Value, Is.EqualTo(25m));
			Assert.That(metrics["3p-5h"].Value, Is.EqualTo(0m));
			Assert.That(metrics["3p-5h"].LimitReached, Is.True);
		});
	}

	[Test]
	public void Antigravity_rejects_non_success_or_malformed_output()
	{
		using var failed = JsonDocument.Parse("""{ "status": "FAILED", "response": "not signed in" }""");
		Assert.That(AntigravityProvider.ParseOutput(failed.RootElement).Failure, Is.EqualTo(FailureCategory.Rejected));

		using var missing = JsonDocument.Parse("""{ "status": "SUCCESS", "command": { "data": {} } }""");
		Assert.That(AntigravityProvider.ParseOutput(missing.RootElement).Failure, Is.EqualTo(FailureCategory.InvalidResponse));

		using var array = JsonDocument.Parse("[]");
		Assert.That(AntigravityProvider.ParseOutput(array.RootElement).Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	[Test]
	public async Task Local_sign_in_readers_are_bounded()
	{
		var (text, exceeded) = await LocalSignIn.ReadBoundedAsync(new StringReader(new string('a', 80)), 50, CancellationToken.None);
		Assert.That(exceeded, Is.True);
		Assert.That(text, Has.Length.EqualTo(50));

		var (shortText, shortExceeded) = await LocalSignIn.ReadBoundedAsync(new StringReader("ok"), 50, CancellationToken.None);
		Assert.That(shortExceeded, Is.False);
		Assert.That(shortText, Is.EqualTo("ok"));

		var dir = TempDir();
		var big = Path.Combine(dir, "big.json");
		await File.WriteAllTextAsync(big, "{\"a\":\"" + new string('x', 512 * 1024) + "\"}");
		Assert.That(await LocalSignIn.ReadJsonFileAsync(big, CancellationToken.None), Is.Null);
	}

	// ----- Static metric catalogue -----

	[Test]
	public void New_providers_declare_static_metrics_only_where_the_ids_are_fixed()
	{
		Assert.Multiple(() =>
		{
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(CodexProvider.ProviderId, null)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "five_hour", "weekly" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(AntigravityProvider.ProviderId, null)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "gemini-weekly" }));
		});
	}

	// ----- Setup flow -----

	private static UsageConfigFlow CreateFlow(StubHandler handler)
	{
		var factory = new FixedHttpClientFactory(handler);
		var time = new ManualTimeProvider(_now);
		var registry = ProviderRegistry.CreateDefault(factory, time);
		return new UsageConfigFlow(registry, factory, time, _logger);
	}

	private static Task<ConfigFlowResult> SubmitAsync(UsageConfigFlow flow, string stepId, params (string Key, object? Value)[] input)
	{
		var dictionary = new Dictionary<string, object?>(StringComparer.Ordinal);
		foreach (var (key, value) in input)
		{
			dictionary[key] = value;
		}

		return flow.SubmitAsync(stepId, dictionary, new StubContext(), CancellationToken.None);
	}

	private static async Task<ConfigFlowResult> ChooseProviderAsync(UsageConfigFlow flow, string providerId)
	{
		var groupStep = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, ProviderGroups.OpenAiId));
		Assert.That(groupStep.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.SignInStep));
		return await SubmitAsync(flow, UsageConfigFlow.SignInStep, (ConnectionKeys.Provider, providerId));
	}

	[Test]
	public async Task Local_sign_in_provider_needs_no_key_field_and_validates_the_cli_sign_in()
	{
		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, "auth.json"), """
			{ "tokens": { "access_token": "codex-access", "account_id": "acct-test" } }
			""");
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, WhamBody(_now)));
		var flow = CreateFlow(handler);

		var picker = await ChooseProviderAsync(flow, CodexProvider.ProviderId);
		Assert.That(picker.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep));
		Assert.That(picker.NextStep.Fields.Select(field => field.Name), Is.EqualTo(new List<string> { "name", "consent" }), "a local sign-in provider asks for no secret, only explicit consent");
		Assert.That(picker.NextStep.Instructions, Is.Not.Null.And.Not.Empty);

		await WithEnvAsync("CODEX_HOME", dir, async () =>
		{
			var complete = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Codex"), ("consent", true));
			Assert.That(complete.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
			Assert.That(complete.Values![ConnectionKeys.Provider].Value, Is.EqualTo(CodexProvider.ProviderId));
			Assert.That(complete.Values[ConnectionKeys.ProviderGroup].Value, Is.EqualTo(ProviderGroups.OpenAiId));
			Assert.That(complete.Values, Does.Not.ContainKey(ConnectionKeys.ApiKey));
			Assert.That(complete.Values[ConnectionKeys.RefreshSeconds].Value, Is.EqualTo("300"));
			Assert.That(handler.CallCount, Is.EqualTo(1));
		});
	}

	[Test]
	public async Task Local_sign_in_provider_that_is_not_signed_in_shows_an_error_and_saves_nothing()
	{
		var flow = CreateFlow(new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, "{}")));
		await ChooseProviderAsync(flow, CodexProvider.ProviderId);

		await WithEnvAsync("CODEX_HOME", TempDir(), async () =>
		{
			var result = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Codex"), ("consent", true));
			Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
			Assert.That(LocalizedTexts.Resolve(result.ErrorMessage), Does.Contain("Could not read usage with the local sign-in"));
			Assert.That(LocalizedTexts.Resolve(result.ErrorMessage), Does.Contain("Sign-in failed"));
		});
	}

	[Test]
	public async Task Reusing_a_local_cli_sign_in_requires_explicit_consent_before_reading_anything()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, WhamBody(_now)));
		var flow = CreateFlow(handler);
		var picker = await ChooseProviderAsync(flow, CodexProvider.ProviderId);
		var consent = picker.NextStep!.Fields.Single(field => field.Name == "consent");
		Assert.That(LocalizedTexts.Resolve(consent.Label!), Is.EqualTo(LocalizedTexts.Resolve(Strings.Setup.Consent.Label())));
		Assert.That(LocalizedTexts.Resolve(picker.NextStep.Instructions!.First(instruction => LocalizedTexts.Resolve(instruction.Text).Contains("Why:", StringComparison.Ordinal)).Text), Does.Contain("own endpoint"));

		await WithEnvAsync("CODEX_HOME", TempDir(), async () =>
		{
			var withoutConsent = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Codex"));
			Assert.That(withoutConsent.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
			Assert.That(withoutConsent.FieldErrors, Does.ContainKey("consent"));
			Assert.That(handler.CallCount, Is.EqualTo(0), "nothing is read before the user confirms");
		});
	}

	private sealed class StubContext : IConfigFlowContext
	{
		public IOAuthSession OAuth => throw new NotSupportedException();

		public IHostHttp Http => DefaultHostHttp.Instance;
	}
}
