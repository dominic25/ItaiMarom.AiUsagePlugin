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
public sealed class GrokCliProviderTests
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

	private static string WriteGrokScript(
		string directory,
		string usageOutput,
		string version = "grok 2.0.25 (test) [unified]",
		int usageExitCode = 0)
	{
		var usageLine = string.IsNullOrEmpty(usageOutput) ? "echo." : "echo " + usageOutput;
		var windows = $$"""
			if "%1"=="--version" goto version
			if "%1"=="usage" goto usage
			exit /b 2
			:version
			echo %CD% > "%~dp0cwd.txt"
			echo {{version}}
			exit /b 0
			:usage
			echo %CD% > "%~dp0cwd.txt"
			{{usageLine}}
			exit /b {{usageExitCode}}
			""";
		var unix = $$"""
			case "$1" in
			  --version) pwd > "$(dirname "$0")/cwd.txt"; printf '%s\n' '{{version}}'; exit 0;;
			  usage) pwd > "$(dirname "$0")/cwd.txt"; printf '%s\n' '{{usageOutput}}'; exit {{usageExitCode}};;
			  *) exit 2;;
			esac
			""";
		return WriteScript(directory, "grok", windows, unix);
	}

	private static string WeeklyUsageJson(decimal usedPercent = 42.5m, string plan = "Premium")
	{
		var reset = _now.AddDays(5).ToString("O");
		return $$"""{"status":"ok","plan":"{{plan}}","period":"weekly","usedPercent":{{usedPercent.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"resetsAt":"{{reset}}","payAsYouGo":{"mode":"disabled"},"partialFailure":null}""";
	}

	[Test]
	public void Grok_cli_parses_weekly_usage_plan_and_reset()
	{
		using var document = JsonDocument.Parse("""
			{
			  "status": "ok",
			  "plan": "Premium",
			  "period": "weekly",
			  "usedPercent": 42.5,
			  "resetsAt": "2027-06-08T00:00:00Z",
			  "payAsYouGo": { "mode": "disabled" },
			  "partialFailure": null
			}
			""");
		var result = GrokCliProvider.ParseUsage(document.RootElement, _now);
		Assert.That(result.Succeeded, Is.True, result.FailureDetail);
		var metric = result.Metrics.Single();

		Assert.Multiple(() =>
		{
			Assert.That(metric.Id, Is.EqualTo("weekly"));
			Assert.That(metric.Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.GrokCli.Weekly())));
			Assert.That(metric.Unit, Is.EqualTo("%"));
			Assert.That(metric.PercentUsed, Is.EqualTo(42.5m));
			Assert.That(metric.PercentIsSupplied, Is.True);
			Assert.That(metric.Direction, Is.EqualTo(MetricDirection.Used));
			Assert.That(metric.Period, Is.EqualTo(MetricPeriod.Weekly));
			Assert.That(metric.ResetsAt, Is.EqualTo(new DateTimeOffset(2027, 6, 8, 0, 0, 0, TimeSpan.Zero)));
			Assert.That(metric.LimitReached, Is.False);
			Assert.That(metric.Scope, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount())));
			Assert.That(result.Inventory.Single().Kind, Is.EqualTo(LocalizedTexts.Resolve(Strings.Inventory.Plan())));
			Assert.That(result.Inventory.Single().Label, Is.EqualTo("Premium"));
		});
	}

	[Test]
	public void Grok_cli_parses_monthly_and_unknown_periods_and_requires_a_percentage()
	{
		using var monthly = JsonDocument.Parse("""{ "status": "ok", "period": "monthly", "usedPercent": 100 }""");
		var monthlyResult = GrokCliProvider.ParseUsage(monthly.RootElement, _now);
		Assert.That(monthlyResult.Succeeded, Is.True);
		Assert.Multiple(() =>
		{
			Assert.That(monthlyResult.Metrics.Single().Id, Is.EqualTo("monthly"));
			Assert.That(monthlyResult.Metrics.Single().Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.GrokCli.Monthly())));
			Assert.That(monthlyResult.Metrics.Single().Period, Is.EqualTo(MetricPeriod.Monthly));
			Assert.That(monthlyResult.Metrics.Single().LimitReached, Is.True);
			Assert.That(monthlyResult.Metrics.Single().ResetsAt, Is.Null);
		});

		using var unknown = JsonDocument.Parse("""{ "status": "ok", "period": "daily", "usedPercent": 12.5 }""");
		var unknownResult = GrokCliProvider.ParseUsage(unknown.RootElement, _now);
		Assert.That(unknownResult.Succeeded, Is.True);
		Assert.Multiple(() =>
		{
			Assert.That(unknownResult.Metrics.Single().Id, Is.EqualTo("usage"));
			Assert.That(unknownResult.Metrics.Single().Label, Is.EqualTo(LocalizedTexts.Resolve(Strings.Providers.GrokCli.UsageLimit())));
			Assert.That(unknownResult.Metrics.Single().Period, Is.EqualTo(MetricPeriod.None));
			Assert.That(unknownResult.Metrics.Single().PercentUsed, Is.EqualTo(12.5m));
		});

		using var missing = JsonDocument.Parse("""{ "status": "ok", "period": "weekly" }""");
		var missingResult = GrokCliProvider.ParseUsage(missing.RootElement, _now);
		Assert.That(missingResult.Succeeded, Is.False);
		Assert.That(missingResult.Failure, Is.EqualTo(FailureCategory.InvalidResponse));
		Assert.That(missingResult.FailureDetail, Is.EqualTo("grok-usage-missing"));

		using var negative = JsonDocument.Parse("""{ "status": "ok", "usedPercent": -1 }""");
		Assert.That(GrokCliProvider.ParseUsage(negative.RootElement, _now).Failure, Is.EqualTo(FailureCategory.InvalidResponse));

		using var noStatus = JsonDocument.Parse("""{ "usedPercent": 20 }""");
		Assert.That(GrokCliProvider.ParseUsage(noStatus.RootElement, _now).Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	[TestCase("""{ "status": "apiKey" }""", "grok-plan-required")]
	[TestCase("""{ "status": "managedByTeam" }""", "grok-usage-managed-by-team")]
	[TestCase("""{ "status": "noBillingData" }""", "grok-usage-unavailable")]
	[TestCase("""{ "status": "modelEndpoint" }""", "grok-usage-unavailable")]
	[TestCase("""{ "status": "selfMetered" }""", "grok-usage-unavailable")]
	public void Grok_cli_non_ok_statuses_never_become_zero_percent(string json, string detail)
	{
		using var document = JsonDocument.Parse(json);
		var result = GrokCliProvider.ParseUsage(document.RootElement, _now);
		Assert.That(result.Succeeded, Is.False);
		Assert.That(result.Failure, Is.EqualTo(FailureCategory.Configuration));
		Assert.That(result.FailureDetail, Is.EqualTo(detail));
		Assert.That(result.Metrics, Is.Empty);
	}

	[TestCase("grok 2.0.25 (build) [unified]", true)]
	[TestCase("grok 2.1.0", true)]
	[TestCase("grok 10.0.0", true)]
	[TestCase("grok 1.0.116 (build)", false)]
	[TestCase("not a version", false)]
	[TestCase("", false)]
	public void Grok_cli_only_accepts_build_cli_2_or_newer(string text, bool expected)
	{
		Assert.That(GrokCliProvider.IsSupportedVersion(text), Is.EqualTo(expected));
	}

	[Test]
	public async Task Grok_cli_runs_version_then_usage_json_and_parses_the_result()
	{
		var dir = TempDir();
		var script = WriteGrokScript(dir, WeeklyUsageJson());
		using var provider = new GrokCliProvider(new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Grok", ProviderId = GrokCliProvider.ProviderId };

		await WithEnvAsync("GROK_BIN", script, async () =>
		{
			var result = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(result.Succeeded, Is.True, result.FailureDetail);
			var metric = result.Metrics.Single();
			Assert.Multiple(() =>
			{
				Assert.That(metric.Id, Is.EqualTo("weekly"));
				Assert.That(metric.PercentUsed, Is.EqualTo(42.5m));
				Assert.That(metric.ResetsAt, Is.EqualTo(_now.AddDays(5)));
				Assert.That(result.Inventory.Single().Label, Is.EqualTo("Premium"));
			});
		});

		var recordedDirectory = (await File.ReadAllTextAsync(Path.Combine(dir, "cwd.txt"))).Trim();
		var sharedTemp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		Assert.That(
			Path.GetFullPath(recordedDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
			Is.Not.EqualTo(sharedTemp));
		Assert.That(Directory.Exists(recordedDirectory), Is.False);
	}

	[Test]
	public async Task Grok_cli_rejects_old_cli_and_reports_signed_out_and_missing_cli()
	{
		var dir = TempDir();
		using var provider = new GrokCliProvider(new ManualTimeProvider(_now));
		var connection = new ProviderConnection { Id = Guid.NewGuid(), Name = "Grok", ProviderId = GrokCliProvider.ProviderId };

		await WithEnvAsync("GROK_BIN", Path.Combine(dir, "missing-grok"), async () =>
		{
			var missing = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(missing.Succeeded, Is.False);
			Assert.That(missing.Failure, Is.EqualTo(FailureCategory.Configuration));
			Assert.That(missing.FailureDetail, Is.EqualTo("grok-cli-not-found"));
		});

		var oldScript = WriteGrokScript(dir, WeeklyUsageJson(), version: "grok 1.0.116 (legacy)");
		await WithEnvAsync("GROK_BIN", oldScript, async () =>
		{
			var old = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(old.Succeeded, Is.False);
			Assert.That(old.Failure, Is.EqualTo(FailureCategory.Configuration));
			Assert.That(old.FailureDetail, Is.EqualTo("grok-cli-version-unsupported"));
		});

		var signedOutScript = WriteGrokScript(dir, string.Empty, usageExitCode: 1);
		await WithEnvAsync("GROK_BIN", signedOutScript, async () =>
		{
			var signedOut = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(signedOut.Succeeded, Is.False);
			Assert.That(signedOut.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(signedOut.FailureDetail, Is.EqualTo("grok-sign-in-required"));
		});

		var stderrScript = WriteGrokScript(dir, "not signed in", usageExitCode: 1);
		await WithEnvAsync("GROK_BIN", stderrScript, async () =>
		{
			var rejected = await provider.FetchUsageAsync(connection, CancellationToken.None);
			Assert.That(rejected.Succeeded, Is.False);
			Assert.That(rejected.Failure, Is.EqualTo(FailureCategory.Authentication));
			Assert.That(rejected.FailureDetail, Is.EqualTo("grok-sign-in-required"));
		});
	}

	// ----- Static metric catalogue -----

	[Test]
	public void Grok_cli_declares_static_weekly_and_monthly_metrics()
	{
		Assert.That(MetricCatalogue.Static(Fixtures.Keyed(GrokCliProvider.ProviderId, null)).Select(metric => metric.Id),
			Is.EqualTo(new List<string> { "weekly", "monthly" }));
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

	[Test]
	public async Task Grok_cli_setup_offers_both_xai_methods_and_validates_through_the_cli()
	{
		var dir = TempDir();
		var script = WriteGrokScript(dir, WeeklyUsageJson());
		var flow = CreateFlow(new StubHandler(_ => StubHandler.Json(HttpStatusCode.NotFound, "{}")));

		var group = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, ProviderGroups.XaiId));
		Assert.That(group.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.SignInStep));
		var methods = group.NextStep.Fields.Single(field => field.Name == ConnectionKeys.Provider);
		Assert.That(methods.Options!.Select(option => option.Value), Is.EqualTo(new[] { XaiProvider.ProviderId, GrokCliProvider.ProviderId }));

		var picker = await SubmitAsync(flow, UsageConfigFlow.SignInStep, (ConnectionKeys.Provider, GrokCliProvider.ProviderId));
		Assert.That(picker.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep));
		Assert.That(picker.NextStep.Fields.Select(field => field.Name), Is.EqualTo(new List<string> { "name", "consent" }));
		Assert.That(picker.NextStep.Instructions!.Select(instruction => LocalizedTexts.Resolve(instruction.Text)), Has.Some.Contains("Why:"));
		Assert.That(picker.NextStep.Links!.Select(link => link.Url), Does.Contain(CommunityLinks.DiscordUrl));
		Assert.That(picker.NextStep.Links!.Select(link => link.Url), Does.Contain(CommunityLinks.ExperimentalIssueUrl));

		await WithEnvAsync("GROK_BIN", script, async () =>
		{
			var complete = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Grok CLI"), ("consent", true));
			Assert.That(complete.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
			Assert.That(complete.Values![ConnectionKeys.Provider].Value, Is.EqualTo(GrokCliProvider.ProviderId));
			Assert.That(complete.Values[ConnectionKeys.ProviderGroup].Value, Is.EqualTo(ProviderGroups.XaiId));
			Assert.That(complete.Values, Does.Not.ContainKey(ConnectionKeys.ApiKey));
			Assert.That(complete.Values[ConnectionKeys.RefreshSeconds].Value, Is.EqualTo("300"));
		});
	}

	private sealed class StubContext : IConfigFlowContext
	{
		public IOAuthSession OAuth => throw new NotSupportedException();

		public IHostHttp Http => DefaultHostHttp.Instance;
	}
}
