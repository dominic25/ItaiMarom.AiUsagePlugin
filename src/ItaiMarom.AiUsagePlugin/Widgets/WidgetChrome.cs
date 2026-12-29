using ItaiMarom.AiUsagePlugin.Domain;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Config;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Nodes;

namespace ItaiMarom.AiUsagePlugin.Widgets;

/// <summary>
/// Shared visual vocabulary for the usage widgets: theme text roles for everything the theme owns, literal
/// colours only for data states (stale, limit reached, failure), safe-area padding and the standard label
/// overlay.
/// </summary>
internal static class WidgetChrome
{
	public const string DefaultAccent = "#38bdf8";
	public const string WarningColor = "#f59e0b";
	public const string ErrorColor = "#ef4444";

	/// <summary>Provider-supplied percentage at which a healthy reading turns into a warning colour.</summary>
	public const decimal WarningPercent = 80m;

	/// <summary>
	/// The data-state colour for a reading, or empty when the normal accent/theme colour applies. Only
	/// provider-supplied percentages and states are used; nothing is estimated.
	/// </summary>
	public static string StateColor(decimal? percentUsed, bool limitReached, bool stale)
	{
		if (stale)
		{
			return WarningColor;
		}

		if (limitReached || percentUsed >= 100m)
		{
			return ErrorColor;
		}

		return percentUsed >= WarningPercent ? WarningColor : string.Empty;
	}

	/// <summary>The user's accent override, or null to let the reader's own accent colour paint the gauge.</summary>
	public static string? AccentOverride(UiWidgetAppearanceValues appearance)
	{
		return string.IsNullOrWhiteSpace(appearance.AccentColor) ? null : appearance.AccentColor;
	}

	/// <summary>
	/// A metric's display label even when the snapshot has no metric (waiting, error or missing):
	/// prefer the live metric label, then the provider's static catalogue, then the last shown label.
	/// </summary>
	public static string MetricLabel(
		ConnectionSnapshot? snapshot,
		Guid connectionId,
		string metricId,
		Func<Guid, string, string?>? staticLabels,
		string? lastKnown)
	{
		if (snapshot?.FindMetric(metricId) is { } metric && !string.IsNullOrWhiteSpace(metric.Label))
		{
			return metric.Label;
		}

		if (staticLabels?.Invoke(connectionId, metricId) is { Length: > 0 } configured)
		{
			return configured;
		}

		return !string.IsNullOrWhiteSpace(lastKnown) ? lastKnown : metricId;
	}

	/// <summary>Paints the user's background only when they chose one; otherwise the reader's surface shows.</summary>
	public static UiValue<string> OptionalBackground(UiWidgetAppearanceValues appearance)
	{
		return string.IsNullOrWhiteSpace(appearance.BackgroundColor)
			? UiValue.None<string>()
			: UiValue.Of(appearance.BackgroundColor);
	}

	public static UiValue<string> FontFace(UiWidgetAppearanceValues appearance)
	{
		return appearance.FontFaceId is { Length: > 0 } face ? UiValue.Of(face) : UiValue.None<string>();
	}

	/// <summary>Scale applied to the widget's own text when the user changes the standard font size.</summary>
	public static double FontScale(UiWidgetAppearanceValues appearance)
	{
		return Math.Clamp((appearance.FontSize ?? 100d) / 100d, 0.75d, 1.5d);
	}

	/// <summary>
	/// A text size relative to the widget's cell, optionally capped by the cross extent and by a pixel cap so
	/// text stays legible and inside its box on every tile size.
	/// </summary>
	public static UiSize TextSize(double basis, double? maxOfCross, double capPixels)
	{
		return UiSize.Of(new UiLength
		{
			Basis = basis,
			MaxOfCross = maxOfCross,
			MaxOfCell = capPixels / UiLength.Cell
		});
	}

	/// <summary>
	/// The standard appearance label drawn over the widget content. Without an explicit label colour it follows
	/// the theme's secondary text role so it stays readable on light and dark themes.
	/// </summary>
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

		var run = new UiTextRun
		{
			Key = "label",
			Text = appearance.Label,
			Size = size,
			MinSize = size * 0.7,
			Align = UiValue.Of(align),
			Role = UiValue.Of(UiComponentTextRoles.Secondary),
			FontFace = FontFace(appearance),
			MaxLines = UiValue.Of(2),
			Wrap = UiValue.Of(true)
		};
		if (!string.IsNullOrWhiteSpace(appearance.LabelColor))
		{
			run = run with { Color = UiValue.Of(appearance.LabelColor) };
		}

		return new UiStack
		{
			Key = "label-overlay",
			Fill = UiValue.Of(true),
			Justify = UiValue.Of(justify),
			Align = UiValue.Of(UiComponentAlignments.Stretch),
			Padding = 0.04,
			Children = [run]
		};
	}
}
