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
public sealed class LocalSignInAndSessionProviderTests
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

	private static string ClaudeUsageBody => """
		{
		  "five_hour": { "utilization": 9, "resets_at": "2026-12-28T15:00:00Z" },
		  "seven_day": { "utilization": 18, "resets_at": "2027-01-02T18:00:00Z" },
		  "seven_day_opus": null,
		  "seven_day_sonnet": { "utilization": 0, "resets_at": null },
		  "limits": [
		    { "kind": "session", "group": "session", "percent": 66, "resets_at": "2026-12-28T15:00:00Z" },
		    { "kind": "weekly_all", "group": "weekly", "percent": 23, "resets_at": "2027-01-02T18:00:00Z" },
		    { "kind": "weekly_scoped", "group": "weekly", "percent": 29, "resets_at": "2027-01-02T18:00:00Z",
		      "scope": { "model": { "id": "fable", "display_name": "Fable" }, "surface": null } }
		  ]
		}
		""";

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

	private static string GeminiQuotaBody => """
		{
		  "buckets": [
		    { "modelId": "gemini-2.5-pro", "tokenType": "REQUESTS", "remainingFraction": 0.76175, "resetTime": "2026-12-28T22:19:52Z" },
		    { "modelId": "gemini-2.5-flash", "tokenType": "REQUESTS", "remainingFraction": 0, "resetTime": "2026-12-28T22:19:52Z" },
		    { "modelId": "gemini-2.5-pro_vertex", "remainingFraction": 0.1 },
		    { "modelId": "gemini-3-unknown", "remainingFraction": 1.5 }
		  ]
		}
		""";

	// ----- Claude Code (local sign-in) -----

	[Test]
	public void Claude_code_parses_scoped_limits_and_legacy_windows()
	{
		using var document = JsonDocument.Parse(ClaudeUsageBody);
		var result = ClaudeCodeProvider.ParseUsage(document.RootElement);

		Assert.That(result.Succeeded, Is.True);
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics.Keys, Is.EquivalentTo(new List<string> { "five_hour", "weekly", "weekly.fable", "weekly.sonnet" }));
			Assert.That(metrics["five_hour"].PercentUsed, Is.EqualTo(66m), "the provider's limits array takes precedence over the legacy five_hour field");
			Assert.That(metrics["five_hour"].PercentIsSupplied, Is.True);
			Assert.That(metrics["five_hour"].Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.FiveHour())));
			Assert.That(metrics["five_hour"].ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 12, 28, 15, 0, 0, TimeSpan.Zero)));
			Assert.That(metrics["weekly"].PercentUsed, Is.EqualTo(23m));
			Assert.That(metrics["weekly.fable"].PercentUsed, Is.EqualTo(29m));
			Assert.That(metrics["weekly.fable"].Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.WeeklyModelLimit(LocalizedText.FromLiteral("Fable")))));
			Assert.That(metrics["weekly.sonnet"].PercentUsed, Is.EqualTo(0m), "a supplied zero is kept");
			Assert.That(metrics["five_hour"].Direction, Is.EqualTo(MetricDirection.Used));
		});
	}

	[Test]
	public void Claude_code_legacy_windows_work_without_a_limits_array_and_bad_shapes_fail()
	{
		using var legacy = JsonDocument.Parse("""
			{ "five_hour": { "utilization": 100, "resets_at": "2026-12-28T15:00:00Z" }, "seven_day": { "utilization": 42 } }
			""");
		var result = ClaudeCodeProvider.ParseUsage(legacy.RootElement);
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.That(result.Succeeded, Is.True);
		Assert.That(metrics["five_hour"].LimitReached, Is.True);
		Assert.That(metrics["weekly"].PercentUsed, Is.EqualTo(42m));
		Assert.That(metrics["weekly"].ResetsAt, Is.Null);

		using var empty = JsonDocument.Parse("""{ "error": "nope" }""");
		var failed = ClaudeCodeProvider.ParseUsage(empty.RootElement);
		Assert.That(failed.Succeeded, Is.False);
		Assert.That(failed.Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	[Test]
	public async Task Claude_code_reads_its_own_credential_file_and_calls_the_oauth_usage_endpoint()
	{
		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, ".credentials.json"), $$"""
			{ "claudeAiOauth": { "accessToken": "claude-access", "expiresAt": {{_now.AddHours(4).ToUnixTimeMilliseconds()}} } }
			""");
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, ClaudeUsageBody));
		var provider = new ClaudeCodeProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			var result = await provider.FetchUsageAsync(new ProviderConnection
			{
				Id = Guid.NewGuid(),
				Name = "Claude",
				ProviderId = ClaudeCodeProvider.ProviderId
			}, CancellationToken.None);

			Assert.That(result.Succeeded, Is.True);
			Assert.That(result.Metrics, Has.Count.EqualTo(4));
			var request = handler.Requests.Single();
			Assert.That(request.RequestUri!.ToString(), Is.EqualTo("https://api.anthropic.com/api/oauth/usage"));
			Assert.That(request.Headers.Authorization?.ToString(), Is.EqualTo("Bearer claude-access"));
			Assert.That(request.Headers.GetValues("anthropic-beta").Single(), Is.EqualTo("oauth-2025-04-20"));
		});
	}

	[Test]
	public async Task Claude_code_reports_sign_in_required_for_missing_or_expired_credentials()
	{
		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, ".credentials.json"), $$"""
			{ "claudeAiOauth": { "accessToken": "claude-access", "expiresAt": {{_now.AddMinutes(-5).ToUnixTimeMilliseconds()}} } }
			""");
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, ClaudeUsageBody));
		var provider = new ClaudeCodeProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Claude", ProviderId = ClaudeCodeProvider.ProviderId };

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			var expired = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(expired.Succeeded, Is.False);
			Assert.That(expired.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(expired.FailureDetail, Is.EqualTo("claude-code-sign-in-required"));
		});

		await WithEnvAsync("CLAUDE_CONFIG_DIR", TempDir(), async () =>
		{
			var missing = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(missing.Succeeded, Is.False);
			Assert.That(missing.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(missing.FailureDetail, Is.EqualTo("claude-code-sign-in-required"));
		});

		Assert.That(handler.CallCount, Is.EqualTo(0));
	}

	[Test]
	public async Task Claude_code_refreshes_an_expired_access_token_in_memory_without_rewriting_the_file()
	{
		var dir = TempDir();
		var path = Path.Combine(dir, ".credentials.json");
		var original = $$"""
			{ "claudeAiOauth": { "accessToken": "", "refreshToken": "claude-refresh", "expiresAt": 0, "refreshTokenExpiresAt": {{_now.AddDays(20).ToUnixTimeMilliseconds()}} } }
			""";
		await File.WriteAllTextAsync(path, original);
		var handler = new StubHandler(request => request.RequestUri!.Host switch
		{
			"platform.claude.com" => StubHandler.Json(HttpStatusCode.OK, """{ "access_token": "fresh-claude", "expires_in": 3600, "refresh_token": "rotated-refresh" }"""),
			"api.anthropic.com" => StubHandler.Json(HttpStatusCode.OK, ClaudeUsageBody),
			_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")
		});
		var provider = new ClaudeCodeProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Claude", ProviderId = ClaudeCodeProvider.ProviderId };

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			var first = await provider.FetchUsageAsync(connection, CancellationToken.None);
			var second = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(first.Succeeded, Is.True, first.FailureDetail);
			Assert.That(second.Succeeded, Is.True, second.FailureDetail);
		});

		Assert.That(handler.Requests.Count(request => request.RequestUri!.Host == "platform.claude.com"), Is.EqualTo(1), "the refreshed token is cached in memory");
		Assert.That(handler.RequestBodies[0], Does.Contain("grant_type=refresh_token"));
		Assert.That(handler.RequestBodies[0], Does.Contain("refresh_token=claude-refresh"));
		Assert.That(handler.RequestBodies[0], Does.Contain("client_id=9d1c250a-e61b-44d9-88ed-5944d1962f5e"));
		Assert.That(handler.Requests.Where(request => request.RequestUri!.Host == "api.anthropic.com").All(request => request.Headers.Authorization?.ToString() == "Bearer fresh-claude"), Is.True);
		Assert.That(await File.ReadAllTextAsync(path), Is.EqualTo(original), "the credential file is read only");
	}

	[Test]
	public async Task Claude_code_reports_sign_in_required_when_refresh_is_rejected_or_expired()
	{
		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, ".credentials.json"), $$"""
			{ "claudeAiOauth": { "accessToken": "", "refreshToken": "dead-refresh", "refreshTokenExpiresAt": {{_now.AddDays(20).ToUnixTimeMilliseconds()}} } }
			""");
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.BadRequest, """{ "error": "invalid_grant" }"""));
		var provider = new ClaudeCodeProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Claude", ProviderId = ClaudeCodeProvider.ProviderId };

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			var rejected = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(rejected.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(rejected.FailureDetail, Is.EqualTo("claude-code-sign-in-required"));
		});
		Assert.That(handler.CallCount, Is.EqualTo(1));

		var expiredDir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(expiredDir, ".credentials.json"), $$"""
			{ "claudeAiOauth": { "accessToken": "", "refreshToken": "old-refresh", "refreshTokenExpiresAt": {{_now.AddDays(-1).ToUnixTimeMilliseconds()}} } }
			""");
		await WithEnvAsync("CLAUDE_CONFIG_DIR", expiredDir, async () =>
		{
			var expiredRefresh = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(expiredRefresh.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(expiredRefresh.FailureDetail, Is.EqualTo("claude-code-sign-in-required"));
		});
		Assert.That(handler.CallCount, Is.EqualTo(1), "an expired refresh token is not sent");
	}

	[Test]
	public async Task Claude_code_retries_once_with_a_refresh_when_the_usage_endpoint_rejects_the_token()
	{
		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, ".credentials.json"), $$"""
			{ "claudeAiOauth": { "accessToken": "stale-access", "refreshToken": "claude-refresh", "expiresAt": {{_now.AddHours(4).ToUnixTimeMilliseconds()}}, "refreshTokenExpiresAt": {{_now.AddDays(20).ToUnixTimeMilliseconds()}} } }
			""");
		var usageCalls = 0;
		var handler = new StubHandler(request =>
		{
			if (request.RequestUri!.Host == "platform.claude.com")
			{
				return StubHandler.Json(HttpStatusCode.OK, """{ "access_token": "fresh-claude", "expires_in": 3600 }""");
			}

			usageCalls++;
			return usageCalls == 1
				? StubHandler.Json(HttpStatusCode.Unauthorized, "{}")
				: StubHandler.Json(HttpStatusCode.OK, ClaudeUsageBody);
		});
		var provider = new ClaudeCodeProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Claude", ProviderId = ClaudeCodeProvider.ProviderId };

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			var result = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(result.Succeeded, Is.True, result.FailureDetail);
			Assert.That(result.Metrics, Has.Count.EqualTo(4));
		});

		Assert.That(usageCalls, Is.EqualTo(2));
		Assert.That(handler.Requests.Single(request => request.RequestUri!.Host == "platform.claude.com").Headers.Authorization, Is.Null);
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

	// ----- Gemini CLI (local sign-in) -----

	[Test]
	public async Task Gemini_cli_uses_the_stored_token_resolves_the_project_and_maps_remaining_quota()
	{
		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, "oauth_creds.json"), $$"""
			{ "access_token": "gem-access", "refresh_token": "gem-refresh", "expiry_date": {{_now.AddHours(1).ToUnixTimeMilliseconds()}} }
			""");
		var handler = new StubHandler(request => request.RequestUri!.AbsoluteUri switch
		{
			"https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist" => StubHandler.Json(HttpStatusCode.OK, """{ "cloudaicompanionProject": "proj-123" }"""),
			"https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuota" => StubHandler.Json(HttpStatusCode.OK, GeminiQuotaBody),
			_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")
		});
		var provider = new GeminiCliProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Gemini", ProviderId = GeminiCliProvider.ProviderId };

		await WithEnvAsync("GEMINI_CONFIG_DIR", dir, async () =>
		{
			var result = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(result.Succeeded, Is.True, result.FailureDetail);
			var metrics = result.Metrics.ToDictionary(metric => metric.Id);
			Assert.Multiple(() =>
			{
				Assert.That(metrics.Keys, Is.EquivalentTo(new List<string> { "gemini-2-5-pro", "gemini-2-5-flash" }));
				Assert.That(metrics["gemini-2-5-pro"].Value, Is.EqualTo(76.175m));
				Assert.That(metrics["gemini-2-5-pro"].Unit, Is.EqualTo("%"));
				Assert.That(metrics["gemini-2-5-pro"].Direction, Is.EqualTo(MetricDirection.Remaining));
				Assert.That(metrics["gemini-2-5-pro"].ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 12, 28, 22, 19, 52, TimeSpan.Zero)));
				Assert.That(metrics["gemini-2-5-pro"].Label, Is.EqualTo(LocalizedTexts.Resolve(
					Strings.Providers.GeminiCli.ModelRemaining(LocalizedText.FromLiteral("gemini-2.5-pro")))));
				Assert.That(metrics["gemini-2-5-flash"].Value, Is.EqualTo(0m));
				Assert.That(metrics["gemini-2-5-flash"].LimitReached, Is.True);
			});

			Assert.That(handler.Requests, Has.Count.EqualTo(2));
			Assert.That(handler.Requests.All(request => request.Headers.Authorization?.ToString() == "Bearer gem-access"), Is.True);
			Assert.That(handler.RequestBodies[0], Does.Contain("\"pluginType\":\"GEMINI\""));
			Assert.That(handler.RequestBodies[1], Is.EqualTo("""{"project":"proj-123"}"""));
		});
	}

	[Test]
	public async Task Gemini_cli_refreshes_an_expired_token_in_memory_without_rewriting_the_credential_file()
	{
		var dir = TempDir();
		var path = Path.Combine(dir, "oauth_creds.json");
		var original = $$"""
			{"access_token":"old-token","refresh_token":"gem-refresh","expiry_date":{{_now.AddMinutes(-10).ToUnixTimeMilliseconds()}}}
			""";
		await File.WriteAllTextAsync(path, original);
		var handler = new StubHandler(request => request.RequestUri!.AbsoluteUri switch
		{
			"https://oauth2.googleapis.com/token" => StubHandler.Json(HttpStatusCode.OK, """{ "access_token": "fresh-token", "expires_in": 3600 }"""),
			"https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist" => StubHandler.Json(HttpStatusCode.OK, """{ "cloudaicompanionProject": "proj-123" }"""),
			"https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuota" => StubHandler.Json(HttpStatusCode.OK, GeminiQuotaBody),
			_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")
		});
		var provider = new GeminiCliProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Gemini", ProviderId = GeminiCliProvider.ProviderId };

		await WithEnvAsync("GEMINI_CONFIG_DIR", dir, async () =>
		{
			var first = await provider.FetchUsageAsync(connection, CancellationToken.None);
			var second = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(first.Succeeded, Is.True, first.FailureDetail);
			Assert.That(second.Succeeded, Is.True, second.FailureDetail);
		});

		var tokenRequests = handler.Requests.Where(request => request.RequestUri!.Host == "oauth2.googleapis.com").ToList();
		Assert.That(tokenRequests, Has.Count.EqualTo(1), "the refreshed token is cached in memory for its lifetime");
		var tokenBody = handler.RequestBodies[0];
		Assert.That(tokenBody, Does.Contain("grant_type=refresh_token"));
		Assert.That(tokenBody, Does.Contain("refresh_token=gem-refresh"));
		Assert.That(handler.Requests.Where(request => request.RequestUri!.Host == "cloudcode-pa.googleapis.com").ToList(), Has.Count.EqualTo(3), "loadCodeAssist runs once, retrieveUserQuota twice");
		Assert.That(handler.Requests.Where(request => request.RequestUri!.Host == "cloudcode-pa.googleapis.com").All(request => request.Headers.Authorization?.ToString() == "Bearer fresh-token"), Is.True);
		Assert.That(await File.ReadAllTextAsync(path), Is.EqualTo(original), "the credential file is read only");
	}

	[Test]
	public async Task Gemini_cli_reports_sign_in_required_when_credentials_are_missing_or_refresh_is_rejected()
	{
		var handler = new StubHandler(request => request.RequestUri!.Host == "oauth2.googleapis.com"
			? StubHandler.Json(HttpStatusCode.BadRequest, """{ "error": "invalid_grant" }""")
			: StubHandler.Json(HttpStatusCode.OK, "{}"));
		var provider = new GeminiCliProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Gemini", ProviderId = GeminiCliProvider.ProviderId };

		await WithEnvAsync("GEMINI_CONFIG_DIR", TempDir(), async () =>
		{
			var missing = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(missing.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(missing.FailureDetail, Is.EqualTo("gemini-cli-sign-in-required"));
		});

		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, "oauth_creds.json"), $$"""
			{"access_token":"old","refresh_token":"bad-refresh","expiry_date":{{_now.AddMinutes(-10).ToUnixTimeMilliseconds()}}}
			""");
		await WithEnvAsync("GEMINI_CONFIG_DIR", dir, async () =>
		{
			var rejected = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(rejected.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(rejected.FailureDetail, Is.EqualTo("gemini-cli-sign-in-required"));
		});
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
	public async Task Claude_code_and_gemini_cli_treat_a_403_from_the_token_endpoint_as_sign_in_required()
	{
		var claudeDir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(claudeDir, ".credentials.json"), $$"""
			{ "claudeAiOauth": { "accessToken": "", "refreshToken": "refresh", "refreshTokenExpiresAt": {{_now.AddDays(10).ToUnixTimeMilliseconds()}} } }
			""");
		var claudeHandler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.Forbidden, "{}"));
		var claude = new ClaudeCodeProvider(new FixedHttpClientFactory(claudeHandler), new ManualTimeProvider(_now));
		await WithEnvAsync("CLAUDE_CONFIG_DIR", claudeDir, async () =>
		{
			var result = await claude.FetchUsageAsync(new ProviderConnection { Id = Guid.NewGuid(), Name = "Claude", ProviderId = ClaudeCodeProvider.ProviderId }, CancellationToken.None);
			Assert.That(result.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(result.FailureDetail, Is.EqualTo("claude-code-sign-in-required"));
		});

		var geminiDir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(geminiDir, "oauth_creds.json"), $$"""
			{ "access_token": "old", "refresh_token": "refresh", "expiry_date": {{_now.AddMinutes(-10).ToUnixTimeMilliseconds()}} }
			""");
		var geminiHandler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.Forbidden, "{}"));
		var gemini = new GeminiCliProvider(new FixedHttpClientFactory(geminiHandler), new ManualTimeProvider(_now));
		await WithEnvAsync("GEMINI_CONFIG_DIR", geminiDir, async () =>
		{
			var result = await gemini.FetchUsageAsync(new ProviderConnection { Id = Guid.NewGuid(), Name = "Gemini", ProviderId = GeminiCliProvider.ProviderId }, CancellationToken.None);
			Assert.That(result.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(result.FailureDetail, Is.EqualTo("gemini-cli-sign-in-required"));
		});
	}

	[Test]
	public async Task Gemini_cli_keeps_projects_separate_per_credential_and_keeps_a_transient_project_failure()
	{
		var dirA = TempDir();
		var dirB = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dirA, "oauth_creds.json"), $$"""
			{ "access_token": "token-a", "refresh_token": "refresh-a", "expiry_date": {{_now.AddHours(1).ToUnixTimeMilliseconds()}} }
			""");
		await File.WriteAllTextAsync(Path.Combine(dirB, "oauth_creds.json"), $$"""
			{ "access_token": "token-b", "refresh_token": "refresh-b", "expiry_date": {{_now.AddHours(1).ToUnixTimeMilliseconds()}} }
			""");
		var handler = new StubHandler(request => request.RequestUri!.AbsoluteUri switch
		{
			"https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist" => StubHandler.Json(
				HttpStatusCode.OK,
				request.Headers.Authorization?.Parameter == "token-a"
					? """{ "cloudaicompanionProject": "proj-a" }"""
					: """{ "cloudaicompanionProject": "proj-b" }"""),
			"https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuota" => StubHandler.Json(HttpStatusCode.OK, GeminiQuotaBody),
			_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")
		});
		var provider = new GeminiCliProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Gemini", ProviderId = GeminiCliProvider.ProviderId };

		await WithEnvAsync("GEMINI_CONFIG_DIR", dirA, async () =>
		{
			var first = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(first.Succeeded, Is.True, first.FailureDetail);
		});
		await WithEnvAsync("GEMINI_CONFIG_DIR", dirB, async () =>
		{
			var second = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(second.Succeeded, Is.True, second.FailureDetail);
		});

		Assert.That(handler.RequestBodies.Count(body => body.Contains("\"project\":\"proj-a\"", StringComparison.Ordinal)), Is.EqualTo(1));
		Assert.That(handler.RequestBodies.Count(body => body.Contains("\"project\":\"proj-b\"", StringComparison.Ordinal)), Is.EqualTo(1));

		// A transient loadCodeAssist failure that leaves quota unusable must surface as the original transient
		// failure (so the previous snapshot is kept stale) rather than an endpoint-changed error.
		var failingHandler = new StubHandler(request => request.RequestUri!.AbsoluteUri switch
		{
			"https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist" => StubHandler.Json(HttpStatusCode.ServiceUnavailable, "{}"),
			"https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuota" => StubHandler.Json(HttpStatusCode.NotFound, "{}"),
			_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")
		});
		var failing = new GeminiCliProvider(new FixedHttpClientFactory(failingHandler), new ManualTimeProvider(_now));
		await WithEnvAsync("GEMINI_CONFIG_DIR", dirA, async () =>
		{
			var result = await failing.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(result.Failure, Is.EqualTo(FailureCategory.ProviderError));
		});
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

	// ----- Session cookie helpers -----

	[Test]
	public void Session_cookie_normalizes_header_values_and_curl_pastes()
	{
		Assert.That(SessionCookie.TryNormalize("sessionKey=abc; other=1", out var plain), Is.True);
		Assert.That(plain, Is.EqualTo("sessionKey=abc; other=1"));

		Assert.That(SessionCookie.TryNormalize("Cookie: sessionKey=abc", out var prefixed), Is.True);
		Assert.That(prefixed, Is.EqualTo("sessionKey=abc"));

		Assert.That(SessionCookie.TryNormalize(
			"curl 'https://claude.ai/api/organizations' -H 'cookie: sessionKey=abc; foo=bar' -H 'accept: application/json'",
			out var curlCookie), Is.True);
		Assert.That(curlCookie, Is.EqualTo("sessionKey=abc; foo=bar"));

		Assert.That(SessionCookie.TryNormalize(
			"curl 'https://chatgpt.com/backend-api/wham/usage' -H 'authorization: Bearer secret-token' -H 'cookie: a=1; b=2'",
			out var mixed), Is.True);
		Assert.That(mixed, Is.EqualTo("a=1; b=2"), "only the cookie is kept from a cURL paste that also carries a bearer token");

		Assert.That(SessionCookie.TryNormalize("curl 'https://example.com' -H 'accept: application/json'", out _), Is.False);
		Assert.That(SessionCookie.TryNormalize("   ", out _), Is.False);
		Assert.That(SessionCookie.TryNormalize("a=1\r\nX-Evil: 1", out _), Is.False);
		Assert.That(SessionCookie.TryNormalize(new string('a', SessionCookie.MaxLength + 1), out _), Is.False);
	}

	// ----- Claude web session -----

	[Test]
	public async Task Claude_web_discovers_the_organization_and_reads_the_usage_endpoint_with_the_cookie()
	{
		var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
		{
			"/api/organizations" => StubHandler.Json(HttpStatusCode.OK, """
				[ { "uuid": "org-free", "capabilities": ["chat"] },
				  { "uuid": "org-pro", "capabilities": ["chat", "claude_pro"] },
				  { "uuid": "bad uuid!" } ]
				"""),
			"/api/organizations/org-pro/usage" => StubHandler.Json(HttpStatusCode.OK, ClaudeUsageBody),
			_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")
		});
		var provider = new ClaudeWebProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(ClaudeWebProvider.ProviderId, "sessionKey=abc; cf_clearance=xyz"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True, result.FailureDetail);
		Assert.That(result.Metrics, Has.Count.EqualTo(4));
		Assert.That(handler.Requests, Has.Count.EqualTo(2));
		Assert.Multiple(() =>
		{
			Assert.That(handler.Requests[0].RequestUri!.AbsoluteUri, Is.EqualTo("https://claude.ai/api/organizations"));
			Assert.That(handler.Requests[1].RequestUri!.AbsoluteUri, Is.EqualTo("https://claude.ai/api/organizations/org-pro/usage"));
			Assert.That(handler.Requests.All(request => request.Headers.GetValues("Cookie").Single() == "sessionKey=abc; cf_clearance=xyz"), Is.True);
			Assert.That(handler.Requests.All(request => request.Headers.GetValues("anthropic-client-platform").Single() == "web_claude_ai"), Is.True);
		});
	}

	[Test]
	public async Task Claude_web_reports_missing_session_required_and_missing_organization()
	{
		var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/api/organizations"
			? StubHandler.Json(HttpStatusCode.Unauthorized, "{}")
			: StubHandler.Json(HttpStatusCode.OK, ClaudeUsageBody));
		var provider = new ClaudeWebProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var missing = await provider.FetchUsageAsync(Fixtures.Keyed(ClaudeWebProvider.ProviderId, null), CancellationToken.None);
		Assert.That(missing.Failure, Is.EqualTo(FailureCategory.Configuration));
		Assert.That(missing.FailureDetail, Is.EqualTo("missing-session-cookie"));

		var unauthorized = await provider.FetchUsageAsync(Fixtures.Keyed(ClaudeWebProvider.ProviderId, "sessionKey=expired"), CancellationToken.None);
		Assert.That(unauthorized.Failure, Is.EqualTo(FailureCategory.Authentication));
		Assert.That(unauthorized.FailureDetail, Is.EqualTo("claude-web-session-required"));

		var emptyOrganizations = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, """[ { "name": "no uuid" } ]"""));
		var noOrg = await new ClaudeWebProvider(new FixedHttpClientFactory(emptyOrganizations), new ManualTimeProvider(_now))
			.FetchUsageAsync(Fixtures.Keyed(ClaudeWebProvider.ProviderId, "sessionKey=abc"), CancellationToken.None);
		Assert.That(noOrg.Failure, Is.EqualTo(FailureCategory.InvalidResponse));
		Assert.That(noOrg.FailureDetail, Is.EqualTo("missing-organization"));
	}

	[Test]
	public void Claude_web_organization_selection_prefers_a_plan_capability_and_falls_back_to_the_first_valid_uuid()
	{
		using var preferred = JsonDocument.Parse("""[ { "uuid": "free-1", "capabilities": ["chat"] }, { "uuid": "max-1", "capabilities": ["claude_max"] } ]""");
		Assert.That(ClaudeWebProvider.SelectOrganizationId(preferred.RootElement), Is.EqualTo("max-1"));

		using var fallback = JsonDocument.Parse("""[ { "uuid": "bad uuid" }, { "uuid": "first-valid", "capabilities": [] }, { "uuid": "second-valid" } ]""");
		Assert.That(ClaudeWebProvider.SelectOrganizationId(fallback.RootElement), Is.EqualTo("first-valid"));

		using var wrongShape = JsonDocument.Parse("""{ "uuid": "object-not-array" }""");
		Assert.That(ClaudeWebProvider.SelectOrganizationId(wrongShape.RootElement), Is.Null);
	}

	// ----- ChatGPT web session -----

	[Test]
	public async Task Chatgpt_web_reads_the_session_token_uses_the_jwt_account_and_parses_the_windows()
	{
		var token = Jwt(new { chatgpt_account_id = "acct-web" });
		var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
		{
			"/api/auth/session" => StubHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(new Dictionary<string, string> { ["accessToken"] = token })),
			"/backend-api/wham/usage" => StubHandler.Json(HttpStatusCode.OK, WhamBody(_now)),
			_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")
		});
		var provider = new ChatGptWebProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(ChatGptWebProvider.ProviderId, "session=abc"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True, result.FailureDetail);
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.That(metrics.Keys, Is.EquivalentTo(new List<string> { "five_hour", "weekly", "extra.spark.five_hour" }));
		Assert.That(metrics["five_hour"].PercentUsed, Is.EqualTo(4m));
		Assert.That(result.Inventory.Single().Label, Is.EqualTo("pro"));
		Assert.That(handler.Requests, Has.Count.EqualTo(2));
		Assert.Multiple(() =>
		{
			Assert.That(handler.Requests[0].RequestUri!.AbsoluteUri, Is.EqualTo("https://chatgpt.com/api/auth/session"));
			Assert.That(handler.Requests[1].RequestUri!.AbsoluteUri, Is.EqualTo("https://chatgpt.com/backend-api/wham/usage"));
			Assert.That(handler.Requests.All(request => request.Headers.GetValues("Cookie").Single() == "session=abc"), Is.True);
			Assert.That(handler.Requests[1].Headers.Authorization?.ToString(), Is.EqualTo("Bearer " + token));
			Assert.That(handler.Requests[1].Headers.GetValues("ChatGPT-Account-Id").Single(), Is.EqualTo("acct-web"));
		});
	}

	[Test]
	public async Task Chatgpt_web_falls_back_to_accounts_check_when_the_token_has_no_account_claim()
	{
		var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
		{
			"/api/auth/session" => StubHandler.Json(HttpStatusCode.OK, """{ "accessToken": "opaque-web-token" }"""),
			"/backend-api/accounts/check/v4-2023-04-27" => StubHandler.Json(HttpStatusCode.OK, """
				{ "accounts": {
				  "first": { "account": { "account_id": "acct-member", "account_user_role": "member" } },
				  "second": { "account": { "account_id": "acct-owner", "account_user_role": "account-owner" } }
				} }
				"""),
			"/backend-api/wham/usage" => StubHandler.Json(HttpStatusCode.OK, WhamBody(_now)),
			_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")
		});
		var provider = new ChatGptWebProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchUsageAsync(Fixtures.Keyed(ChatGptWebProvider.ProviderId, "session=abc"), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True, result.FailureDetail);
		Assert.That(handler.Requests, Has.Count.EqualTo(3));
		var usageRequest = handler.Requests.Single(request => request.RequestUri!.AbsolutePath == "/backend-api/wham/usage");
		Assert.That(usageRequest.Headers.GetValues("ChatGPT-Account-Id").Single(), Is.EqualTo("acct-owner"));
		Assert.That(usageRequest.Headers.Authorization?.ToString(), Is.EqualTo("Bearer opaque-web-token"));
	}

	[Test]
	public async Task Chatgpt_web_reports_expired_sessions_and_requires_a_cookie()
	{
		var emptySession = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, """{ "user": null }"""));
		var provider = new ChatGptWebProvider(new FixedHttpClientFactory(emptySession), new ManualTimeProvider(_now));
		var connection = Fixtures.Keyed(ChatGptWebProvider.ProviderId, "session=expired");

		var expired = await provider.FetchUsageAsync(connection, CancellationToken.None);
		Assert.That(expired.Failure, Is.EqualTo(FailureCategory.Authentication));
		Assert.That(expired.FailureDetail, Is.EqualTo("chatgpt-web-session-required"));
		Assert.That(emptySession.CallCount, Is.EqualTo(1));

		var missing = await provider.FetchUsageAsync(Fixtures.Keyed(ChatGptWebProvider.ProviderId, null), CancellationToken.None);
		Assert.That(missing.Failure, Is.EqualTo(FailureCategory.Configuration));
		Assert.That(missing.FailureDetail, Is.EqualTo("missing-session-cookie"));

		var rejectedHandler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/api/auth/session"
			? StubHandler.Json(HttpStatusCode.OK, """{ "accessToken": "opaque" }""")
			: StubHandler.Json(HttpStatusCode.Unauthorized, "{}"));
		var rejected = await new ChatGptWebProvider(new FixedHttpClientFactory(rejectedHandler), new ManualTimeProvider(_now))
			.FetchUsageAsync(connection, CancellationToken.None);
		Assert.That(rejected.Failure, Is.EqualTo(FailureCategory.Authentication));
		Assert.That(rejected.FailureDetail, Is.EqualTo("chatgpt-web-session-required"));
	}

	[Test]
	public void Chatgpt_web_account_selection_prefers_the_owner()
	{
		using var document = JsonDocument.Parse("""
			{ "accounts": {
			  "a": { "account": { "account_id": "member-id", "account_user_role": "member" } },
			  "b": { "account": { "account_id": "owner-id", "account_user_role": "account-owner" } }
			} }
			""");
		Assert.That(ChatGptWebProvider.SelectAccountId(document.RootElement), Is.EqualTo("owner-id"));

		using var none = JsonDocument.Parse("""{ "accounts": {} }""");
		Assert.That(ChatGptWebProvider.SelectAccountId(none.RootElement), Is.Null);
	}

	// ----- Static metric catalogue -----

	[Test]
	public void New_providers_declare_static_metrics_only_where_the_ids_are_fixed()
	{
		Assert.Multiple(() =>
		{
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(ClaudeCodeProvider.ProviderId, null)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "five_hour", "weekly" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(ClaudeWebProvider.ProviderId, "sessionKey=x")).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "five_hour", "weekly" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(CodexProvider.ProviderId, null)).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "five_hour", "weekly" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(ChatGptWebProvider.ProviderId, "session=x")).Select(metric => metric.Id),
				Is.EqualTo(new List<string> { "five_hour", "weekly" }));
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(GeminiCliProvider.ProviderId, null)), Is.Empty);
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
		var groupStep = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, ProviderGroups.ClaudeId));
		Assert.That(groupStep.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.SignInStep));
		return await SubmitAsync(flow, UsageConfigFlow.SignInStep, (ConnectionKeys.Provider, providerId));
	}

	[Test]
	public async Task Local_sign_in_provider_needs_no_key_field_and_validates_the_cli_sign_in()
	{
		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, ".credentials.json"), $$"""
			{ "claudeAiOauth": { "accessToken": "claude-access", "expiresAt": {{_now.AddHours(4).ToUnixTimeMilliseconds()}} } }
			""");
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, ClaudeUsageBody));
		var flow = CreateFlow(handler);

		var picker = await ChooseProviderAsync(flow, ClaudeCodeProvider.ProviderId);
		Assert.That(picker.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep));
		Assert.That(picker.NextStep.Fields.Select(field => field.Name), Is.EqualTo(new List<string> { "name", "consent" }), "a local sign-in provider asks for no secret, only explicit consent");
		Assert.That(picker.NextStep.Instructions, Is.Not.Null.And.Not.Empty);

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			var complete = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Claude Code"), ("consent", true));
			Assert.That(complete.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
			Assert.That(complete.Values![ConnectionKeys.Provider].Value, Is.EqualTo(ClaudeCodeProvider.ProviderId));
			Assert.That(complete.Values[ConnectionKeys.ProviderGroup].Value, Is.EqualTo(ProviderGroups.ClaudeId));
			Assert.That(complete.Values, Does.Not.ContainKey(ConnectionKeys.ApiKey));
			Assert.That(complete.Values[ConnectionKeys.RefreshSeconds].Value, Is.EqualTo("300"));
			Assert.That(handler.CallCount, Is.EqualTo(1));
		});
	}

	[Test]
	public async Task Local_sign_in_provider_that_is_not_signed_in_shows_an_error_and_saves_nothing()
	{
		var flow = CreateFlow(new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, "{}")));
		await ChooseProviderAsync(flow, ClaudeCodeProvider.ProviderId);

		await WithEnvAsync("CLAUDE_CONFIG_DIR", TempDir(), async () =>
		{
			var result = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Claude Code"), ("consent", true));
			Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
			Assert.That(LocalizedTexts.Resolve(result.ErrorMessage), Does.Contain("Could not read usage with the local sign-in"));
			Assert.That(LocalizedTexts.Resolve(result.ErrorMessage), Does.Contain("Sign-in failed"));
		});
	}

	[Test]
	public async Task Session_cookie_provider_accepts_a_curl_paste_and_saves_only_the_cookie_as_a_secret()
	{
		var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
		{
			"/api/organizations" => StubHandler.Json(HttpStatusCode.OK, """[ { "uuid": "org-1", "capabilities": ["chat"] } ]"""),
			"/api/organizations/org-1/usage" => StubHandler.Json(HttpStatusCode.OK, ClaudeUsageBody),
			_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")
		});
		var flow = CreateFlow(handler);
		var picker = await ChooseProviderAsync(flow, ClaudeWebProvider.ProviderId);
		var secretField = picker.NextStep!.Fields.Single(field => field.Name == ConnectionKeys.ApiKey);
		Assert.That(LocalizedTexts.Resolve(secretField.Label!), Is.EqualTo(LocalizedTexts.Resolve(Strings.Setup.SessionCookie.Label())));

		var complete = await SubmitAsync(
			flow,
			UsageConfigFlow.AccountStep,
			("name", "Claude web"),
			(ConnectionKeys.ApiKey, "curl 'https://claude.ai/api/organizations' -H 'cookie: sessionKey=abc; cf=1' -H 'accept: application/json'"),
			("consent", true));

		Assert.That(complete.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
		Assert.That(complete.Values![ConnectionKeys.ApiKey].IsSecret, Is.True);
		Assert.That(complete.Values[ConnectionKeys.ApiKey].Value, Is.EqualTo("sessionKey=abc; cf=1"));
		Assert.That(complete.Values.Values.Any(value => value.Value?.Contains("curl", StringComparison.OrdinalIgnoreCase) == true), Is.False, "the raw cURL paste is never stored");
		Assert.That(handler.CallCount, Is.EqualTo(2));
	}

	[Test]
	public async Task Session_cookie_provider_validates_required_invalid_rejected_and_masked_cookies()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.Unauthorized, "{}"));
		var flow = CreateFlow(handler);
		await ChooseProviderAsync(flow, ClaudeWebProvider.ProviderId);

		var missing = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Claude web"), (ConnectionKeys.ApiKey, "   "), ("consent", true));
		Assert.That(missing.FieldErrors, Does.ContainKey(ConnectionKeys.ApiKey));

		var invalid = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Claude web"), (ConnectionKeys.ApiKey, "a=1\r\nX-Evil: 1"), ("consent", true));
		Assert.That(invalid.FieldErrors, Does.ContainKey(ConnectionKeys.ApiKey));
		Assert.That(handler.CallCount, Is.EqualTo(0));

		var rejected = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Claude web"), (ConnectionKeys.ApiKey, "sessionKey=expired"), ("consent", true));
		Assert.That(rejected.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(LocalizedTexts.Resolve(rejected.FieldErrors![ConnectionKeys.ApiKey]), Does.Contain("rejected this session"));
		Assert.That(handler.CallCount, Is.EqualTo(1));

		var masked = await SubmitAsync(
			flow,
			UsageConfigFlow.AccountStep,
			("name", "Renamed"),
			(ConnectionKeys.ApiKey, "$masked"),
			("consent", true),
			(ConnectionKeys.RefreshSeconds, 120d));
		Assert.That(masked.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
		Assert.That(masked.Values, Does.Not.ContainKey(ConnectionKeys.ApiKey));
		Assert.That(handler.CallCount, Is.EqualTo(1), "an untouched masked cookie is not re-validated");
	}

	[Test]
	public async Task Reusing_a_local_or_session_sign_in_requires_explicit_consent_before_reading_anything()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, ClaudeUsageBody));
		var flow = CreateFlow(handler);
		var picker = await ChooseProviderAsync(flow, ClaudeCodeProvider.ProviderId);
		var consent = picker.NextStep!.Fields.Single(field => field.Name == "consent");
		Assert.That(LocalizedTexts.Resolve(consent.Label!), Is.EqualTo(LocalizedTexts.Resolve(Strings.Setup.Consent.Label())));
		Assert.That(LocalizedTexts.Resolve(picker.NextStep.Instructions!.First(instruction => LocalizedTexts.Resolve(instruction.Text).Contains("Why:", StringComparison.Ordinal)).Text), Does.Contain("own endpoint"));

		await WithEnvAsync("CLAUDE_CONFIG_DIR", TempDir(), async () =>
		{
			var withoutConsent = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Claude Code"));
			Assert.That(withoutConsent.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
			Assert.That(withoutConsent.FieldErrors, Does.ContainKey("consent"));
			Assert.That(handler.CallCount, Is.EqualTo(0), "nothing is read before the user confirms");
		});

		var webFlow = CreateFlow(handler);
		var webPicker = await ChooseProviderAsync(webFlow, ClaudeWebProvider.ProviderId);
		Assert.That(webPicker.NextStep!.Fields.Select(field => field.Name), Is.EquivalentTo(new[] { "name", ConnectionKeys.ApiKey, "consent" }));
		var webWithoutConsent = await SubmitAsync(webFlow, UsageConfigFlow.AccountStep, ("name", "Claude web"), (ConnectionKeys.ApiKey, "sessionKey=abc"));
		Assert.That(webWithoutConsent.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(webWithoutConsent.FieldErrors, Does.ContainKey("consent"));
		Assert.That(handler.CallCount, Is.EqualTo(0), "the cookie is not used before the user confirms");
	}

	private sealed class StubContext : IConfigFlowContext
	{
		public IOAuthSession OAuth => throw new NotSupportedException();

		public IHostHttp Http => DefaultHostHttp.Instance;
	}
}
