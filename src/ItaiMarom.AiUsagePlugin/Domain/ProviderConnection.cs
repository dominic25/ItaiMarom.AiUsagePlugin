using System.Globalization;

namespace ItaiMarom.AiUsagePlugin.Domain;

/// <summary>
/// One saved connection: the config entry GUID, its provider and the plain settings and secret values
/// read from Macro Deck's integration config. Secrets live here only for the lifetime of a fetch.
/// </summary>
internal sealed record ProviderConnection
{
	public required Guid Id { get; init; }

	public required string Name { get; init; }

	public required string ProviderId { get; init; }

	public IReadOnlyDictionary<string, string> Settings { get; init; } =
		new Dictionary<string, string>(StringComparer.Ordinal);

	public IReadOnlyDictionary<string, string> Secrets { get; init; } =
		new Dictionary<string, string>(StringComparer.Ordinal);

	public string? Setting(string key)
	{
		return Settings.TryGetValue(key, out var value) && value.Length > 0 ? value : null;
	}

	public string? Secret(string key)
	{
		return Secrets.TryGetValue(key, out var value) && value.Length > 0 ? value : null;
	}

	public bool Flag(string key)
	{
		return string.Equals(Setting(key), "true", StringComparison.OrdinalIgnoreCase);
	}

	public int IntSetting(string key, int fallback)
	{
		return int.TryParse(Setting(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
			? value
			: fallback;
	}
}
