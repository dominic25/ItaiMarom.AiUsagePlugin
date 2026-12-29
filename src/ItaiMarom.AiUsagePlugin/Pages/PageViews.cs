using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Actions;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Events;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;

namespace ItaiMarom.AiUsagePlugin.Pages;

internal static class ModalViewIds
{
	public const string Hub = "hub";
	public const string QuickLinks = "quick-links";
	public const string Export = "history-export";
}

/// <summary>
/// Dialog views are drawn with the generic ui.* components: the config-only components (split, heading,
/// code input) render on config and page surfaces, not inside a modal.
/// </summary>
internal static class ExportViews
{
	public const string JsonKey = "json";
	public const string NameKey = "connectionName";

	public static UiElement Build(UiSurface surface)
	{
		var data = Data(surface, JsonKey);
		var name = Data(surface, NameKey);
		var json = data.ValueKind == JsonValueKind.String ? data.GetString() ?? string.Empty : string.Empty;
		var connectionName = name.ValueKind == JsonValueKind.String ? name.GetString() ?? string.Empty : string.Empty;

		return ModalChrome.Wrap(new UiStack
		{
			Key = "export",
			Direction = UiValue.Of(UiComponentDirections.Vertical),
			Gap = UiSize.FromBasis(0.014),
			Children =
			[
				new UiTextRun
				{
					Key = "export-title",
					Text = Strings.Page.ExportTitle(),
					Size = UiSize.FromBasis(0.05),
					Weight = UiValue.Of(UiComponentTextWeights.Bold),
					Role = UiValue.Of(UiComponentTextRoles.Primary),
					Wrap = UiValue.Of(true),
					MaxLines = UiValue.Of(2)
				},
				new UiTextRun
				{
					Key = "export-hint",
					Text = Strings.Page.ExportHint(),
					Size = UiSize.FromBasis(0.03),
					Role = UiValue.Of(UiComponentTextRoles.Secondary),
					Wrap = UiValue.Of(true),
					MaxLines = UiValue.Of(4)
				},
				new UiTextRun
				{
					Key = "export-connection",
					Text = UiText.From(() => connectionName),
					Size = UiSize.FromBasis(0.036),
					Weight = UiValue.Of(UiComponentTextWeights.Bold),
					Role = UiValue.Of(UiComponentTextRoles.Primary),
					MaxLines = UiValue.Of(1),
					Wrap = UiValue.Of(false)
				},
				new UiTextRun
				{
					Key = "export-json",
					Text = UiText.From(() => json),
					Size = UiSize.FromBasis(0.026),
					Role = UiValue.Of(UiComponentTextRoles.Primary),
					Wrap = UiValue.Of(true),
					MaxLines = UiValue.Of(240)
				}
			]
		});
	}

	private static JsonElement Data(UiSurface surface, string key)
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
			return (ModalChrome.Wrap(new UiStack
			{
				Key = "links-empty",
				Direction = UiValue.Of(UiComponentDirections.Vertical),
				Gap = UiSize.FromBasis(0.014),
				Children =
				[
					new UiTextRun
					{
						Key = "links-empty-title",
						Text = Strings.Page.LinksHeading(),
						Size = UiSize.FromBasis(0.05),
						Weight = UiValue.Of(UiComponentTextWeights.Bold),
						Role = UiValue.Of(UiComponentTextRoles.Primary),
						Wrap = UiValue.Of(true),
						MaxLines = UiValue.Of(2)
					},
					new UiTextRun
					{
						Key = "links-empty-text",
						Text = Strings.Actions.OpenLink.ConnectionMissing(),
						Size = UiSize.FromBasis(0.032),
						Role = UiValue.Of(UiComponentTextRoles.Secondary),
						Wrap = UiValue.Of(true),
						MaxLines = UiValue.Of(3)
					}
				]
			}), links);
		}

		var connectionLinks = QuickLinks.For(connection, providers.FindDescriptor(connection.ProviderId));
		var children = new List<UiElement>
		{
			new UiTextRun
			{
				Key = "links-title",
				Text = UiText.Of(connection.Name),
				Size = UiSize.FromBasis(0.05),
				Weight = UiValue.Of(UiComponentTextWeights.Bold),
				Role = UiValue.Of(UiComponentTextRoles.Primary),
				Wrap = UiValue.Of(true),
				MaxLines = UiValue.Of(2)
			},
			new UiTextRun
			{
				Key = "links-hint",
				Text = Strings.Page.LinksHeading(),
				Size = UiSize.FromBasis(0.03),
				Role = UiValue.Of(UiComponentTextRoles.Secondary)
			}
		};

		if (connectionLinks.Count == 0)
		{
			children.Add(new UiTextRun
			{
				Key = "links-none",
				Text = Strings.Page.NoLinks(),
				Size = UiSize.FromBasis(0.034),
				Role = UiValue.Of(UiComponentTextRoles.Secondary),
				Wrap = UiValue.Of(true),
				MaxLines = UiValue.Of(3)
			});
		}

		for (var index = 0; index < connectionLinks.Count; index++)
		{
			var link = connectionLinks[index];
			var key = $"open-link-{index}";
			links[key] = link.Url;
			children.Add(new UiButton
			{
				Key = key,
				Direction = UiValue.Of(UiComponentDirections.Vertical),
				Align = UiValue.Of(UiComponentAlignments.Start),
				Justify = UiValue.Of(UiComponentJustify.Center),
				Gap = UiSize.FromBasis(0.005),
				Padding = UiSize.FromBasis(0.022),
				Events = [UiEventHandler.On(UiComponentEvents.Press, () => { })],
				Children =
				[
					new UiTextRun
					{
						Key = $"{key}-label",
						Text = UiText.Of(link.Label),
						Size = UiSize.FromBasis(0.036),
						Weight = UiValue.Of(UiComponentTextWeights.SemiBold),
						Role = UiValue.Of(UiComponentTextRoles.Primary),
						MaxLines = UiValue.Of(1),
						Wrap = UiValue.Of(false),
						Align = UiValue.Of(UiComponentAlignments.Start)
					},
					new UiTextRun
					{
						Key = $"{key}-url",
						Text = UiText.Of(link.Url.AbsoluteUri),
						Size = UiSize.FromBasis(0.025),
						Role = UiValue.Of(UiComponentTextRoles.Secondary),
						MaxLines = UiValue.Of(1),
						Wrap = UiValue.Of(false),
						Align = UiValue.Of(UiComponentAlignments.Start)
					}
				]
			});
		}

		return (ModalChrome.Wrap(new UiStack
		{
			Key = "quick-links",
			Direction = UiValue.Of(UiComponentDirections.Vertical),
			Gap = UiSize.FromBasis(0.014),
			Children = children
		}), links);
	}
}
