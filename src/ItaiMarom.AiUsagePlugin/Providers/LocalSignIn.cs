using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace ItaiMarom.AiUsagePlugin.Providers;

internal sealed record ProcessOutput(bool Started, bool TimedOut, int ExitCode, string StandardOutput, string StandardError);

/// <summary>
/// Read-only access to the login state and read-only usage commands of provider CLIs the user installed
/// and signed in themselves. The plugin never writes credential files, never logs their contents and
/// never reads conversation logs.
/// </summary>
internal static class LocalSignIn
{
	private const long MaxCredentialFileBytes = 512 * 1024;

	/// <summary>A lowercase, ASCII, hyphenated, bounded metric-id slug for provider-supplied names.</summary>
	internal static string ModelSlug(string text)
	{
		var builder = new StringBuilder(text.Length);
		foreach (var c in text.ToLowerInvariant())
		{
			if (char.IsLetterOrDigit(c) && c < 128)
			{
				builder.Append(c);
			}
			else if (builder.Length > 0 && builder[^1] != '-')
			{
				builder.Append('-');
			}
		}

		var result = builder.ToString().Trim('-');
		return result.Length == 0 ? "model" : result[..Math.Min(result.Length, 40)];
	}

	private const int MaxProcessOutputChars = 1024 * 1024;

	public static string HomeDirectory()
	{
		var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (!string.IsNullOrEmpty(home))
		{
			return home;
		}

		var env = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetEnvironmentVariable("USERPROFILE");
		return string.IsNullOrWhiteSpace(env) ? string.Empty : env;
	}

	public static string? Env(string name)
	{
		var value = Environment.GetEnvironmentVariable(name);
		return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
	}

	public static string ExpandHome(string path)
	{
		if (path == "~")
		{
			return HomeDirectory();
		}

		if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
		{
			return Path.Combine(HomeDirectory(), path[2..]);
		}

		return path;
	}

	/// <summary>
	/// Creates a unique, empty, owner-only working directory for one CLI run so a provider CLI never
	/// starts in the shared temp folder or in a user project.
	/// </summary>
	public static string? CreatePrivateWorkingDirectory()
	{
		string? path = null;
		try
		{
			path = Directory.CreateTempSubdirectory("ai-usage-hub-").FullName;
			if (!OperatingSystem.IsWindows())
			{
				File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			}

			return path;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
		{
			DeletePrivateWorkingDirectory(path);
			return null;
		}
	}

	public static void DeletePrivateWorkingDirectory(string? path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return;
		}

		try
		{
			Directory.Delete(path, recursive: true);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
		}
	}

	/// <summary>Reads a small JSON credential/state file written by a provider's own CLI.</summary>
	public static Task<JsonDocument?> ReadJsonFileAsync(string path, CancellationToken cancellationToken)
	{
		return ReadJsonFileAsync(path, MaxCredentialFileBytes, cancellationToken);
	}

	/// <summary>Reads a bounded JSON state file written by a provider's own CLI.</summary>
	public static async Task<JsonDocument?> ReadJsonFileAsync(string path, long maxBytes, CancellationToken cancellationToken)
	{
		var limit = Math.Clamp(maxBytes, 1L, 64L * 1024 * 1024);
		try
		{
			await using var stream = new FileStream(
				path,
				FileMode.Open,
				FileAccess.Read,
				FileShare.ReadWrite | FileShare.Delete,
				4096,
				FileOptions.Asynchronous | FileOptions.SequentialScan);
			if (!stream.CanSeek || stream.Length <= 0 || stream.Length > limit)
			{
				return null;
			}

			using var buffer = new MemoryStream();
			var chunk = new byte[16 * 1024];
			int read;
			while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
			{
				if (buffer.Length + read > limit)
				{
					return null;
				}

				buffer.Write(chunk, 0, read);
			}

			buffer.Position = 0;
			return await JsonDocument.ParseAsync(buffer, cancellationToken: cancellationToken).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
		{
			return null;
		}
	}

	/// <summary>Runs a local read-only helper command (for example a keychain read or a CLI usage command).</summary>
	public static async Task<ProcessOutput> RunAsync(
		string fileName,
		IReadOnlyList<string> arguments,
		IReadOnlyDictionary<string, string>? environment,
		TimeSpan timeout,
		CancellationToken cancellationToken,
		string? workingDirectory = null,
		bool closeStandardInput = false)
	{
		var resolved = ResolveExecutable(fileName);
		if (resolved is null)
		{
			return new ProcessOutput(false, false, -1, string.Empty, string.Empty);
		}

		Process? process;
		try
		{
			var startInfo = new ProcessStartInfo
			{
				FileName = resolved,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = closeStandardInput,
				UseShellExecute = false,
				CreateNoWindow = true
			};
			if (!string.IsNullOrEmpty(workingDirectory))
			{
				startInfo.WorkingDirectory = workingDirectory;
			}

			foreach (var argument in arguments)
			{
				startInfo.ArgumentList.Add(argument);
			}

			if (environment is not null)
			{
				foreach (var pair in environment)
				{
					startInfo.Environment[pair.Key] = pair.Value;
				}
			}

			process = Process.Start(startInfo);
			if (process is null)
			{
				return new ProcessOutput(false, false, -1, string.Empty, string.Empty);
			}

			if (closeStandardInput)
			{
				process.StandardInput.Close();
			}
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
		{
			return new ProcessOutput(false, false, -1, string.Empty, string.Empty);
		}

		using (process)
		{
			using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeoutSource.CancelAfter(timeout);
			var outputTask = ReadBoundedAsync(process.StandardOutput, MaxProcessOutputChars, timeoutSource.Token);
			var errorTask = ReadBoundedAsync(process.StandardError, MaxProcessOutputChars, timeoutSource.Token);
			var exitTask = process.WaitForExitAsync(timeoutSource.Token);
			try
			{
				var first = await Task.WhenAny(exitTask, outputTask, errorTask).ConfigureAwait(false);
				if ((first == outputTask && (await outputTask.ConfigureAwait(false)).Exceeded) ||
					(first == errorTask && (await errorTask.ConfigureAwait(false)).Exceeded))
				{
					Kill(process);
				}

				await exitTask.ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				Kill(process);

				if (cancellationToken.IsCancellationRequested)
				{
					await ObserveAsync(outputTask).ConfigureAwait(false);
					await ObserveAsync(errorTask).ConfigureAwait(false);
					throw;
				}

				await ObserveAsync(outputTask).ConfigureAwait(false);
				await ObserveAsync(errorTask).ConfigureAwait(false);
				return new ProcessOutput(true, true, -1, string.Empty, string.Empty);
			}

			try
			{
				var output = await outputTask.ConfigureAwait(false);
				var error = await errorTask.ConfigureAwait(false);
				return new ProcessOutput(
					true,
					false,
					process.ExitCode,
					output.Exceeded ? string.Empty : output.Text,
					error.Exceeded ? string.Empty : error.Text);
			}
			catch (OperationCanceledException)
			{
				return new ProcessOutput(true, true, -1, string.Empty, string.Empty);
			}
		}
	}

	internal static async Task<(string Text, bool Exceeded)> ReadBoundedAsync(TextReader reader, int maxChars, CancellationToken cancellationToken)
	{
		var builder = new StringBuilder();
		var buffer = new char[4096];
		var exceeded = false;
		while (true)
		{
			var read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
			if (read <= 0)
			{
				break;
			}

			if (builder.Length + read > maxChars)
			{
				var remaining = Math.Max(0, maxChars - builder.Length);
				if (remaining > 0)
				{
					builder.Append(buffer, 0, remaining);
				}

				exceeded = true;
				break;
			}

			builder.Append(buffer, 0, read);
		}

		return (builder.ToString(), exceeded);
	}

	private static async Task ObserveAsync(Task task)
	{
		try
		{
			await task.ConfigureAwait(false);
		}
		catch (Exception)
		{
		}
	}

	internal static void Kill(Process process)
	{
		try
		{
			process.Kill(entireProcessTree: true);
		}
		catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
		{
		}
	}

	/// <summary>
	/// Resolves a bare command name on PATH to an absolute file path so the process launcher never
	/// falls back to searching the current directory. Explicit paths are used as given.
	/// </summary>
	internal static string? ResolveExecutable(string fileName)
	{
		if (string.IsNullOrWhiteSpace(fileName))
		{
			return null;
		}

		if (Path.IsPathRooted(fileName) ||
			fileName.Contains(Path.DirectorySeparatorChar) ||
			fileName.Contains(Path.AltDirectorySeparatorChar))
		{
			return fileName;
		}

		var path = Environment.GetEnvironmentVariable("PATH");
		if (string.IsNullOrWhiteSpace(path))
		{
			return null;
		}

		foreach (var segment in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			try
			{
				var candidate = Path.Combine(segment.Trim(), fileName);
				if (File.Exists(candidate))
				{
					return candidate;
				}
			}
			catch (ArgumentException)
			{
			}
		}

		return null;
	}
}
