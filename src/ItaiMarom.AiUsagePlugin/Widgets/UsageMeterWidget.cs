using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Sdk.Ui;
using MacroDeck.Sdk.Widgets;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Config;
using MacroDeck.Ui.Config.Options;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using MacroDeck.Ui.Widgets;

namespace ItaiMarom.AiUsagePlugin.Widgets;

/// <summary>
/// AI Usage Hub · Meter: one metric from one connection as a horizontal meter card. The bar is drawn only
/// when the provider supplied a percentage or a used value with a limit; errors replace the number and a
/// stale value keeps an explicit stale marker with its timestamp.
/// </summary>
internal static class UsageMeterWidget
{
	public const string TypeId = "usage-meter";
	public const string ConnectionKey = "connection";
	public const string MetricKey = "metric";

	private const string DataSchema = """
		{
		  "type": "object",
		  "properties": {
		    "connection": { "type": "string" },
		    "metric": { "type": "string" },
		    "flows": { "type": "array" },
		    "backgroundColor": { "type": "string" },
		    "label": { "type": "string" },
		    "labelColor": { "type": "string" },
		    "fontFaceId": { "type": "string" },
		    "fontSize": { "type": "number" },
		    "textAlign": { "type": "string" },
		    "labelPosition": { "type": "string" },
		    "accentColor": { "type": "string" },
		    "border": { "type": "object" }
		  }
		}
		""";

	public static WidgetTypeDescriptor Descriptor()
	{
		return new WidgetTypeDescriptor(
			TypeId,
			Strings.Widgets.Meter.Name(),
			Strings.Widgets.Meter.Description(),
			DefaultData: $$"""{"{{ConnectionKey}}":"","{{MetricKey}}":""}""",
			DataSchema: DataSchema,
			HasConfiguration: true)
		{
			SupportsFlows = true,
			DefaultShortPressAction = new WidgetDefaultAction(Actions.RefreshUsageAction.ActionId),
			AppearanceProperties =
			[
				WidgetAppearanceProperty.BackgroundColor,
				WidgetAppearanceProperty.Label,
				WidgetAppearanceProperty.LabelColor,
				WidgetAppearanceProperty.Font,
				WidgetAppearanceProperty.AccentColor
			]
		};
	}

	public static UiElement BuildConfiguration(
		UiSurface surface,
		IReadOnlyList<ProviderConnection> connections)
	{
		var data = UiWidgetSurface.Data(surface);
		var connection = new UiState<string>(WidgetData.ReadString(data, ConnectionKey) ?? string.Empty);
		var metric = new UiState<string>(WidgetData.ReadString(data, MetricKey) ?? string.Empty);
		var flows = new UiState<JsonElement>(WidgetData.Flows(data));

		UiOptionsState? metricOptions = null;
		var connectionPicker = WidgetPickers.Connection(
			ConnectionKey,
			Strings.Widgets.Tile.Config.Connection(),
			Strings.Widgets.Tile.Config.ConnectionDescription(),
			connection,
			connections,
			() => metricOptions?.Reload(),
			Strings.Widgets.Tile.Config.NoConnections());
		var metricPicker = WidgetPickers.Metric(
			MetricKey,
			Strings.Widgets.Tile.Config.Metric(),
			Strings.Widgets.Tile.Config.MetricDescription(),
			connection,
			metric,
			connections);
		metricOptions = metricPicker.OptionsState;

		return new UiWidgetConfiguration
		{
			Key = "root",
			Properties = new UiWidgetProperties
			{
				Key = "properties",
				Children =
				[
					connectionPicker,
					metricPicker,
					UiWidgetAppearance.Section(data, UiWidgetAppearanceFields.All)
				]
			},
			Editor = new UiWidgetEditor
			{
				Key = "editor",
				Children =
				[
					new UiActionsListEditor
					{
						Key = "flows",
						Binding = Bind.To(flows),
						CanRun = true
					}
				]
			}
		};
	}

	public static UsageMeterController BuildView(UiSurface surface, Func<Guid, ConnectionSnapshot?> snapshots, TimeProvider? time = null)
	{
		var data = UiWidgetSurface.Data(surface);
		var appearance = UiWidgetAppearance.Read(data);
		var safeArea = UiWidgetSafeArea.For(surface);
		if (UiWidgetSurface.IsSampleRequested(surface))
		{
			return UsageMeterController.Sample(appearance, safeArea);
		}

		var connectionId = WidgetData.ReadGuid(data, ConnectionKey);
		var metricId = WidgetData.ReadString(data, MetricKey);
		var controller = new UsageMeterController(appearance, safeArea, connectionId, metricId, snapshots, time);
		controller.Update();
		return controller;
	}
}

/// <summary>The meter's reactive states, root tree and update logic.</summary>
internal sealed class UsageMeterController : IDisposable
{
	private static readonly UiSize _gap = UiSize.Capped(0.022, 3);

	private readonly UiWidgetAppearanceValues _appearance;
	private readonly UiSize _safeArea;
	private readonly string? _accent;
	private readonly UiValue<string> _fontFace;
	private readonly double _fontScale;
	private readonly Guid? _connectionId;
	private readonly string? _metricId;
	private readonly Func<Guid, ConnectionSnapshot?>? _snapshots;
	private readonly TimeProvider _time;
	private readonly UiState<string> _overline = new(string.Empty);
	private readonly UiState<string> _title = new(string.Empty);
	private readonly UiState<string> _value = new(string.Empty);
	private readonly UiState<string> _qualifier = new(string.Empty);
	private readonly UiState<string> _footer = new(string.Empty);
	private readonly UiState<string> _footerIcon = new(string.Empty);
	private readonly UiState<string> _status = new(string.Empty);
	private readonly UiState<string> _statusColor = new(WidgetChrome.WarningColor);
	private readonly UiState<string> _valueColor = new(string.Empty);
	private readonly UiState<string> _valueRole = new(UiComponentTextRoles.Primary);
	private readonly UiState<double> _level = new(0);
	private readonly UiState<string> _barColor = new(WidgetChrome.DefaultAccent);
	private readonly UiState<bool> _hasBar = new(false);
	private readonly UiState<bool> _showStatus = new(false);
	private readonly UiState<bool> _hasOverline = new(false);
	private readonly UiState<bool> _hasTitle = new(false);
	private readonly UiState<bool> _hasQualifier = new(false);
	private readonly UiState<bool> _hasFooter = new(false);
	private readonly UiState<bool> _hasFooterIcon = new(false);

	public UsageMeterController(
		UiWidgetAppearanceValues appearance,
		UiSize safeArea,
		Guid? connectionId,
		string? metricId,
		Func<Guid, ConnectionSnapshot?> snapshots,
		TimeProvider? time = null)
	{
		_appearance = appearance;
		_safeArea = safeArea;
		_accent = WidgetChrome.AccentOverride(appearance);
		_fontFace = WidgetChrome.FontFace(appearance);
		_fontScale = WidgetChrome.FontScale(appearance);
		_connectionId = connectionId;
		_metricId = metricId;
		_snapshots = snapshots;
		_time = time ?? TimeProvider.System;
		Root = BuildRoot();
	}

	private UsageMeterController(UiWidgetAppearanceValues appearance, UiSize safeArea, MeterModel sample)
	{
		_appearance = appearance;
		_safeArea = safeArea;
		_accent = WidgetChrome.AccentOverride(appearance);
		_fontFace = WidgetChrome.FontFace(appearance);
		_fontScale = WidgetChrome.FontScale(appearance);
		_time = TimeProvider.System;
		Root = BuildRoot();
		Apply(sample);
	}

	public UiElement Root { get; }

	public static UsageMeterController Sample(UiWidgetAppearanceValues appearance, UiSize safeArea)
	{
		return new UsageMeterController(
			appearance,
			safeArea,
			new MeterModel
			{
				Overline = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Connection()),
				Title = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Title()),
				Value = "42%",
				Qualifier = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Qualifier()),
				Footer = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Footer()),
				FooterIcon = UiIcons.Refresh,
				HasBar = true,
				Level = 0.42,
				BarColor = WidgetChrome.AccentOverride(appearance) ?? WidgetChrome.DefaultAccent
			});
	}

	public void Update()
	{
		if (_snapshots is null)
		{
			return;
		}

		Apply(Compute());
	}

	public void Dispose()
	{
	}

	private MeterModel Compute()
	{
		if (_connectionId is not { } connectionId || string.IsNullOrEmpty(_metricId))
		{
			return new MeterModel
			{
				Value = LocalizedTexts.Resolve(Strings.Widgets.Tile.NotConfigured()),
				Qualifier = LocalizedTexts.Resolve(Strings.Widgets.Tile.NotConfiguredHint()),
				ValueRole = UiComponentTextRoles.Secondary
			};
		}

		var snapshot = _snapshots!(connectionId);
		if (snapshot is null || snapshot.Status == ConnectionStatus.NeverFetched)
		{
			return new MeterModel
			{
				Overline = snapshot?.ConnectionName ?? string.Empty,
				Value = LocalizedTexts.Resolve(Strings.Widgets.Tile.Waiting()),
				ValueRole = UiComponentTextRoles.Secondary
			};
		}

		if (snapshot.Status == ConnectionStatus.Error)
		{
			return new MeterModel
			{
				Overline = snapshot.ConnectionName,
				Value = UsageText.FailureTitle(snapshot.Failure),
				Qualifier = snapshot.FailureMessage ?? string.Empty,
				ValueColor = WidgetChrome.ErrorColor,
				Status = LocalizedTexts.Resolve(Strings.Widgets.Usage.ErrorPill()),
				StatusColor = WidgetChrome.ErrorColor
			};
		}

		var stale = snapshot.Status == ConnectionStatus.Stale;
		var metric = snapshot.FindMetric(_metricId);
		if (metric is null)
		{
			return new MeterModel
			{
				Overline = snapshot.ConnectionName,
				Value = LocalizedTexts.Resolve(Strings.Widgets.Usage.NotSupplied()),
				Qualifier = stale ? LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale()) : string.Empty,
				Footer = stale && snapshot.FetchedAt is { } oldAt
					? LocalizedTexts.Resolve(Strings.Widgets.Usage.LastUpdated(LocalizedText.FromLiteral(UsageText.FormatTimestamp(oldAt))))
					: string.Empty,
				FooterIcon = stale ? UiIcons.Info : string.Empty,
				Status = stale ? LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale()) : string.Empty,
				StatusColor = WidgetChrome.WarningColor,
				ValueRole = UiComponentTextRoles.Secondary
			};
		}

		var now = _time.GetUtcNow();
		var fraction = UsageText.BarFraction(metric);
		var stateColor = WidgetChrome.StateColor(metric.PercentUsed, metric.LimitReached, stale);
		var resets = UsageText.ResetsInLine(metric, now);
		var context = UsageText.ContextLine(metric);
		string footer;
		string footerIcon;
		if (stale && snapshot.FetchedAt is { } fetchedAt)
		{
			footer = LocalizedTexts.Resolve(Strings.Widgets.Usage.LastUpdated(LocalizedText.FromLiteral(UsageText.FormatTimestamp(fetchedAt))));
			footerIcon = UiIcons.Info;
		}
		else if (!string.IsNullOrEmpty(resets))
		{
			footer = resets;
			footerIcon = UiIcons.Refresh;
		}
		else
		{
			footer = context;
			footerIcon = context.Length > 0 ? UiIcons.Info : string.Empty;
		}

		return new MeterModel
		{
			Overline = snapshot.ConnectionName,
			Title = metric.Label,
			Value = UsageTileController.BigValue(metric),
			Qualifier = UsageTileController.Qualifier(metric),
			Footer = footer,
			FooterIcon = footerIcon,
			HasBar = fraction is not null,
			Level = fraction ?? 0,
			BarColor = stateColor.Length > 0 ? stateColor : _accent ?? WidgetChrome.DefaultAccent,
			ValueColor = !stale && (metric.LimitReached || metric.PercentUsed >= 100m) ? WidgetChrome.ErrorColor : string.Empty,
			Status = stale
				? LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale())
				: metric.LimitReached
					? LocalizedTexts.Resolve(Strings.Widgets.Usage.LimitReached())
					: string.Empty,
			StatusColor = stale ? WidgetChrome.WarningColor : WidgetChrome.ErrorColor
		};
	}

	private void Apply(MeterModel model)
	{
		_overline.Set(model.Overline);
		_hasOverline.Set(!string.IsNullOrEmpty(model.Overline));
		_title.Set(model.Title);
		_hasTitle.Set(!string.IsNullOrEmpty(model.Title));
		_value.Set(model.Value);
		_qualifier.Set(model.Qualifier);
		_hasQualifier.Set(!string.IsNullOrEmpty(model.Qualifier));
		_footer.Set(model.Footer);
		_hasFooter.Set(!string.IsNullOrEmpty(model.Footer));
		_footerIcon.Set(model.FooterIcon);
		_hasFooterIcon.Set(!string.IsNullOrEmpty(model.FooterIcon) && !string.IsNullOrEmpty(model.Footer));
		_status.Set(model.Status);
		_showStatus.Set(!string.IsNullOrEmpty(model.Status));
		_statusColor.Set(model.StatusColor);
		_valueColor.Set(model.ValueColor);
		_valueRole.Set(model.ValueRole);
		_hasBar.Set(model.HasBar);
		if (model.HasBar)
		{
			_level.Set(Math.Clamp(model.Level, 0d, 1d));
			_barColor.Set(model.BarColor);
		}
	}

	private UiElement BuildRoot()
	{
		var responsive = new UiResponsive
		{
			Key = "layout",
			Fill = UiValue.Of(true),
			Default = Compact(),
			Variants =
			[
				new UiResponsiveVariant { MinAspect = 1.6, Content = Wide() }
			]
		};

		var content = new UiStack
		{
			Key = "root",
			Fill = UiValue.Of(true),
			Background = WidgetChrome.OptionalBackground(_appearance),
			Padding = _safeArea,
			Children = [responsive]
		};

		if (WidgetChrome.BuildLabel(_appearance) is not { } label)
		{
			return content;
		}

		return new UiLayer
		{
			Key = "root-layer",
			Fill = UiValue.Of(true),
			Children = [content, label]
		};
	}

	private UiStack Compact()
	{
		return new UiStack
		{
			Key = "compact",
			Direction = UiValue.Of(UiComponentDirections.Vertical),
			Justify = UiValue.Of(UiComponentJustify.Center),
			Gap = _gap,
			Children =
			[
				Header(_fontScale),
				ValueRow(_fontScale),
				Bar(_fontScale),
				Footer(UiComponentAlignments.Start, _fontScale)
			]
		};
	}

	private UiStack Wide()
	{
		var scale = _fontScale * 0.92;
		return new UiStack
		{
			Key = "wide",
			Direction = UiValue.Of(UiComponentDirections.Horizontal),
			Align = UiValue.Of(UiComponentAlignments.Center),
			Gap = UiSize.FromBasis(0.06),
			Children =
			[
				new UiStack
				{
					Key = "wide-details",
					Fill = UiValue.Of(true),
					Direction = UiValue.Of(UiComponentDirections.Vertical),
					Justify = UiValue.Of(UiComponentJustify.Center),
					Align = UiValue.Of(UiComponentAlignments.Start),
					Gap = UiSize.FromBasis(0.008),
					Children =
					[
						Header(scale),
						ValueRow(scale)
					]
				},
				new UiStack
				{
					Key = "wide-meter",
					Fill = UiValue.Of(true),
					Direction = UiValue.Of(UiComponentDirections.Vertical),
					Justify = UiValue.Of(UiComponentJustify.Center),
					Align = UiValue.Of(UiComponentAlignments.Start),
					Gap = UiSize.FromBasis(0.02),
					Children =
					[
						Bar(scale),
						Footer(UiComponentAlignments.Start, scale)
					]
				}
			]
		};
	}

	private UiWhen Header(double scale)
	{
		return new UiWhen
		{
			Key = "header-wrap",
			Condition = () => _hasOverline.Value || _hasTitle.Value || _showStatus.Value,
			Content = () => new UiStack
			{
				Key = "header",
				Direction = UiValue.Of(UiComponentDirections.Horizontal),
				Align = UiValue.Of(UiComponentAlignments.Center),
				Justify = UiValue.Of(UiComponentJustify.SpaceBetween),
				Gap = UiSize.FromBasis(0.02),
				Children =
				[
					new UiStack
					{
						Key = "heading",
						Fill = UiValue.Of(true),
						Direction = UiValue.Of(UiComponentDirections.Vertical),
						Gap = UiSize.FromBasis(0.004),
						Children =
						[
							OverlineRun(scale),
							TitleRun(scale)
						]
					},
					StatusPill(scale)
				]
			}
		};
	}

	private UiWhen OverlineRun(double scale)
	{
		return new UiWhen
		{
			Key = "overline-wrap",
			Condition = () => _hasOverline.Value,
			Content = () => Run(
				"overline",
				() => _overline.Value,
				WidgetChrome.TextSize(0.058 * scale, null, 11 * scale),
				UiComponentTextRoles.Muted,
				UiComponentTextWeights.Medium,
				UiComponentAlignments.Start,
				wrap: false,
				maxLines: 1)
		};
	}

	private UiWhen TitleRun(double scale)
	{
		return new UiWhen
		{
			Key = "title-wrap",
			Condition = () => _hasTitle.Value,
			Content = () => Run(
				"title",
				() => _title.Value,
				WidgetChrome.TextSize(0.085 * scale, 0.4, 14 * scale),
				UiComponentTextRoles.Primary,
				UiComponentTextWeights.SemiBold,
				UiComponentAlignments.Start,
				wrap: false,
				maxLines: 1)
		};
	}

	private UiStack ValueRow(double scale)
	{
		return new UiStack
		{
			Key = "value-row",
			Direction = UiValue.Of(UiComponentDirections.Horizontal),
			Align = UiValue.Of(UiComponentAlignments.Baseline),
			Gap = UiSize.FromBasis(0.018 * scale),
			Children =
			[
				new UiTextRun
				{
					Key = "value",
					Text = UiText.From(() => _value.Value),
					Size = WidgetChrome.TextSize(0.2 * scale, 0.62, 30 * scale),
					Weight = UiValue.Of(UiComponentTextWeights.Bold),
					Role = UiValue.From(() => _valueRole.Value),
					Color = UiValue.Optional(() => _valueColor.Value is { Length: > 0 } color ? UiValue.Of(color) : UiValue.None<string>()),
					MaxLines = UiValue.Of(2),
					Wrap = UiValue.Of(true),
					FontFace = _fontFace
				},
				new UiWhen
				{
					Key = "qualifier-wrap",
					Condition = () => _hasQualifier.Value,
					Content = () => Run(
						"qualifier",
						() => _qualifier.Value,
						WidgetChrome.TextSize(0.062 * scale, 0.4, 12 * scale),
						UiComponentTextRoles.Secondary,
						UiComponentTextWeights.Medium,
						UiComponentAlignments.Start,
						wrap: true,
						maxLines: 2)
				}
			]
		};
	}

	private UiWhen Bar(double scale)
	{
		return new UiWhen
		{
			Key = "bar-wrap",
			Condition = () => _hasBar.Value,
			Content = () => new UiRangeBar
			{
				Key = "bar",
				Fill = UiValue.Of(true),
				Thickness = UiSize.FromBasis(0.045 * scale, 0.26),
				Start = 0d,
				End = UiValue.From(() => _level.Value),
				StartColor = UiValue.From(() => _barColor.Value),
				EndColor = UiValue.From(() => _barColor.Value)
			}
		};
	}

	private UiWhen StatusPill(double scale)
	{
		return new UiWhen
		{
			Key = "status-wrap",
			Condition = () => _showStatus.Value,
			Content = () => new UiStack
			{
				Key = "status-pill",
				Direction = UiValue.Of(UiComponentDirections.Horizontal),
				Align = UiValue.Of(UiComponentAlignments.Center),
				Gap = UiSize.FromBasis(0.008 * scale),
				Children =
				[
					new UiIcon
					{
						Key = "status-icon",
						Icon = UiValue.Of(UiIcons.AlertTriangle),
						Size = WidgetChrome.TextSize(0.07 * scale, 0.34, 12 * scale),
						Role = UiValue.Of(UiComponentTextRoles.Primary),
						Color = UiValue.From(() => _statusColor.Value)
					},
					Run(
						"status",
						() => _status.Value,
						WidgetChrome.TextSize(0.06 * scale, 0.34, 11 * scale),
						UiComponentTextRoles.Primary,
						UiComponentTextWeights.Bold,
						UiComponentAlignments.End,
						wrap: false,
						maxLines: 1) with { Color = UiValue.From(() => _statusColor.Value) }
				]
			}
		};
	}

	private UiWhen Footer(string align, double scale)
	{
		return new UiWhen
		{
			Key = "footer-wrap",
			Condition = () => _hasFooter.Value,
			Content = () => new UiStack
			{
				Key = "footer-row",
				Direction = UiValue.Of(UiComponentDirections.Horizontal),
				Align = UiValue.Of(UiComponentAlignments.Center),
				Justify = UiValue.Of(align == UiComponentAlignments.Center ? UiComponentJustify.Center : UiComponentJustify.Start),
				Gap = UiSize.FromBasis(0.012 * scale),
				Children =
				[
					new UiWhen
					{
						Key = "footer-icon-wrap",
						Condition = () => _hasFooterIcon.Value,
						Content = () => new UiIcon
						{
							Key = "footer-icon",
							Icon = UiValue.From(() => _footerIcon.Value),
							Size = WidgetChrome.TextSize(0.062 * scale, 0.5, 10 * scale),
							Role = UiValue.Of(UiComponentTextRoles.Muted)
						}
					},
					Run(
						"footer",
						() => _footer.Value,
						WidgetChrome.TextSize(0.062 * scale, 0.5, 11 * scale),
						UiComponentTextRoles.Muted,
						UiComponentTextWeights.Regular,
						align,
						wrap: false,
						maxLines: 1)
				]
			}
		};
	}

	private UiTextRun Run(
		string key,
		Func<string> text,
		UiSize size,
		string role,
		string weight,
		string align,
		bool wrap,
		int maxLines)
	{
		return new UiTextRun
		{
			Key = key,
			Text = UiText.From(text),
			Size = size,
			Role = UiValue.Of(role),
			Weight = UiValue.Of(weight),
			Align = UiValue.Of(align),
			Wrap = UiValue.Of(wrap),
			MaxLines = UiValue.Of(maxLines),
			FontFace = _fontFace
		};
	}

	private sealed record MeterModel
	{
		public string Overline { get; init; } = string.Empty;

		public string Title { get; init; } = string.Empty;

		public string Value { get; init; } = string.Empty;

		public string Qualifier { get; init; } = string.Empty;

		public string Footer { get; init; } = string.Empty;

		public string FooterIcon { get; init; } = string.Empty;

		public string Status { get; init; } = string.Empty;

		public string StatusColor { get; init; } = WidgetChrome.WarningColor;

		public string ValueColor { get; init; } = string.Empty;

		public string ValueRole { get; init; } = UiComponentTextRoles.Primary;

		public bool HasBar { get; init; }

		public double Level { get; init; }

		public string BarColor { get; init; } = WidgetChrome.DefaultAccent;
	}
}
