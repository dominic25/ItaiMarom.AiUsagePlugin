using System.Globalization;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using MacroDeck.Localization;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Claude Code CLI, experimental local usage provider: reads the usage snapshot Claude Code caches in
/// its own config file (<c>cachedUsageUtilization</c> in <c>~/.claude.json</c> or
/// <c>$CLAUDE_CONFIG_DIR/.claude.json</c>) and, when that snapshot is stale, runs Claude Code's own
/// read-only <c>/usage</c> command to refresh the cache. It never reads or refreshes OAuth credentials,
/// never calls an Anthropic endpoint itself and never reads conversation logs.
/// </summary>
internal sealed class ClaudeCliProvider : IUsageProvider, IDisposable
{
	public const string ProviderId = "claude-code-cli";

	private const long MaxConfigBytes = 64L * 1024 * 1024;

	private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(5);

	private static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(60);

	private static readonly string[] _refreshArguments = ["-p", "/usage", "--no-session-persistence", "--output-format", "json"];

	private readonly TimeProvider _time;
	private readonly SemaphoreSlim _refreshGate = new(1, 1);

	public ClaudeCliProvider(TimeProvider time)
	{
		_time = time;
	}

	public string Id => ProviderId;

	public void Dispose()
	{
		_refreshGate.Dispose();
	}

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		var now = _time.GetUtcNow();
		var cache = await ReadCacheAsync(cancellationToken).ConfigureAwait(false);
		if (cache is not null && cache.Metrics.Count > 0 && IsFresh(cache.FetchedAt, now))
		{
			return ProviderUsageResult.Success(cache.Metrics);
		}

		await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			now = _time.GetUtcNow();
			cache = await ReadCacheAsync(cancellationToken).ConfigureAwait(false);
			if (cache is not null && cache.Metrics.Count > 0 && IsFresh(cache.FetchedAt, now))
			{
				return ProviderUsageResult.Success(cache.Metrics);
			}

			var previousFetchedAt = cache?.FetchedAt;
			var cli = FindCli();
			if (cli is null)
			{
				return ProviderUsageResult.Failed(FailureCategory.Configuration, "claude-cli-not-found");
			}

			var workingDirectory = LocalSignIn.CreatePrivateWorkingDirectory();
			if (workingDirectory is null)
			{
				return ProviderUsageResult.Failed(FailureCategory.Configuration, "working-directory-failed");
			}

			ProcessOutput output;
			try
			{
				output = await LocalSignIn.RunAsync(
					cli,
					_refreshArguments,
					environment: null,
					RefreshTimeout,
					cancellationToken,
					workingDirectory: workingDirectory,
					closeStandardInput: true).ConfigureAwait(false);
			}
			finally
			{
				LocalSignIn.DeletePrivateWorkingDirectory(workingDirectory);
			}

			if (!output.Started)
			{
				return ProviderUsageResult.Failed(FailureCategory.Configuration, "claude-cli-not-found");
			}

			if (output.TimedOut)
			{
				return ProviderUsageResult.Failed(FailureCategory.Network, "claude-cli-timeout");
			}

			if (output.ExitCode != 0)
			{
				return IsSignInFailure(output)
					? ProviderUsageResult.Failed(FailureCategory.Authentication, "claude-code-sign-in-required")
					: ProviderUsageResult.Failed(FailureCategory.ProviderError, "claude-cli-failed");
			}

			cache = await ReadCacheAsync(cancellationToken).ConfigureAwait(false);
			now = _time.GetUtcNow();
			if (cache is null || cache.Metrics.Count == 0)
			{
				return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "claude-usage-cache-missing");
			}

			if (previousFetchedAt is not null && cache.FetchedAt <= previousFetchedAt.Value)
			{
				return ProviderUsageResult.Failed(FailureCategory.ProviderError, "claude-usage-cache-not-updated");
			}

			return IsFresh(cache.FetchedAt, now)
				? ProviderUsageResult.Success(cache.Metrics)
				: ProviderUsageResult.Failed(FailureCategory.ProviderError, "claude-usage-cache-stale");
		}
		finally
		{
			_refreshGate.Release();
		}
	}

	private static bool IsFresh(DateTimeOffset fetchedAt, DateTimeOffset now)
	{
		var age = now - fetchedAt;
		return age >= TimeSpan.FromMinutes(-1) && age <= FreshFor;
	}

	private static string CachePath()
	{
		var configured = LocalSignIn.Env("CLAUDE_CONFIG_DIR");
		var directory = configured is { Length: > 0 }
			? LocalSignIn.ExpandHome(configured)
			: LocalSignIn.HomeDirectory();
		return Path.Combine(directory, ".claude.json");
	}

	private static async Task<UsageCache?> ReadCacheAsync(CancellationToken cancellationToken)
	{
		var path = CachePath();
		using var document = await LocalSignIn.ReadJsonFileAsync(path, MaxConfigBytes, cancellationToken).ConfigureAwait(false);
		if (document is null)
		{
			return null;
		}

		var root = document.RootElement;
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("cachedUsageUtilization", out var cached) ||
			cached.ValueKind != JsonValueKind.Object ||
			!cached.TryGetProperty("fetchedAtMs", out var fetchedElement) ||
			!fetchedElement.TryGetInt64(out var fetchedAtMs) ||
			!cached.TryGetProperty("utilization", out var utilization) ||
			utilization.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		DateTimeOffset fetchedAt;
		try
		{
			fetchedAt = DateTimeOffset.FromUnixTimeMilliseconds(fetchedAtMs);
		}
		catch (ArgumentOutOfRangeException)
		{
			return null;
		}

		return new UsageCache(fetchedAt, ParseUtilization(utilization));
	}

	internal static IReadOnlyList<MetricSnapshot> ParseUtilization(JsonElement utilization)
	{
		var metrics = new List<MetricSnapshot>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());

		if (utilization.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array)
		{
			foreach (var limit in limits.EnumerateArray())
			{
				if (limit.ValueKind != JsonValueKind.Object ||
					!limit.TryGetProperty("kind", out var kindElement) ||
					kindElement.ValueKind != JsonValueKind.String ||
					PercentOf(limit) is not { } percent ||
					percent < 0m)
				{
					continue;
				}

				var resetsAt = limit.TryGetProperty("resets_at", out var resetElement) ? ProviderHttp.ReadTimestamp(resetElement) : null;
				var kind = kindElement.GetString();
				if (kind == "session")
				{
					AddPercent(metrics, seen, "five_hour", LocalizedTexts.Resolve(Strings.Providers.ClaudeCli.FiveHour()), percent, resetsAt, scope);
				}
				else if (kind == "weekly_all")
				{
					AddPercent(metrics, seen, "weekly", LocalizedTexts.Resolve(Strings.Providers.ClaudeCli.Weekly()), percent, resetsAt, scope);
				}
				else if (kind == "weekly_scoped" && ScopedLimit(limit) is { } scoped)
				{
					AddPercent(
						metrics,
						seen,
						"weekly." + LocalSignIn.ModelSlug(scoped.IdSource),
						LocalizedTexts.Resolve(Strings.Providers.ClaudeCli.WeeklyModelLimit(LocalizedText.FromLiteral(scoped.Name))),
						percent,
						resetsAt,
						scope);
				}
			}
		}

		AddTopLevel(metrics, seen, utilization, "five_hour", "five_hour", LocalizedTexts.Resolve(Strings.Providers.ClaudeCli.FiveHour()), scope);
		AddTopLevel(metrics, seen, utilization, "seven_day", "weekly", LocalizedTexts.Resolve(Strings.Providers.ClaudeCli.Weekly()), scope);
		AddTopLevel(
			metrics,
			seen,
			utilization,
			"seven_day_opus",
			"weekly.opus",
			LocalizedTexts.Resolve(Strings.Providers.ClaudeCli.WeeklyModelLimit(LocalizedText.FromLiteral("Opus"))),
			scope);
		AddTopLevel(
			metrics,
			seen,
			utilization,
			"seven_day_sonnet",
			"weekly.sonnet",
			LocalizedTexts.Resolve(Strings.Providers.ClaudeCli.WeeklyModelLimit(LocalizedText.FromLiteral("Sonnet"))),
			scope);
		return metrics;
	}

	private static decimal? PercentOf(JsonElement limit)
	{
		if (limit.TryGetProperty("percent", out var percent) && ProviderHttp.ReadDecimal(percent) is { } value)
		{
			return value;
		}

		return limit.TryGetProperty("percent_precise", out var precise) ? ProviderHttp.ReadDecimal(precise) : null;
	}

	private static void AddTopLevel(
		List<MetricSnapshot> metrics,
		HashSet<string> seen,
		JsonElement root,
		string property,
		string id,
		string label,
		string scope)
	{
		if (!root.TryGetProperty(property, out var window) ||
			window.ValueKind != JsonValueKind.Object ||
			!window.TryGetProperty("utilization", out var utilizationElement) ||
			ProviderHttp.ReadDecimal(utilizationElement) is not { } utilization ||
			utilization < 0m)
		{
			return;
		}

		var resetsAt = window.TryGetProperty("resets_at", out var resetElement) ? ProviderHttp.ReadTimestamp(resetElement) : null;
		AddPercent(metrics, seen, id, label, utilization, resetsAt, scope);
	}

	private static void AddPercent(
		List<MetricSnapshot> metrics,
		HashSet<string> seen,
		string id,
		string label,
		decimal percent,
		DateTimeOffset? resetsAt,
		string scope)
	{
		if (!seen.Add(id))
		{
			return;
		}

		metrics.Add(new MetricSnapshot
		{
			Id = id,
			Label = label,
			Unit = "%",
			PercentUsed = percent,
			PercentIsSupplied = true,
			Direction = MetricDirection.Used,
			WindowLabel = label,
			Period = id == "five_hour"
				? MetricPeriod.RollingFiveHours
				: id.StartsWith("weekly", StringComparison.Ordinal) ? MetricPeriod.Weekly : MetricPeriod.None,
			ResetsAt = resetsAt,
			Scope = scope,
			LimitReached = percent >= 100m
		});
	}

	private static (string Name, string IdSource)? ScopedLimit(JsonElement limit)
	{
		if (!limit.TryGetProperty("scope", out var scope) || scope.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		string? modelId = null;
		string? displayName = null;
		if (scope.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.Object)
		{
			modelId = ReadString(model, "id");
			displayName = ReadString(model, "display_name");
		}

		var surface = ReadString(scope, "surface");
		var name = displayName ?? surface;
		return name is null ? null : (name, modelId ?? name);
	}

	private static string? ReadString(JsonElement element, string property)
	{
		return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;
	}

	private static bool IsSignInFailure(ProcessOutput output)
	{
		var text = output.StandardOutput + "\n" + output.StandardError;
		return text.Contains("not logged in", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("sign in", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("login", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("authenticate", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("401", StringComparison.Ordinal);
	}

	private static string? FindCli()
	{
		if (LocalSignIn.Env("CLAUDE_BIN") is { Length: > 0 } configured)
		{
			var path = LocalSignIn.ExpandHome(configured);
			return File.Exists(path) ? path : null;
		}

		var names = OperatingSystem.IsWindows() ? new[] { "claude.exe", "claude.cmd" } : ["claude"];
		var directories = new List<string>();
		foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			if (Path.IsPathRooted(entry))
			{
				directories.Add(entry.Trim());
			}
		}

		var home = LocalSignIn.HomeDirectory();
		if (home.Length > 0)
		{
			directories.Add(Path.Combine(home, ".local", "bin"));
			directories.Add(Path.Combine(home, ".claude", "local"));
		}

		if (OperatingSystem.IsWindows())
		{
			directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
			directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "claude"));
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
				var candidate = Path.Combine(directory, name);
				if (File.Exists(candidate))
				{
					return candidate;
				}
			}
		}

		foreach (var root in DesktopRoots(home))
		{
			var found = FindInDesktop(root, names);
			if (found is not null)
			{
				return found;
			}
		}

		return FindInEditorExtensions(home, names[0]);
	}

	private static IEnumerable<string> DesktopRoots(string home)
	{
		if (OperatingSystem.IsWindows())
		{
			var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
			var storeData = Path.Combine(local, "Claude-Data");
			if (Directory.Exists(storeData))
			{
				IEnumerable<string> storeRoots;
				try
				{
					storeRoots = Directory.EnumerateDirectories(storeData, "claude_*").ToList();
				}
				catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
				{
					storeRoots = [];
				}

				foreach (var root in storeRoots)
				{
					yield return root;
				}
			}

			yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude");
			yield return Path.Combine(local, "Claude");
		}
		else if (OperatingSystem.IsMacOS())
		{
			yield return Path.Combine(home, "Library", "Application Support", "Claude");
		}
		else
		{
			var config = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);
			yield return Path.Combine(string.IsNullOrEmpty(config) ? Path.Combine(home, ".config") : config, "Claude");
		}
	}

	private static string? FindInDesktop(string root, IReadOnlyList<string> names)
	{
		var baseDirectory = Path.Combine(root, "claude-code");
		if (!Directory.Exists(baseDirectory))
		{
			return null;
		}

		try
		{
			var versions = Directory.EnumerateDirectories(baseDirectory)
				.OrderByDescending(directory => Version.TryParse(Path.GetFileName(directory), out var version) ? version : new Version(0, 0));
			foreach (var versionDirectory in versions)
			{
				foreach (var name in names)
				{
					var direct = Path.Combine(versionDirectory, name);
					if (File.Exists(direct))
					{
						return direct;
					}
				}

				foreach (var buildDirectory in Directory.EnumerateDirectories(versionDirectory))
				{
					foreach (var name in names)
					{
						var nested = Path.Combine(buildDirectory, name);
						if (File.Exists(nested))
						{
							return nested;
						}
					}
				}
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
		}

		return null;
	}

	private static string? FindInEditorExtensions(string home, string executableName)
	{
		foreach (var editor in new[] { ".vscode", ".vscode-insiders", ".cursor", ".windsurf", ".vscode-oss" })
		{
			var extensions = Path.Combine(home, editor, "extensions");
			if (!Directory.Exists(extensions))
			{
				continue;
			}

			try
			{
				var match = Directory.EnumerateDirectories(extensions, "anthropic.claude-code-*")
					.OrderByDescending(directory => ExtensionVersion(directory))
					.Select(directory => Path.Combine(directory, "resources", "native-binary", executableName))
					.FirstOrDefault(File.Exists);
				if (match is not null)
				{
					return match;
				}
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
			}
		}

		return null;
	}

	private static Version ExtensionVersion(string directory)
	{
		var name = Path.GetFileName(directory);
		const string prefix = "anthropic.claude-code-";
		if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
		{
			name = name[prefix.Length..];
		}

		var dash = name.IndexOf('-', StringComparison.Ordinal);
		return Version.TryParse(dash > 0 ? name[..dash] : name, out var version) ? version : new Version(0, 0);
	}

	private sealed record UsageCache(DateTimeOffset FetchedAt, IReadOnlyList<MetricSnapshot> Metrics);
}
