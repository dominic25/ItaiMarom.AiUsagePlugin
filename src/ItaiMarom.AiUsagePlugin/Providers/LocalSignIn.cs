using System.Diagnostics;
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

	/// <summary>Reads a small JSON credential/state file written by a provider's own CLI.</summary>
	public static async Task<JsonDocument?> ReadJsonFileAsync(string path, CancellationToken cancellationToken)
	{
		try
		{
			var info = new FileInfo(path);
			if (!info.Exists || info.Length <= 0 || info.Length > MaxCredentialFileBytes)
			{
				return null;
			}

			await using var stream = new FileStream(
				path,
				FileMode.Open,
				FileAccess.Read,
				FileShare.ReadWrite | FileShare.Delete,
				4096,
				FileOptions.Asynchronous | FileOptions.SequentialScan);
			using var buffer = new MemoryStream();
			await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
			if (buffer.Length > MaxCredentialFileBytes)
			{
				return null;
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
		CancellationToken cancellationToken)
	{
		Process? process;
		try
		{
			var startInfo = new ProcessStartInfo
			{
				FileName = fileName,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true
			};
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
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
		{
			return new ProcessOutput(false, false, -1, string.Empty, string.Empty);
		}

		using (process)
		{
			using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeoutSource.CancelAfter(timeout);
			var outputTask = process.StandardOutput.ReadToEndAsync(timeoutSource.Token);
			var errorTask = process.StandardError.ReadToEndAsync(timeoutSource.Token);
			try
			{
				await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				try
				{
					process.Kill(entireProcessTree: true);
				}
				catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
				{
				}

				if (cancellationToken.IsCancellationRequested)
				{
					throw;
				}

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
					Truncate(output),
					Truncate(error));
			}
			catch (OperationCanceledException)
			{
				return new ProcessOutput(true, true, -1, string.Empty, string.Empty);
			}
		}
	}

	private static string Truncate(string text)
	{
		const int limit = 1024 * 1024;
		return text.Length <= limit ? text : text[..limit];
	}
}
