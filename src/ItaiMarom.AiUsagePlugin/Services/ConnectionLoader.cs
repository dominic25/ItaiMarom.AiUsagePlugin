using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using MacroDeck.Sdk.ConfigFlow;

namespace ItaiMarom.AiUsagePlugin.Services;

/// <summary>
/// Reads saved config entries into <see cref="ProviderConnection" /> values. The entry GUID is the
/// connection id, so widgets and bindings keep pointing at the same account when settings change.
/// Secrets are read through the config's secret accessor and stay in memory only for fetches.
/// </summary>
internal static class ConnectionLoader
{
	private static readonly string[] _genericPlainKeys =
	[
		GenericKeys.Url,
		GenericKeys.Method,
		GenericKeys.Auth,
		GenericKeys.HeaderName,
		GenericKeys.QueryParam,
		GenericKeys.Username,
		GenericKeys.AllowInsecureHttp,
		GenericKeys.HeadersJson,
		GenericKeys.Body,
		GenericKeys.MappingJson,
		GenericKeys.LinksJson,
		GenericKeys.StatusFeedUrl
	];

	private static readonly string[] _genericSecretKeys =
	[
		GenericKeys.Secret,
		GenericKeys.ExtraSecretHeaders,
		GenericKeys.ExtraQueryParams
	];

	public static async Task<IReadOnlyList<ProviderConnection>> ReadAsync(
		IIntegrationConfig config,
		CancellationToken cancellationToken)
	{
		var entries = await HostCalls.RunAsync(() => config.GetEntriesAsync(cancellationToken), cancellationToken)
			.ConfigureAwait(false);
		var connections = new List<ProviderConnection>(entries.Count);

		foreach (var entry in entries)
		{
			var providerId = await ReadStringAsync(config, entry.Id, ConnectionKeys.Provider, cancellationToken)
				.ConfigureAwait(false) ?? string.Empty;
			var refresh = await ReadStringAsync(config, entry.Id, ConnectionKeys.RefreshSeconds, cancellationToken)
				.ConfigureAwait(false);

			var settings = new Dictionary<string, string>(StringComparer.Ordinal);
			AddIfPresent(settings, ConnectionKeys.RefreshSeconds, refresh);

			if (providerId == GenericJsonProvider.ProviderId)
			{
				foreach (var key in _genericPlainKeys)
				{
					AddIfPresent(settings, key, await ReadStringAsync(config, entry.Id, key, cancellationToken).ConfigureAwait(false));
				}
			}

			var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
			if (providerId == GenericJsonProvider.ProviderId)
			{
				foreach (var key in _genericSecretKeys)
				{
					AddIfPresent(secrets, key, await ReadSecretAsync(config, entry.Id, key, cancellationToken).ConfigureAwait(false));
				}
			}
			else
			{
				AddIfPresent(secrets, ConnectionKeys.ApiKey, await ReadSecretAsync(config, entry.Id, ConnectionKeys.ApiKey, cancellationToken).ConfigureAwait(false));
			}

			connections.Add(new ProviderConnection
			{
				Id = entry.Id,
				Name = string.IsNullOrWhiteSpace(entry.Title) ? entry.Id.ToString("D")[..8] : entry.Title.Trim(),
				ProviderId = providerId,
				Settings = settings,
				Secrets = secrets
			});
		}

		return connections;
	}

	private static void AddIfPresent(Dictionary<string, string> target, string key, string? value)
	{
		if (!string.IsNullOrEmpty(value))
		{
			target[key] = value;
		}
	}

	private static Task<string?> ReadStringAsync(
		IIntegrationConfig config,
		Guid entryId,
		string key,
		CancellationToken cancellationToken)
	{
		return HostCalls.RunAsync(() => config.GetStringAsync(entryId, key, cancellationToken), cancellationToken);
	}

	private static Task<string?> ReadSecretAsync(
		IIntegrationConfig config,
		Guid entryId,
		string key,
		CancellationToken cancellationToken)
	{
		return HostCalls.RunAsync(() => config.GetSecretAsync(entryId, key, cancellationToken), cancellationToken);
	}
}
