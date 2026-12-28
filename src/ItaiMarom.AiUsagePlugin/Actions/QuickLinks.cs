using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using MacroDeck.Localization;

namespace ItaiMarom.AiUsagePlugin.Actions;

/// <summary>A link shown in the hub page or opened from a button. Labels are localized or user-defined.</summary>
internal sealed record QuickLink(string Key, string Label, Uri Url);

/// <summary>Builds the quick links for a connection: provider console, usage dashboard, API keys, status page and any custom links.</summary>
internal static class QuickLinks
{
	public const string ConsoleKey = "console";
	public const string UsageKey = "usage";
	public const string KeysKey = "keys";
	public const string StatusKey = "status";
	public const string CustomPrefix = "custom-";

	public static IReadOnlyList<QuickLink> For(ProviderConnection connection, ProviderDescriptor? descriptor)
	{
		var links = new List<QuickLink>();
		if (descriptor is not null)
		{
			Add(links, ConsoleKey, Strings.Links.Console(), descriptor.ConsoleUrl);
			Add(links, UsageKey, Strings.Links.UsageDashboard(), descriptor.UsageDashboardUrl);
			Add(links, KeysKey, Strings.Links.ApiKeys(), descriptor.ApiKeysUrl);
			Add(links, StatusKey, Strings.Links.StatusPage(), descriptor.StatusPageUrl);
		}

		var custom = GenericRequest.Links(connection);
		for (var index = 0; index < custom.Count; index++)
		{
			links.Add(new QuickLink($"{CustomPrefix}{index}", custom[index].Label, custom[index].Url));
		}

		return links;
	}

	private static void Add(List<QuickLink> links, string key, LocalizedString label, string? url)
	{
		if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
		{
			links.Add(new QuickLink(key, LocalizedTexts.Resolve(label), uri));
		}
	}
}
