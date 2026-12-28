using MacroDeck.Ui.Components;
using MacroDeck.Ui.Config;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Nodes;

namespace ItaiMarom.AiUsagePlugin.Widgets;

/// <summary>Appearance defaults and the standard label overlay shared by the usage widgets.</summary>
internal static class WidgetChrome
{
	public const string DefaultBackground = "#141d33";
	public const string DefaultValueColor = "#f8fafc";
	public const string DefaultSecondaryColor = "#9fb0c8";
	public const string DefaultAccent = "#38bdf8";
	public const string WarningColor = "#f59e0b";
	public const string ErrorColor = "#ef4444";
	public const string GoodColor = "#22c55e";

	public static string Accent(UiWidgetAppearanceValues appearance)
	{
		return string.IsNullOrWhiteSpace(appearance.AccentColor) ? DefaultAccent : appearance.AccentColor;
	}

	public static string Background(UiWidgetAppearanceValues appearance)
	{
		return string.IsNullOrWhiteSpace(appearance.BackgroundColor) ? DefaultBackground : appearance.BackgroundColor;
	}

	public static UiValue<string>? OptionalBackground(UiWidgetAppearanceValues appearance)
	{
		return string.IsNullOrWhiteSpace(appearance.BackgroundColor) ? null : UiValue.Of(appearance.BackgroundColor);
	}

	/// <summary>The standard appearance label drawn over the widget content.</summary>
	public static UiStack? BuildLabel(UiWidgetAppearanceValues appearance)
	{
		if (string.IsNullOrWhiteSpace(appearance.Label))
		{
			return null;
		}

		var size = Math.Clamp((appearance.FontSize ?? 100) / 100d * 0.075, 0.035, 0.2);
		var justify = appearance.LabelPosition switch
		{
			"top" => UiComponentJustify.Start,
			"center" => UiComponentJustify.Center,
			_ => UiComponentJustify.End
		};
		var align = appearance.TextAlign switch
		{
			"left" => UiComponentAlignments.Start,
			"right" => UiComponentAlignments.End,
			_ => UiComponentAlignments.Center
		};

		return new UiStack
		{
			Key = "label-overlay",
			Fill = UiValue.Of(true),
			Justify = UiValue.Of(justify),
			Align = UiValue.Of(UiComponentAlignments.Stretch),
			Padding = 0.04,
			Children =
			[
				new UiTextRun
				{
					Key = "label",
					Text = appearance.Label,
					Size = size,
					MinSize = size * 0.7,
					Align = UiValue.Of(align),
					Color = UiValue.Of(string.IsNullOrWhiteSpace(appearance.LabelColor) ? DefaultSecondaryColor : appearance.LabelColor),
					FontFace = appearance.FontFaceId is { Length: > 0 } face ? UiValue.Of(face) : default,
					MaxLines = UiValue.Of(2),
					Wrap = UiValue.Of(true)
				}
			]
		};
	}
}
