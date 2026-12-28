using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Actions;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Config;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Runtime;
using MacroDeck.Ui.Model.Surfaces;

namespace ItaiMarom.AiUsagePlugin.Pages;

internal static class ModalViewIds
{
	public const string Hub = "hub";
	public const string QuickLinks = "quick-links";
	public const string Export = "history-export";
}

internal static class ExportViews
{
	public const string JsonKey = "json";
	public const string NameKey = "connectionName";

	public static UiElement Build(UiSurface surface)
	{
		var data = UiWidgetData(surface, JsonKey);
		var name = UiWidgetData(surface, NameKey);
		var json = data.ValueKind == JsonValueKind.String ? data.GetString() ?? string.Empty : string.Empty;
		var connectionName = name.ValueKind == JsonValueKind.String ? name.GetString() ?? string.Empty : string.Empty;

		return new UiConfigStack
		{
			Key = "export",
			Gap = UiValue.Of(UiStackGaps.Medium),
			Children =
			[
				new UiHeading
				{
					Key = "export-title",
					Text = Strings.Page.ExportTitle()
				},
				new UiTextRun
				{
					Key = "export-hint",
					Text = Strings.Page.ExportHint(),
					Size = 0.04,
					MinSize = 0.03,
					Role = UiValue.Of(UiComponentTextRoles.Secondary),
					Wrap = UiValue.Of(true),
					MaxLines = 4
				},
				new UiTextRun
				{
					Key = "export-connection",
					Text = UiText.From(() => connectionName),
					Size = 0.045,
					MinSize = 0.03,
					Weight = UiValue.Of(UiComponentTextWeights.Bold),
					MaxLines = 1
				},
				new UiCodeInput
				{
					Key = "export-json",
					Language = UiValue.Of(UiCodeLanguages.Json),
					Rows = UiValue.Of(16),
					Binding = Bind.ReadOnly(UiValue.Of(json))
				},
				new UiCopyValue
				{
					Key = "export-copy",
					Label = Strings.Page.CopyExport(),
					Value = UiValue.Of(json)
				}
			]
		};
	}

	private static JsonElement UiWidgetData(UiSurface surface, string key)
	{
		return surface.Attributes.TryGetValue(key, out var value) ? value : default;
	}
}

internal static class QuickLinksView
{
	public const string ConnectionKey = "connection";

	public static (UiElement Root, IReadOnlyDictionary<string, Uri> Links) Build(
		UiSurface surface,
		UsageService usage,
		ProviderRegistry providers)
	{
		var links = new Dictionary<string, Uri>(StringComparer.Ordinal);
		var connectionId = surface.Attributes.TryGetValue(ConnectionKey, out var value) &&
			value.ValueKind == JsonValueKind.String &&
			Guid.TryParse(value.GetString(), out var parsed)
				? parsed
				: (Guid?)null;
		var connection = connectionId is { } id ? usage.Connections.FirstOrDefault(item => item.Id == id) : null;

		if (connection is null)
		{
			return (new UiEmptyState
			{
				Key = "links-empty",
				Title = Strings.Page.LinksHeading(),
				Text = Strings.Actions.OpenLink.ConnectionMissing()
			}, links);
		}

		var connectionLinks = QuickLinks.For(connection, providers.FindDescriptor(connection.ProviderId));
		var children = new List<UiElement>
		{
			new UiHeading { Key = "links-title", Text = UiText.Of(connection.Name) },
			new UiTextRun
			{
				Key = "links-hint",
				Text = Strings.Page.LinksHeading(),
				Size = 0.042,
				MinSize = 0.03,
				Role = UiValue.Of(UiComponentTextRoles.Secondary)
			}
		};

		if (connectionLinks.Count == 0)
		{
			children.Add(new UiTextRun
			{
				Key = "links-none",
				Text = Strings.Page.NoLinks(),
				Size = 0.045,
				MinSize = 0.032,
				Wrap = UiValue.Of(true),
				MaxLines = 3
			});
		}

		for (var index = 0; index < connectionLinks.Count; index++)
		{
			var link = connectionLinks[index];
			var key = $"open-link-{index}";
			links[key] = link.Url;
			children.Add(new UiConfigButton
			{
				Key = key,
				Label = MacroDeck.Localization.LocalizedText.FromLiteral(link.Label),
				Variant = UiValue.Of(UiButtonVariants.Secondary),
				Events = [UiEventHandler.On(UiConfigEvents.Activate, () => { })]
			});
		}

		return (new UiConfigStack
		{
			Key = "quick-links",
			Gap = UiValue.Of(UiStackGaps.Medium),
			Children = children
		}, links);
	}
}
