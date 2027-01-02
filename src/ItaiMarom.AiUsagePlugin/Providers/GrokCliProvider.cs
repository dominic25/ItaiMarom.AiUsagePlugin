using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ItaiMarom.AiUsagePlugin.Domain;
using MacroDeck.Localization;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Grok / SuperGrok plan usage, experimental local CLI provider: runs Grok Build CLI 2.x's own
/// read-only <c>grok usage --json</c> command and maps the supplied plan percentage, period, reset
/// time and plan. The Grok CLI owns its sign-in and any token refresh; the plugin never reads Grok
/// tokens or credential files, never calls a Grok/xAI endpoint itself, never logs CLI output and
/// never reads conversation logs.
/// </summary>
internal sealed class GrokCliProvider : IUsageProvider, IDisposable
{
	public const string ProviderId = "grok";

	private const string VersionArguments = "--version";

	private const string UsageSubcommand = "usage";

	private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(10);

	private static readonly TimeSpan UsageTimeout = TimeSpan.FromSeconds(30);

	private static readonly Regex VersionPattern = new(@"(\d+)\.(\d+)\.(\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private readonly TimeProvider _time;
	private readonly SemaphoreSlim _gate = new(1, 1);

	public GrokCliProvider(TimeProvider time)
	{
		_time = time;
	}

	public string Id => ProviderId;

	public void Dispose()
	{
		_gate.Dispose();
	}

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			var cli = FindCli();
			if (cli is null)
			{
				return ProviderUsageResult.Failed(FailureCategory.Configuration, "grok-cli-not-found");
			}

			var version = await RunInPrivateDirectoryAsync(
				cli,
				[VersionArguments],
				VersionTimeout,
				cancellationToken).ConfigureAwait(false);
			if (version is null)
			{
				return ProviderUsageResult.Failed(FailureCategory.Configuration, "working-directory-failed");
			}

			if (!version.Started)
			{
				return ProviderUsageResult.Failed(FailureCategory.Configuration, "grok-cli-not-found");
			}

			if (version.TimedOut)
			{
				return ProviderUsageResult.Failed(FailureCategory.Network, "grok-cli-timeout");
			}

			if (!IsSupportedVersion(version.StandardOutput + "\n" + version.StandardError))
			{
				return ProviderUsageResult.Failed(FailureCategory.Configuration, "grok-cli-version-unsupported");
			}

			var output = await RunInPrivateDirectoryAsync(
				cli,
				[UsageSubcommand, "--json"],
				UsageTimeout,
				cancellationToken).ConfigureAwait(false);
			if (output is null)
			{
				return ProviderUsageResult.Failed(FailureCategory.Configuration, "working-directory-failed");
			}

			if (!output.Started)
			{
				return ProviderUsageResult.Failed(FailureCategory.Configuration, "grok-cli-not-found");
			}

			if (output.TimedOut)
			{
				return ProviderUsageResult.Failed(FailureCategory.Network, "grok-cli-timeout");
			}

			if (output.ExitCode != 0)
			{
				return FailureForExit(output);
			}

			using var document = TryParseJson(output.StandardOutput);
			return document is null
				? ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "grok-usage-missing")
				: ParseUsage(document.RootElement, _time.GetUtcNow());
		}
		finally
		{
			_gate.Release();
		}
	}

	private static async Task<ProcessOutput?> RunInPrivateDirectoryAsync(
		string cli,
		IReadOnlyList<string> arguments,
		TimeSpan timeout,
		CancellationToken cancellationToken)
	{
		var workingDirectory = LocalSignIn.CreatePrivateWorkingDirectory();
		if (workingDirectory is null)
		{
			return null;
		}

		try
		{
			return await LocalSignIn.RunAsync(
				cli,
				arguments,
				environment: null,
				timeout,
				cancellationToken,
				workingDirectory: workingDirectory,
				closeStandardInput: true).ConfigureAwait(false);
		}
		finally
		{
			LocalSignIn.DeletePrivateWorkingDirectory(workingDirectory);
		}
	}

	internal static bool IsSupportedVersion(string text)
	{
		var match = VersionPattern.Match(text);
		return match.Success &&
			int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major) &&
			major >= 2;
	}

	private static ProviderUsageResult FailureForExit(ProcessOutput output)
	{
		var text = output.StandardOutput + "\n" + output.StandardError;
		if (IsSignInFailure(text))
		{
			return ProviderUsageResult.Failed(FailureCategory.Authentication, "grok-sign-in-required");
		}

		if (text.Contains("managed by your team", StringComparison.OrdinalIgnoreCase))
		{
			return ProviderUsageResult.Failed(FailureCategory.Configuration, "grok-usage-managed-by-team");
		}

		if (string.IsNullOrWhiteSpace(output.StandardOutput) && string.IsNullOrWhiteSpace(output.StandardError))
		{
			// Documented signed-out behavior: exit 1 with nothing on stdout (and often nothing on stderr).
			return ProviderUsageResult.Failed(FailureCategory.Authentication, "grok-sign-in-required");
		}

		return ProviderUsageResult.Failed(FailureCategory.ProviderError, "grok-cli-failed");
	}

	private static bool IsSignInFailure(string text)
	{
		return text.Contains("not logged in", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("not signed in", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("sign in", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("signin", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("log in", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("login", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("authenticate", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("authentication", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("401", StringComparison.Ordinal);
	}

	private static JsonDocument? TryParseJson(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}

		try
		{
			return JsonDocument.Parse(text);
		}
		catch (JsonException)
		{
		}

		var start = text.IndexOf('{');
		var end = text.LastIndexOf('}');
		if (start < 0 || end <= start)
		{
			return null;
		}

		try
		{
			return JsonDocument.Parse(text[start..(end + 1)]);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	internal static ProviderUsageResult ParseUsage(JsonElement root, DateTimeOffset now)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "grok-usage-missing");
		}

		var status = ReadString(root, "status");
		if (status is null)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "grok-usage-missing");
		}

		if (!string.Equals(status, "ok", StringComparison.Ordinal))
		{
			return status switch
			{
				"apiKey" => ProviderUsageResult.Failed(FailureCategory.Configuration, "grok-plan-required"),
				"managedByTeam" => ProviderUsageResult.Failed(FailureCategory.Configuration, "grok-usage-managed-by-team"),
				_ => ProviderUsageResult.Failed(FailureCategory.Configuration, "grok-usage-unavailable")
			};
		}

		if (!root.TryGetProperty("usedPercent", out var percentElement) ||
			ProviderHttp.ReadDecimal(percentElement) is not { } usedPercent ||
			usedPercent < 0m)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "grok-usage-missing");
		}

		var periodName = ReadString(root, "period")?.ToLowerInvariant();
		string id;
		string label;
		MetricPeriod period;
		if (periodName == "weekly")
		{
			id = "weekly";
			label = LocalizedTexts.Resolve(Strings.Providers.GrokCli.Weekly());
			period = MetricPeriod.Weekly;
		}
		else if (periodName == "monthly")
		{
			id = "monthly";
			label = LocalizedTexts.Resolve(Strings.Providers.GrokCli.Monthly());
			period = MetricPeriod.Monthly;
		}
		else
		{
			id = "usage";
			label = LocalizedTexts.Resolve(Strings.Providers.GrokCli.UsageLimit());
			period = MetricPeriod.None;
		}

		DateTimeOffset? resetsAt = null;
		if (root.TryGetProperty("resetsAt", out var resetElement) &&
			ProviderHttp.ReadTimestamp(resetElement) is { } reset &&
			reset > now.AddMinutes(-1))
		{
			resetsAt = reset;
		}

		var metrics = new List<MetricSnapshot>
		{
			new()
			{
				Id = id,
				Label = label,
				Unit = "%",
				PercentUsed = usedPercent,
				PercentIsSupplied = true,
				Direction = MetricDirection.Used,
				WindowLabel = label,
				Period = period,
				ResetsAt = resetsAt,
				Scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount()),
				LimitReached = usedPercent >= 100m
			}
		};

		var inventory = new List<InventoryItem>();
		if (ReadString(root, "plan") is { } plan)
		{
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.Plan()), plan));
		}

		return ProviderUsageResult.Success(metrics, inventory);
	}

	private static string? ReadString(JsonElement element, string property)
	{
		return element.TryGetProperty(property, out var value) &&
			value.ValueKind == JsonValueKind.String &&
			value.GetString()?.Trim() is { Length: > 0 } text
			? text
			: null;
	}

	private static string? FindCli()
	{
		if (LocalSignIn.Env("GROK_BIN") is { Length: > 0 } configured)
		{
			var path = LocalSignIn.ExpandHome(configured);
			return File.Exists(path) ? path : null;
		}

		var names = OperatingSystem.IsWindows() ? new[] { "grok.exe", "grok.cmd" } : ["grok"];
		var directories = new List<string>();
		if (LocalSignIn.Env("GROK_BIN_DIR") is { Length: > 0 } binDirectory)
		{
			directories.Add(LocalSignIn.ExpandHome(binDirectory));
		}

		var home = LocalSignIn.HomeDirectory();
		var grokHome = LocalSignIn.Env("GROK_HOME") is { Length: > 0 } configuredHome
			? LocalSignIn.ExpandHome(configuredHome)
			: home.Length > 0 ? Path.Combine(home, ".grok") : null;
		if (grokHome is not null)
		{
			directories.Add(Path.Combine(grokHome, "bin"));
		}

		if (home.Length > 0)
		{
			directories.Add(Path.Combine(home, ".local", "bin"));
		}

		foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			if (Path.IsPathRooted(entry))
			{
				directories.Add(entry.Trim());
			}
		}

		if (OperatingSystem.IsWindows())
		{
			directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
		}
		else
		{
			directories.Add("/opt/homebrew/bin");
			directories.Add("/usr/local/bin");
		}

		foreach (var directory in directories)
		{
			foreach (var name in names)
			{
				try
				{
					var candidate = Path.Combine(directory, name);
					if (File.Exists(candidate))
					{
						return candidate;
					}
				}
				catch (ArgumentException)
				{
				}
			}
		}

		return null;
	}
}
