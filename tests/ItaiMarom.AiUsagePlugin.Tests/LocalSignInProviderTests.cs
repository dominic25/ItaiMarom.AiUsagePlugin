using System.Net;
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

	private static string ClaudeCacheJson(DateTimeOffset fetchedAt, decimal fiveHour, decimal weekly)
	{
		var fiveHourReset = _now.AddHours(3).ToString("O");
		var weeklyReset = _now.AddDays(4).ToString("O");
		return $$"""
			{
			  "cachedUsageUtilization": {
			    "fetchedAtMs": {{fetchedAt.ToUnixTimeMilliseconds()}},
			    "utilization": {
			      "five_hour": { "utilization": {{fiveHour}}, "resets_at": "{{fiveHourReset}}" },
			      "seven_day": { "utilization": {{weekly}}, "resets_at": "{{weeklyReset}}" },
			      "limits": [
			        { "kind": "session", "group": "session", "percent": {{fiveHour}}, "resets_at": "{{fiveHourReset}}" },
			        { "kind": "weekly_all", "group": "weekly", "percent": {{weekly}}, "resets_at": "{{weeklyReset}}" }
			      ]
			    }
			  }
			}
			""";
	}

	private static string WriteScript(string directory, string baseName, string windowsContent, string unixContent)
	{
		if (OperatingSystem.IsWindows())
		{
			var path = Path.Combine(directory, baseName + ".cmd");
			File.WriteAllText(path, "@echo off\r\n" + windowsContent.Replace("\n", "\r\n") + "\r\n");
			return path;
		}

		var unixPath = Path.Combine(directory, baseName);
		File.WriteAllText(unixPath, "#!/bin/sh\n" + unixContent + "\n");
		File.SetUnixFileMode(
			unixPath,
			UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
			UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
			UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
		return unixPath;
	}

	// ----- Claude Code CLI cache -----

	[Test]
	public void Claude_cli_parses_scoped_limits_and_legacy_windows_from_the_utilization_payload()
	{
		using var document = JsonDocument.Parse("""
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
			""");
		var metrics = ClaudeCliProvider.ParseUtilization(document.RootElement).ToDictionary(metric => metric.Id);

		Assert.Multiple(() =>
		{
			Assert.That(metrics.Keys, Is.EquivalentTo(new List<string> { "five_hour", "weekly", "weekly.fable", "weekly.sonnet" }));
			Assert.That(metrics["five_hour"].PercentUsed, Is.EqualTo(66m), "the provider's limits array takes precedence over the legacy five_hour field");
			Assert.That(metrics["five_hour"].PercentIsSupplied, Is.True);
			Assert.That(metrics["five_hour"].Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.ClaudeCli.FiveHour())));
			Assert.That(metrics["five_hour"].Period, Is.EqualTo(MetricPeriod.RollingFiveHours));
			Assert.That(metrics["five_hour"].ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 12, 28, 15, 0, 0, TimeSpan.Zero)));
			Assert.That(metrics["weekly"].PercentUsed, Is.EqualTo(23m));
			Assert.That(metrics["weekly"].Period, Is.EqualTo(MetricPeriod.Weekly));
			Assert.That(metrics["weekly.fable"].PercentUsed, Is.EqualTo(29m));
			Assert.That(metrics["weekly.fable"].Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.ClaudeCli.WeeklyModelLimit(LocalizedText.FromLiteral("Fable")))));
			Assert.That(metrics["weekly.sonnet"].PercentUsed, Is.EqualTo(0m), "a supplied zero is kept");
			Assert.That(metrics["five_hour"].Direction, Is.EqualTo(MetricDirection.Used));
		});
	}

	[Test]
	public void Claude_cli_legacy_windows_work_without_a_limits_array_and_accept_precise_percentages()
	{
		using var legacy = JsonDocument.Parse("""
			{ "five_hour": { "utilization": 100, "resets_at": "2026-12-28T15:00:00Z" }, "seven_day": { "utilization": 42 } }
			""");
		var metrics = ClaudeCliProvider.ParseUtilization(legacy.RootElement).ToDictionary(metric => metric.Id);
		Assert.That(metrics["five_hour"].LimitReached, Is.True);
		Assert.That(metrics["weekly"].PercentUsed, Is.EqualTo(42m));
		Assert.That(metrics["weekly"].ResetsAt, Is.Null);

		using var precise = JsonDocument.Parse("""
			{ "limits": [ { "kind": "session", "percent_precise": 12.5, "resets_at": "2026-12-28T15:00:00Z" } ] }
			""");
		Assert.That(ClaudeCliProvider.ParseUtilization(precise.RootElement).Single().PercentUsed, Is.EqualTo(12.5m));
	}

	[Test]
	public async Task Claude_cli_reads_a_fresh_cache_without_running_the_cli()
	{
		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, ".claude.json"), ClaudeCacheJson(_now, 25m, 50m));
		var provider = new ClaudeCliProvider(new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Claude", ProviderId = ClaudeCliProvider.ProviderId };

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			var result = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(result.Succeeded, Is.True, result.FailureDetail);
			var metrics = result.Metrics.ToDictionary(metric => metric.Id);
			Assert.Multiple(() =>
			{
				Assert.That(metrics["five_hour"].PercentUsed, Is.EqualTo(25m));
				Assert.That(metrics["weekly"].PercentUsed, Is.EqualTo(50m));
				Assert.That(metrics["five_hour"].Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.ClaudeCli.FiveHour())));
			});
		});
	}

	[Test]
	public async Task Claude_cli_refreshes_a_stale_cache_with_the_provider_cli_command_and_rereads_it()
	{
		var dir = TempDir();
		var cachePath = Path.Combine(dir, ".claude.json");
		await File.WriteAllTextAsync(cachePath, ClaudeCacheJson(_now.AddMinutes(-10), 10m, 20m));
		var freshPath = Path.Combine(dir, "fresh.json");
		await File.WriteAllTextAsync(freshPath, ClaudeCacheJson(_now, 66m, 23m));
		var argsPath = Path.Combine(dir, "args.txt");
		var script = WriteScript(
			dir,
			"claude",
			$"echo %* > \"{argsPath}\"\ncopy /Y \"{freshPath}\" \"%CLAUDE_CONFIG_DIR%\\.claude.json\" >nul",
			$"printf '%s\\n' \"$*\" > '{argsPath}'\ncp '{freshPath}' \"$CLAUDE_CONFIG_DIR/.claude.json\"");
		var provider = new ClaudeCliProvider(new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Claude", ProviderId = ClaudeCliProvider.ProviderId };

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			await WithEnvAsync("CLAUDE_BIN", script, async () =>
			{
				var result = await provider.FetchUsageAsync(connection, CancellationToken.None);
				Assert.That(result.Succeeded, Is.True, result.FailureDetail);
				var metrics = result.Metrics.ToDictionary(metric => metric.Id);
				Assert.That(metrics["five_hour"].PercentUsed, Is.EqualTo(66m));
				Assert.That(metrics["weekly"].PercentUsed, Is.EqualTo(23m));
			});
		});

		Assert.That(await File.ReadAllTextAsync(argsPath), Does.Contain("/usage"));
		Assert.That(await File.ReadAllTextAsync(argsPath), Does.Contain("--no-session-persistence"));
	}

	[Test]
	public async Task Claude_cli_reports_missing_cli_and_sign_in_required_without_logging_cli_output()
	{
		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, ".claude.json"), ClaudeCacheJson(_now.AddMinutes(-10), 10m, 20m));
		var provider = new ClaudeCliProvider(new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Claude", ProviderId = ClaudeCliProvider.ProviderId };

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			await WithEnvAsync("CLAUDE_BIN", Path.Combine(dir, "missing-claude"), async () =>
			{
				var missing = await provider.FetchUsageAsync(connection, CancellationToken.None);
				Assert.That(missing.Succeeded, Is.False);
				Assert.That(missing.Failure, Is.EqualTo(FailureCategory.Configuration));
				Assert.That(missing.FailureDetail, Is.EqualTo("claude-cli-not-found"));
			});

			var script = WriteScript(dir, "signed-out", "echo not logged in\nexit /b 1", "echo not logged in\nexit 1");
			await WithEnvAsync("CLAUDE_BIN", script, async () =>
			{
				var rejected = await provider.FetchUsageAsync(connection, CancellationToken.None);
				Assert.That(rejected.Succeeded, Is.False);
				Assert.That(rejected.Failure, Is.EqualTo(FailureCategory.Authentication));
				Assert.That(rejected.FailureDetail, Is.EqualTo("claude-code-sign-in-required"));
				Assert.That(rejected.FailureDetail, Does.Not.Contain("not logged in"));
			});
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
			Assert.That(MetricCatalogue.Static(Fixtures.Keyed(ClaudeCliProvider.ProviderId, null)).Select(metric => metric.Id),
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
		var groupStep = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, ProviderGroups.ClaudeId));
		Assert.That(groupStep.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.SignInStep));
		return await SubmitAsync(flow, UsageConfigFlow.SignInStep, (ConnectionKeys.Provider, providerId));
	}

	[Test]
	public async Task Local_cli_provider_needs_no_key_field_and_validates_from_the_usage_cache()
	{
		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, ".claude.json"), ClaudeCacheJson(_now, 25m, 50m));
		var flow = CreateFlow(new StubHandler(_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")));

		var picker = await ChooseProviderAsync(flow, ClaudeCliProvider.ProviderId);
		Assert.That(picker.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep));
		Assert.That(picker.NextStep.Fields.Select(field => field.Name), Is.EqualTo(new List<string> { "name", "consent" }), "a local CLI provider asks for no secret, only explicit consent");
		Assert.That(picker.NextStep.Instructions, Is.Not.Null.And.Not.Empty);

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			var complete = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Claude CLI"), ("consent", true));
			Assert.That(complete.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
			Assert.That(complete.Values![ConnectionKeys.Provider].Value, Is.EqualTo(ClaudeCliProvider.ProviderId));
			Assert.That(complete.Values[ConnectionKeys.ProviderGroup].Value, Is.EqualTo(ProviderGroups.ClaudeId));
			Assert.That(complete.Values, Does.Not.ContainKey(ConnectionKeys.ApiKey));
			Assert.That(complete.Values[ConnectionKeys.RefreshSeconds].Value, Is.EqualTo("300"));
		});
	}

	[Test]
	public async Task Local_cli_provider_that_cannot_read_usage_shows_an_error_and_saves_nothing()
	{
		var dir = TempDir();
		var flow = CreateFlow(new StubHandler(_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")));
		await ChooseProviderAsync(flow, ClaudeCliProvider.ProviderId);

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			await WithEnvAsync("CLAUDE_BIN", Path.Combine(dir, "missing-claude"), async () =>
			{
				var result = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Claude CLI"), ("consent", true));
				Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
				Assert.That(LocalizedTexts.Resolve(result.ErrorMessage), Does.Contain("Could not read usage with the local CLI"));
			});
		});
	}

	[Test]
	public async Task Reusing_a_local_cli_provider_requires_explicit_consent_before_reading_anything()
	{
		var dir = TempDir();
		await File.WriteAllTextAsync(Path.Combine(dir, ".claude.json"), ClaudeCacheJson(_now, 25m, 50m));
		var flow = CreateFlow(new StubHandler(_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")));
		var picker = await ChooseProviderAsync(flow, ClaudeCliProvider.ProviderId);
		var consent = picker.NextStep!.Fields.Single(field => field.Name == "consent");
		Assert.That(LocalizedTexts.Resolve(consent.Label!), Is.EqualTo(LocalizedTexts.Resolve(Strings.Setup.Consent.Label())));
		Assert.That(LocalizedTexts.Resolve(picker.NextStep.Instructions!.First(instruction => LocalizedTexts.Resolve(instruction.Text).Contains("Why:", StringComparison.Ordinal)).Text), Does.Contain("read-only usage"));

		await WithEnvAsync("CLAUDE_CONFIG_DIR", dir, async () =>
		{
			var withoutConsent = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Claude CLI"));
			Assert.That(withoutConsent.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
			Assert.That(withoutConsent.FieldErrors, Does.ContainKey("consent"));
		});
	}

	private sealed class StubContext : IConfigFlowContext
	{
		public IOAuthSession OAuth => throw new NotSupportedException();

		public IHostHttp Http => DefaultHostHttp.Instance;
	}
}
