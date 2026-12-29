using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Antigravity CLI, experimental local sign-in provider: runs the read-only usage command of the Antigravity
/// CLI the user installed and signed in themselves (<c>agy --print /usage --output-format json</c>, with
/// <c>agy usage --json</c> as an alternate form) and maps each quota pool's provider-supplied remaining
/// fraction. No API key is needed and no credential is read or written by this plugin. The CLI output is a
/// provider command contract that may change between versions.
/// </summary>
internal sealed class AntigravityProvider : IUsageProvider
{
	public const string ProviderId = "antigravity";

	private static readonly string[][] _usageArguments =
	[
		["--print", "/usage", "--print-timeout", "20s", "--output-format", "json"],
		["usage", "--json"]
	];

	private static readonly TimeSpan _usageTimeout = TimeSpan.FromSeconds(35);

	public string Id => ProviderId;

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		var environment = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true"
		};

		var started = false;
		ProviderUsageResult? lastFailure = null;
		foreach (var binary in BinaryCandidates())
		{
			var binaryStarted = false;
			foreach (var arguments in _usageArguments)
			{
				var output = await LocalSignIn
					.RunAsync(binary, arguments, environment, _usageTimeout, cancellationToken)
					.ConfigureAwait(false);
				if (!output.Started)
				{
					break;
				}

				binaryStarted = true;
				started = true;
				if (output.TimedOut)
				{
					return ProviderUsageResult.Failed(FailureCategory.Network, "antigravity-cli-timeout");
				}

				if (output.ExitCode != 0)
				{
					if (IsSignInFailure(output))
					{
						return ProviderUsageResult.Failed(FailureCategory.Authentication, "antigravity-sign-in-required");
					}

					lastFailure = ProviderUsageResult.Failed(FailureCategory.ProviderError, "antigravity-cli-failed");
					continue;
				}

				if (string.IsNullOrWhiteSpace(output.StandardOutput))
				{
					lastFailure = ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "antigravity-invalid-output");
					continue;
				}

				try
				{
					using var document = JsonDocument.Parse(output.StandardOutput);
					return ParseOutput(document.RootElement);
				}
				catch (JsonException)
				{
					// Try the other documented command form before reporting an invalid response.
					lastFailure = ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "antigravity-invalid-output");
				}
			}

			if (binaryStarted)
			{
				break;
			}
		}

		return lastFailure ?? (started
			? ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "antigravity-invalid-output")
			: ProviderUsageResult.Failed(FailureCategory.Configuration, "antigravity-cli-not-found"));
	}

	private static List<string> BinaryCandidates()
	{
		if (LocalSignIn.Env("AGY_BIN") is { Length: > 0 } configured)
		{
			return [LocalSignIn.ExpandHome(configured)];
		}

		var executable = OperatingSystem.IsWindows() ? "agy.exe" : "agy";
		var candidates = new List<string> { executable };
		if (OperatingSystem.IsWindows())
		{
			// CLI shims installed through npm are .cmd files on Windows.
			candidates.Add("agy.cmd");
		}

		if (LocalSignIn.HomeDirectory() is { Length: > 0 } home)
		{
			candidates.Add(Path.Combine(home, ".gemini", "bin", executable));
			if (OperatingSystem.IsWindows())
			{
				candidates.Add(Path.Combine(home, ".gemini", "bin", "agy.cmd"));
			}
			else
			{
				candidates.Add(Path.Combine(home, ".local", "bin", executable));
			}
		}

		return candidates;
	}

	private static bool IsSignInFailure(ProcessOutput output)
	{
		var text = output.StandardOutput + "\n" + output.StandardError;
		return text.Contains("not signed in", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("sign in", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("login", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("unauthenticated", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) ||
			text.Contains("401", StringComparison.Ordinal);
	}

	internal static ProviderUsageResult ParseOutput(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "antigravity-invalid-output");
		}

		if (root.TryGetProperty("status", out var statusElement) &&
			statusElement.ValueKind == JsonValueKind.String &&
			!string.Equals(statusElement.GetString(), "SUCCESS", StringComparison.OrdinalIgnoreCase))
		{
			return ProviderUsageResult.Failed(FailureCategory.Rejected, "antigravity-usage-failed");
		}

		var data = root;
		if (root.TryGetProperty("command", out var command) &&
			command.ValueKind == JsonValueKind.Object &&
			command.TryGetProperty("data", out var commandData) &&
			commandData.ValueKind == JsonValueKind.Object)
		{
			data = commandData;
		}
		else if (root.TryGetProperty("data", out var wrapped) && wrapped.ValueKind == JsonValueKind.Object)
		{
			data = wrapped;
		}

		if (!data.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "antigravity-missing-groups");
		}

		var metrics = new List<MetricSnapshot>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		foreach (var group in groups.EnumerateArray())
		{
			if (group.ValueKind != JsonValueKind.Object)
			{
				continue;
			}

			var groupName = ReadString(group, "name") is { Length: > 0 } name ? name : "Antigravity";
			if (!group.TryGetProperty("buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array)
			{
				continue;
			}

			foreach (var bucket in buckets.EnumerateArray())
			{
				if (bucket.ValueKind != JsonValueKind.Object)
				{
					continue;
				}

				var bucketId = ReadString(bucket, "id") ?? ReadString(bucket, "bucketId");
				if (string.IsNullOrWhiteSpace(bucketId))
				{
					continue;
				}

				var fraction = ReadDecimal(bucket, "remaining_fraction") ?? ReadDecimal(bucket, "remainingFraction");
				if (fraction is not { } remaining || remaining < 0m || remaining > 1m)
				{
					continue;
				}

				var id = ClaudeCodeProvider.ModelSlug(bucketId);
				if (!seen.Add(id))
				{
					continue;
				}

				var window = ReadString(bucket, "window");
				var limitName = ReadString(bucket, "name") is { Length: > 0 } bucketName
					? bucketName
					: window is { Length: > 0 } ? window : bucketId;
				if (limitName.EndsWith(" remaining", StringComparison.OrdinalIgnoreCase))
				{
					limitName = limitName[..^" remaining".Length].TrimEnd();
				}

				var resetsAt = ReadTimestamp(bucket, "reset_time") ?? ReadTimestamp(bucket, "resetTime");
				metrics.Add(new MetricSnapshot
				{
					Id = id,
					Label = LocalizedTexts.Resolve(Strings.Providers.Antigravity.BucketRemaining(
						MacroDeck.Localization.LocalizedText.FromLiteral(groupName),
						MacroDeck.Localization.LocalizedText.FromLiteral(limitName))),
					Value = remaining * 100m,
					Unit = "%",
					Direction = MetricDirection.Remaining,
					WindowLabel = window is { Length: > 0 } ? window : groupName,
					ResetsAt = resetsAt,
					Scope = scope,
					LimitReached = remaining <= 0m
				});
			}
		}

		return ProviderUsageResult.Success(metrics);
	}

	private static string? ReadString(JsonElement parent, string property)
	{
		return parent.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
			? element.GetString()
			: null;
	}

	private static decimal? ReadDecimal(JsonElement parent, string property)
	{
		return parent.TryGetProperty(property, out var element) ? ProviderHttp.ReadDecimal(element) : null;
	}

	private static DateTimeOffset? ReadTimestamp(JsonElement parent, string property)
	{
		return parent.TryGetProperty(property, out var element) ? ProviderHttp.ReadTimestamp(element) : null;
	}
}
