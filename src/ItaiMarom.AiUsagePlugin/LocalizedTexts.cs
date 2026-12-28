using System.Globalization;
using MacroDeck.Localization;

namespace ItaiMarom.AiUsagePlugin;

/// <summary>
/// Resolves the plugin's localized strings into plain text where the host cannot do it for us - a
/// notification message, a text variable's value, a label stored on a snapshot, or model notes.
/// </summary>
internal static class LocalizedTexts
{
	private static readonly LocalizationResolver Resolver = CreateResolver();

	/// <summary>Resolves against the process's UI culture, with an empty string when nothing matches.</summary>
	internal static string Resolve(LocalizedText text)
	{
		return Resolver.Resolve(text, CultureInfo.CurrentUICulture.Name) ?? string.Empty;
	}

	internal static string Resolve(LocalizedString text)
	{
		return Resolver.Resolve(text, CultureInfo.CurrentUICulture.Name) ?? string.Empty;
	}

	private static LocalizationResolver CreateResolver()
	{
		var catalogs = new LocalizationCatalogRegistry();
		catalogs.Register(Strings.LocalizationCatalog);

		return new LocalizationResolver(catalogs);
	}
}
