using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using MacroDeck.Localization;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Codex / ChatGPT plan usage, experimental local CLI provider: asks the Codex CLI's documented
/// app-server JSON-RPC interface (<c>account/rateLimits/read</c>) for the plan's rate-limit windows.
/// The Codex CLI owns its sign-in and any token refresh; the plugin never reads <c>auth.json</c> or
/// OAuth tokens, never calls a ChatGPT endpoint itself, never logs CLI output and never reads
/// conversation logs.
/// </summary>
internal sealed class CodexCliProvider : IUsageProvider, IDisposable
{
	public const string ProviderId = "codex";

	private const long FiveHourMinutes = 300;

	private const long WeeklyMinutes = 10080;

	private const int MaxLineChars = 1024 * 1024;

	private const int MaxStderrChars = 64 * 1024;

	internal const string InitializedNotification = "{\"method\":\"initialized\",\"params\":{}}";

	internal const string RateLimitsRequest = "{\"method\":\"account/rateLimits/read\",\"id\":2}";

	private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(30);

	private readonly TimeProvider _time;
	private readonly SemaphoreSlim _gate = new(1, 1);

	public CodexCliProvider(TimeProvider time)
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
				return ProviderUsageResult.Failed(FailureCategory.Configuration, "codex-cli-not-found");
			}

			return await QueryAsync(cli, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_gate.Release();
		}
	}

	private static async Task<ProviderUsageResult> QueryAsync(
		string cli,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		var workingDirectory = LocalSignIn.CreatePrivateWorkingDirectory();
		if (workingDirectory is null)
		{
			return ProviderUsageResult.Failed(FailureCategory.Configuration, "working-directory-failed");
		}

		try
		{
			Process? process;
			try
			{
				var startInfo = new ProcessStartInfo
				{
					FileName = cli,
					WorkingDirectory = workingDirectory,
					RedirectStandardInput = true,
					RedirectStandardOutput = true,
					RedirectStandardError = true,
					UseShellExecute = false,
					CreateNoWindow = true
				};
				startInfo.ArgumentList.Add("app-server");
				process = Process.Start(startInfo);
				if (process is null)
				{
					return ProviderUsageResult.Failed(FailureCategory.Configuration, "codex-cli-not-found");
				}
			}
			catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
			{
				return ProviderUsageResult.Failed(FailureCategory.Configuration, "codex-cli-not-found");
			}

			using (process)
			{
				using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				timeoutSource.CancelAfter(ProcessTimeout);
				var token = timeoutSource.Token;
				var stderrTask = LocalSignIn.ReadBoundedAsync(process.StandardError, MaxStderrChars, token);
				try
				{
					await SendAsync(process.StandardInput, InitializeRequest(), token).ConfigureAwait(false);
					using var initialize = await ReadResponseAsync(process.StandardOutput, 1, token).ConfigureAwait(false);
					if (initialize is null)
					{
						return await NoResponseAsync(process, stderrTask).ConfigureAwait(false);
					}

					if (ReadError(initialize.RootElement) is { } initializeError)
					{
						return initializeError;
					}

					await SendAsync(process.StandardInput, InitializedNotification, token).ConfigureAwait(false);
					await SendAsync(process.StandardInput, RateLimitsRequest, token).ConfigureAwait(false);
					using var limits = await ReadResponseAsync(process.StandardOutput, 2, token).ConfigureAwait(false);
					if (limits is null)
					{
						return await NoResponseAsync(process, stderrTask).ConfigureAwait(false);
					}

					if (ReadError(limits.RootElement) is { } limitsError)
					{
						return limitsError;
					}

					if (!limits.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
					{
						return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "codex-usage-missing");
					}

					return ParseRateLimits(result, now);
				}
				catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
				{
					return ProviderUsageResult.Failed(FailureCategory.Network, "codex-cli-timeout");
				}
				catch (OperationCanceledException)
				{
					throw;
				}
				catch (InvalidDataException)
				{
					return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "codex-usage-missing");
				}
				catch (IOException)
				{
					return await NoResponseAsync(process, stderrTask).ConfigureAwait(false);
				}
				finally
				{
					LocalSignIn.Kill(process);
				}
			}
		}
		finally
		{
			LocalSignIn.DeletePrivateWorkingDirectory(workingDirectory);
		}
	}

	private static async Task<ProviderUsageResult> NoResponseAsync(
		Process process,
		Task<(string Text, bool Exceeded)> stderrTask)
	{
		LocalSignIn.Kill(process);
		string stderr;
		try
		{
			var result = await stderrTask.ConfigureAwait(false);
			stderr = result.Exceeded ? string.Empty : result.Text;
		}
		catch (OperationCanceledException)
		{
			stderr = string.Empty;
		}

		return IsSignInFailure(stderr)
			? ProviderUsageResult.Failed(FailureCategory.Authentication, "codex-sign-in-required")
			: ProviderUsageResult.Failed(FailureCategory.ProviderError, "codex-cli-failed");
	}

	private static ProviderUsageResult? ReadError(JsonElement root)
	{
		if (!root.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		var message = ReadString(error, "message") ?? string.Empty;
		if (IsSignInFailure(message))
		{
			return ProviderUsageResult.Failed(FailureCategory.Authentication, "codex-sign-in-required");
		}

		return IsRateLimited(message)
			? ProviderUsageResult.Failed(FailureCategory.RateLimited, "codex-rate-limited")
			: ProviderUsageResult.Failed(FailureCategory.ProviderError, "codex-cli-failed");
	}

	private static bool IsSignInFailure(string text)
	{
		return text.Contains("not logged in", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("sign in", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("signin", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("log in", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("login", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("authenticate", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("authentication", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("401", StringComparison.Ordinal);
	}

	private static bool IsRateLimited(string text)
	{
		return text.Contains("429", StringComparison.Ordinal) ||
			text.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("too many requests", StringComparison.OrdinalIgnoreCase);
	}

	private static async Task SendAsync(StreamWriter writer, string line, CancellationToken cancellationToken)
	{
		await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
		await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
	}

	private static async Task<JsonDocument?> ReadResponseAsync(
		StreamReader reader,
		int expectedId,
		CancellationToken cancellationToken)
	{
		for (var count = 0; count < 64; count++)
		{
			var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
			if (line is null)
			{
				return null;
			}

			if (line.Length > MaxLineChars)
			{
				throw new InvalidDataException();
			}

			if (string.IsNullOrWhiteSpace(line))
			{
				continue;
			}

			JsonDocument document;
			try
			{
				document = JsonDocument.Parse(line);
			}
			catch (JsonException)
			{
				throw new InvalidDataException();
			}

			var root = document.RootElement;
			if (root.ValueKind == JsonValueKind.Object &&
				!root.TryGetProperty("method", out _) &&
				root.TryGetProperty("id", out var idElement) &&
				idElement.ValueKind == JsonValueKind.Number &&
				idElement.TryGetInt32(out var id) &&
				id == expectedId)
			{
				return document;
			}

			document.Dispose();
		}

		throw new InvalidDataException();
	}

	internal static string InitializeRequest()
	{
		var version = typeof(CodexCliProvider).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
		return $"{{\"method\":\"initialize\",\"id\":1,\"params\":{{\"clientInfo\":{{\"name\":\"ai-usage-hub\",\"title\":\"AI Usage Hub\",\"version\":\"{version}\"}}}}}}";
	}

	internal static ProviderUsageResult ParseRateLimits(JsonElement result, DateTimeOffset now)
	{
		if (result.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "codex-usage-missing");
		}

		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		var metrics = new List<MetricSnapshot>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var inventory = new List<InventoryItem>();
		var plans = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		JsonElement? primary = null;
		string? primaryId = null;
		string? primarySourceKey = null;
		if (result.TryGetProperty("rateLimits", out var rateLimits) && rateLimits.ValueKind == JsonValueKind.Object)
		{
			primary = rateLimits;
			primaryId = ReadString(rateLimits, "limitId") ?? "codex";
		}

		var byId = result.TryGetProperty("rateLimitsByLimitId", out var byIdElement) && byIdElement.ValueKind == JsonValueKind.Object
			? byIdElement
			: (JsonElement?)null;
		if (primary is null && byId is not null)
		{
			foreach (var property in byId.Value.EnumerateObject())
			{
				if (property.Value.ValueKind != JsonValueKind.Object)
				{
					continue;
				}

				primary = property.Value;
				primaryId = ReadString(property.Value, "limitId") ?? property.Name;
				primarySourceKey = property.Name;
				break;
			}
		}

		if (primary is not null)
		{
			ParseBucket(metrics, seen, inventory, plans, primary.Value, string.Empty, null, now, scope);
		}

		if (byId is not null)
		{
			foreach (var property in byId.Value.EnumerateObject())
			{
				if (property.Value.ValueKind != JsonValueKind.Object)
				{
					continue;
				}

				if (string.Equals(property.Name, primarySourceKey, StringComparison.Ordinal))
				{
					continue;
				}

				var bucketId = ReadString(property.Value, "limitId") ?? property.Name;
				if (primarySourceKey is null && primary is not null &&
					(string.Equals(property.Name, primaryId, StringComparison.Ordinal) ||
					 string.Equals(bucketId, primaryId, StringComparison.Ordinal)))
				{
					continue;
				}

				var name = ReadString(property.Value, "limitName") ?? bucketId;
				ParseBucket(
					metrics,
					seen,
					inventory,
					plans,
					property.Value,
					"extra." + LocalSignIn.ModelSlug(name) + ".",
					name,
					now,
					scope);
			}
		}

		return metrics.Count == 0
			? ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "codex-usage-missing")
			: ProviderUsageResult.Success(metrics, inventory);
	}

	private static void ParseBucket(
		List<MetricSnapshot> metrics,
		HashSet<string> seen,
		List<InventoryItem> inventory,
		HashSet<string> plans,
		JsonElement bucket,
		string idPrefix,
		string? bucketName,
		DateTimeOffset now,
		string scope)
	{
		var plan = ReadString(bucket, "planType");
		if (plan is not null && plans.Add(plan))
		{
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.Plan()), plan));
		}

		var reached = ReadString(bucket, "rateLimitReachedType") is not null;
		AddWindow(metrics, seen, bucket, "primary", "primary", idPrefix, bucketName, reached, now, scope);
		AddWindow(metrics, seen, bucket, "secondary", "secondary", idPrefix, bucketName, reached, now, scope);
	}

	private static void AddWindow(
		List<MetricSnapshot> metrics,
		HashSet<string> seen,
		JsonElement bucket,
		string property,
		string slot,
		string idPrefix,
		string? bucketName,
		bool bucketReached,
		DateTimeOffset now,
		string scope)
	{
		if (!bucket.TryGetProperty(property, out var window) ||
			window.ValueKind != JsonValueKind.Object ||
			ReadPercent(window) is not { } percent ||
			percent < 0m)
		{
			return;
		}

		var minutes = ReadLong(window, "windowDurationMins");
		string suffix;
		string label;
		MetricPeriod period;
		if (minutes == FiveHourMinutes)
		{
			suffix = "five_hour";
			label = LocalizedTexts.Resolve(Strings.Providers.CodexCli.FiveHour());
			period = MetricPeriod.RollingFiveHours;
		}
		else if (minutes == WeeklyMinutes)
		{
			suffix = "weekly";
			label = LocalizedTexts.Resolve(Strings.Providers.CodexCli.Weekly());
			period = MetricPeriod.Weekly;
		}
		else if (minutes is > 0)
		{
			suffix = slot;
			label = LocalizedTexts.Resolve(Strings.Providers.CodexCli.WindowMinutes(
				LocalizedText.FromLiteral(minutes.Value.ToString(CultureInfo.InvariantCulture))));
			period = MetricPeriod.None;
		}
		else
		{
			suffix = slot;
			label = LocalizedTexts.Resolve(property == "primary"
				? Strings.Providers.CodexCli.PrimaryWindow()
				: Strings.Providers.CodexCli.SecondaryWindow());
			period = MetricPeriod.None;
		}

		if (bucketName is not null)
		{
			label = LocalizedTexts.Resolve(Strings.Providers.CodexCli.ExtraLimit(
				LocalizedText.FromLiteral(bucketName),
				LocalizedText.FromLiteral(label)));
		}

		var id = idPrefix + suffix;
		if (!seen.Add(id))
		{
			id = idPrefix + slot;
			if (!seen.Add(id))
			{
				return;
			}
		}

		DateTimeOffset? resetsAt = null;
		if (window.TryGetProperty("resetsAt", out var resetElement) &&
			ProviderHttp.ReadTimestamp(resetElement) is { } reset &&
			reset > now.AddMinutes(-1))
		{
			resetsAt = reset;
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
			Period = period,
			ResetsAt = resetsAt,
			Scope = scope,
			LimitReached = bucketReached || percent >= 100m
		});
	}

	private static decimal? ReadPercent(JsonElement window)
	{
		if (window.TryGetProperty("usedPercent", out var element) && ProviderHttp.ReadDecimal(element) is { } percent)
		{
			return percent;
		}

		return window.TryGetProperty("used_percent", out var legacy) ? ProviderHttp.ReadDecimal(legacy) : null;
	}

	private static long? ReadLong(JsonElement element, string property)
	{
		return element.TryGetProperty(property, out var value) ? ProviderHttp.ReadLong(value) : null;
	}

	private static string? ReadString(JsonElement element, string property)
	{
		return element.TryGetProperty(property, out var value) &&
			value.ValueKind == JsonValueKind.String &&
			value.GetString() is { Length: > 0 } text &&
			!string.IsNullOrWhiteSpace(text)
			? text
			: null;
	}

	private static string? FindCli()
	{
		if (LocalSignIn.Env("CODEX_BIN") is { Length: > 0 } configured)
		{
			var path = LocalSignIn.ExpandHome(configured);
			return File.Exists(path) ? path : null;
		}

		var names = OperatingSystem.IsWindows() ? new[] { "codex.exe", "codex.cmd" } : ["codex"];
		var directories = new List<string>();
		if (LocalSignIn.Env("CODEX_INSTALL_DIR") is { Length: > 0 } installDirectory)
		{
			directories.Add(LocalSignIn.ExpandHome(installDirectory));
		}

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
			directories.Add(Path.Combine(home, ".codex", "bin"));
		}

		if (OperatingSystem.IsWindows())
		{
			directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
			directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenAI", "Codex", "bin"));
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
