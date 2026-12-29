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
using MacroDeck.Ui.Model.References;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using MacroDeck.Ui.Widgets;

namespace ItaiMarom.AiUsagePlugin.Widgets;

/// <summary>
/// AI Usage Hub Metric: one metric from one connection, drawn as a ring gauge (default) or a horizontal
/// bar meter. A ring or bar is drawn only when the provider supplied a percentage or a used value with a
/// limit; an error replaces the number, and a stale value keeps an explicit stale marker with its
/// timestamp. Colours come from the theme's text roles unless the appearance sets an accent or the reading
/// is a data state (stale, limit reached, failure).
/// </summary>
internal static class UsageTileWidget
{
	public const string TypeId = "usage-tile";
	public const string ConnectionKey = "connection";
	public const string MetricKey = "metric";
	public const string StyleKey = "style";
	public const string StyleRing = "ring";
	public const string StyleBar = "bar";

	private const string DataSchema = """
		{
		  "type": "object",
		  "properties": {
		    "connection": { "type": "string" },
		    "metric": { "type": "string" },
		    "style": { "type": "string" },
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
			Strings.Widgets.Metric.Name(),
			Strings.Widgets.Metric.Description(),
			DefaultData: $$"""{"{{ConnectionKey}}":"","{{MetricKey}}":"","{{StyleKey}}":"{{StyleRing}}"}""",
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
		IReadOnlyList<ProviderConnection> connections,
		Func<Guid, ConnectionSnapshot?>? snapshots = null)
	{
		var data = UiWidgetSurface.Data(surface);
		var connection = new UiState<string>(WidgetData.ReadString(data, ConnectionKey) ?? string.Empty);
		var metric = new UiState<string>(WidgetData.ReadString(data, MetricKey) ?? string.Empty);
		var style = new UiState<string>(ReadStyle(data));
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

		// The metric picker reads the connection state when its options reload, so changing the
		// connection reloads the metric list from the same instance.
		var metricPicker = WidgetPickers.Metric(
			MetricKey,
			Strings.Widgets.Tile.Config.Metric(),
			Strings.Widgets.Tile.Config.MetricDescription(),
			connection,
			metric,
			connections,
			snapshots);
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
					new UiChoiceInput
					{
						Key = StyleKey,
						Label = Strings.Widgets.Metric.Config.Style(),
						Description = Strings.Widgets.Metric.Config.StyleDescription(),
						Segmented = UiValue.Of(true),
						Options = UiValue.Of<IReadOnlyList<UiOption>>(
						[
							new UiOption { Value = StyleRing, Label = Strings.Widgets.Metric.Config.StyleRing() },
							new UiOption { Value = StyleBar, Label = Strings.Widgets.Metric.Config.StyleBar() }
						]),
						Binding = Bind.To(style)
					},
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

	/// <summary>The saved display style; unknown or missing values keep the original ring tile.</summary>
	public static string ReadStyle(JsonElement data)
	{
		return WidgetData.ReadString(data, StyleKey) == StyleBar ? StyleBar : StyleRing;
	}

	public static IUsageWidgetController BuildView(UiSurface surface, Func<Guid, ConnectionSnapshot?> snapshots, TimeProvider? time = null)
	{
		var data = UiWidgetSurface.Data(surface);
		if (ReadStyle(data) == StyleBar)
		{
			return UsageMeterWidget.BuildView(surface, snapshots, time);
		}

		var appearance = UiWidgetAppearance.Read(data);
		var safeArea = UiWidgetSafeArea.For(surface);
		if (UiWidgetSurface.IsSampleRequested(surface))
		{
			return UsageTileController.Sample(appearance, safeArea);
		}

		var connectionId = WidgetData.ReadGuid(data, ConnectionKey);
		var metricId = WidgetData.ReadString(data, MetricKey);
		var controller = new UsageTileController(appearance, safeArea, connectionId, metricId, snapshots, time);
		controller.Update();
		return controller;
	}

	public static UiSurface SampleSurface()
	{
		var attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
		{
			[UiWidgetSurfaceAttributes.Sample] = JsonSerializer.SerializeToElement(true),
			[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(new { })
		};

		return new UiSurface
		{
			Kind = UiSurfaceKinds.Preview,
			SessionMode = UiSessionModes.Shared,
			Attributes = attributes
		};
	}
}

/// <summary>The tile's reactive states, root tree and update logic.</summary>
internal sealed class UsageTileController : IUsageWidgetController
{
	private static readonly UiSize _gap = UiSize.Capped(0.02, 3);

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
	private readonly UiState<string> _status = new(string.Empty);
	private readonly UiState<string> _statusColor = new(WidgetChrome.WarningColor);
	private readonly UiState<string> _valueColor = new(string.Empty);
	private readonly UiState<string> _valueRole = new(UiComponentTextRoles.Primary);
	private readonly UiState<double> _level = new(0);
	private readonly UiState<string> _gaugeColor = new(string.Empty);
	private readonly UiState<bool> _showStatus = new(false);
	private readonly UiState<bool> _hasGauge = new(false);
	private readonly UiState<bool> _hasOverline = new(false);
	private readonly UiState<bool> _hasTitle = new(false);
	private readonly UiState<bool> _hasQualifier = new(false);
	private readonly UiState<bool> _hasFooter = new(false);
	private readonly UiState<string> _footerIcon = new(string.Empty);
	private readonly UiState<bool> _hasFooterIcon = new(false);
	private readonly UiState<string> _context = new(string.Empty);
	private readonly UiState<bool> _hasContext = new(false);

	public UsageTileController(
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

	private UsageTileController(UiWidgetAppearanceValues appearance, UiSize safeArea, TileModel sample)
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

	public static UsageTileController Sample(UiWidgetAppearanceValues appearance, UiSize safeArea)
	{
		return new UsageTileController(
			appearance,
			safeArea,
			new TileModel
			{
				Overline = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Connection()),
				Title = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Title()),
				Value = "42%",
				Qualifier = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Qualifier()),
				Footer = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Footer()),
				HasGauge = true,
				Level = 0.42,
				GaugeColor = WidgetChrome.AccentOverride(appearance) ?? string.Empty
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
		// States are plain objects; the view that observed them is disposed by the session.
	}

	private TileModel Compute()
	{
		if (_connectionId is not { } connectionId || string.IsNullOrEmpty(_metricId))
		{
			return new TileModel
			{
				Value = LocalizedTexts.Resolve(Strings.Widgets.Tile.NotConfigured()),
				Qualifier = LocalizedTexts.Resolve(Strings.Widgets.Tile.NotConfiguredHint()),
				ValueRole = UiComponentTextRoles.Secondary
			};
		}

		var snapshot = _snapshots!(connectionId);
		if (snapshot is null || snapshot.Status == ConnectionStatus.NeverFetched)
		{
			return new TileModel
			{
				Overline = snapshot?.ConnectionName ?? string.Empty,
				Value = LocalizedTexts.Resolve(Strings.Widgets.Tile.Waiting()),
				ValueRole = UiComponentTextRoles.Secondary
			};
		}

		if (snapshot.Status == ConnectionStatus.Error)
		{
			return new TileModel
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
			return new TileModel
			{
				Overline = snapshot.ConnectionName,
				Value = LocalizedTexts.Resolve(Strings.Widgets.Usage.NotSupplied()),
				Qualifier = stale ? LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale()) : string.Empty,
				Footer = stale && snapshot.FetchedAt is { } oldAt
					? LocalizedTexts.Resolve(Strings.Widgets.Usage.LastUpdated(LocalizedText.FromLiteral(UsageText.FormatTimestamp(oldAt))))
					: string.Empty,
				Status = stale ? LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale()) : string.Empty,
				StatusColor = WidgetChrome.WarningColor,
				ValueRole = UiComponentTextRoles.Secondary
			};
		}

		var now = _time.GetUtcNow();
		var fraction = UsageText.BarFraction(metric);
		var stateColor = WidgetChrome.StateColor(metric.PercentUsed, metric.LimitReached, stale);
		var gaugeColor = stateColor.Length > 0 ? stateColor : _accent ?? string.Empty;
		var resets = UsageText.ResetsInLine(metric, now);
		var context = UsageText.ContextLine(metric);
		string footer;
		string footerIcon;
		string contextLine;
		if (stale && snapshot.FetchedAt is { } fetchedAt)
		{
			footer = LocalizedTexts.Resolve(Strings.Widgets.Usage.LastUpdated(LocalizedText.FromLiteral(UsageText.FormatTimestamp(fetchedAt))));
			footerIcon = UiIcons.Info;
			contextLine = context;
		}
		else if (!string.IsNullOrEmpty(resets))
		{
			footer = resets;
			footerIcon = UiIcons.Refresh;
			contextLine = context;
		}
		else
		{
			footer = context;
			footerIcon = context.Length > 0 ? UiIcons.Info : string.Empty;
			contextLine = string.Empty;
		}

		return new TileModel
		{
			Overline = snapshot.ConnectionName,
			Title = metric.Label,
			Value = BigValue(metric),
			Qualifier = Qualifier(metric),
			Footer = footer,
			FooterIcon = footerIcon,
			Context = contextLine,
			HasGauge = fraction is not null,
			Level = fraction ?? 0,
			GaugeColor = gaugeColor,
			ValueColor = !stale && (metric.LimitReached || metric.PercentUsed >= 100m) ? WidgetChrome.ErrorColor : string.Empty,
			Status = stale
				? LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale())
				: metric.LimitReached
					? LocalizedTexts.Resolve(Strings.Widgets.Usage.LimitReached())
					: string.Empty,
			StatusColor = stale ? WidgetChrome.WarningColor : WidgetChrome.ErrorColor
		};
	}

	private void Apply(TileModel model)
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
		_context.Set(model.Context);
		_hasContext.Set(!string.IsNullOrEmpty(model.Context));
		_status.Set(model.Status);
		_showStatus.Set(!string.IsNullOrEmpty(model.Status));
		_statusColor.Set(model.StatusColor);
		_valueColor.Set(model.ValueColor);
		_valueRole.Set(model.ValueRole);
		_hasGauge.Set(model.HasGauge);
		if (model.HasGauge)
		{
			_level.Set(Math.Clamp(model.Level, 0d, 1d));
			_gaugeColor.Set(model.GaugeColor);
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
			Gap = _gap,
			Children =
			[
				Header(),
				new UiStack
				{
					Key = "body",
					Fill = UiValue.Of(true),
					Justify = UiValue.Of(UiComponentJustify.Center),
					Align = UiValue.Of(UiComponentAlignments.Center),
					Children =
					[
						Dial(_fontScale) with { Fill = UiValue.Of(true) }
					]
				},
				Footer(UiComponentAlignments.Center, _fontScale)
			]
		};
	}

	private UiStack Wide()
	{
		var scale = _fontScale * 0.85;
		return new UiStack
		{
			Key = "wide",
			Direction = UiValue.Of(UiComponentDirections.Horizontal),
			Align = UiValue.Of(UiComponentAlignments.Center),
			Gap = UiSize.FromBasis(0.05),
			Children =
			[
				Dial(scale) with { MainSize = UiSize.FromBasis(1) },
				new UiStack
				{
					Key = "details",
					Fill = UiValue.Of(true),
					Direction = UiValue.Of(UiComponentDirections.Vertical),
					Justify = UiValue.Of(UiComponentJustify.Center),
					Align = UiValue.Of(UiComponentAlignments.Start),
					Gap = UiSize.FromBasis(0.015),
					Children =
					[
						OverlineRun(scale, UiComponentAlignments.Start),
						TitleRun(scale, UiComponentAlignments.Start),
						StatusRun(scale, UiComponentAlignments.Start),
						Footer(UiComponentAlignments.Start, scale),
						ContextRun(scale)
					]
				}
			]
		};
	}

	private UiWhen Header()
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
							OverlineRun(_fontScale, UiComponentAlignments.Start),
							TitleRun(_fontScale, UiComponentAlignments.Start)
						]
					},
					StatusRun(_fontScale, UiComponentAlignments.End)
				]
			}
		};
	}

	private UiWhen OverlineRun(double scale, string align)
	{
		return new UiWhen
		{
			Key = "overline-wrap",
			Condition = () => _hasOverline.Value,
			Content = () => Run(
				"overline",
				() => _overline.Value,
				WidgetChrome.TextSize(0.07 * scale, null, 11 * scale),
				UiComponentTextRoles.Muted,
				UiComponentTextWeights.Medium,
				align,
				wrap: false,
				maxLines: 1)
		};
	}

	private UiWhen TitleRun(double scale, string align)
	{
		return new UiWhen
		{
			Key = "title-wrap",
			Condition = () => _hasTitle.Value,
			Content = () => Run(
				"title",
				() => _title.Value,
				WidgetChrome.TextSize(0.1 * scale, 0.4, 14 * scale),
				UiComponentTextRoles.Primary,
				UiComponentTextWeights.SemiBold,
				align,
				wrap: false,
				maxLines: 1)
		};
	}

	private UiWhen StatusRun(double scale, string align)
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
				Justify = UiValue.Of(align == UiComponentAlignments.End ? UiComponentJustify.End : UiComponentJustify.Start),
				Gap = UiSize.FromBasis(0.008 * scale),
				Children =
				[
					new UiIcon
					{
						Key = "status-icon",
						Icon = UiValue.Of(UiIcons.AlertTriangle),
						Size = WidgetChrome.TextSize(0.075 * scale, 0.34, 12 * scale),
						Role = UiValue.Of(UiComponentTextRoles.Primary),
						Color = UiValue.From(() => _statusColor.Value)
					},
					Run(
						"status",
						() => _status.Value,
						WidgetChrome.TextSize(0.07 * scale, 0.34, 11 * scale),
						UiComponentTextRoles.Primary,
						UiComponentTextWeights.Bold,
						align,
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
							Size = WidgetChrome.TextSize(0.068 * scale, 0.5, 10 * scale),
							Role = UiValue.Of(UiComponentTextRoles.Muted)
						}
					},
					Run(
						"footer",
						() => _footer.Value,
						WidgetChrome.TextSize(0.07 * scale, 0.5, 11 * scale),
						UiComponentTextRoles.Muted,
						UiComponentTextWeights.Regular,
						align,
						wrap: false,
						maxLines: 1)
				]
			}
		};
	}

	private UiWhen ContextRun(double scale)
	{
		return new UiWhen
		{
			Key = "context-wrap",
			Condition = () => _hasContext.Value,
			Content = () => Run(
				"context",
				() => _context.Value,
				WidgetChrome.TextSize(0.06 * scale, 0.5, 10 * scale),
				UiComponentTextRoles.Muted,
				UiComponentTextWeights.Regular,
				UiComponentAlignments.Start,
				wrap: false,
				maxLines: 1)
		};
	}

	private UiLayer Dial(double scale)
	{
		return new UiLayer
		{
			Key = "dial",
			Children =
			[
				new UiWhen
				{
					Key = "gauge-wrap",
					Condition = () => _hasGauge.Value,
					Content = () => new UiGauge
					{
						Key = "gauge",
						Fill = UiValue.Of(true),
						Thickness = UiSize.FromBasis(0.105 * scale),
						StartAngle = 0d,
						EndAngle = 360d,
						Level = UiValue.From(() => _level.Value),
						LevelColor = GaugeColor(),
						Fallback = new UiRangeBar
						{
							Key = "bar",
							Thickness = UiSize.FromBasis(0.045 * scale),
							Start = 0d,
							End = UiValue.From(() => _level.Value),
							StartColor = UiValue.From(() => _gaugeColor.Value is { Length: > 0 } fallbackColor ? fallbackColor : WidgetChrome.DefaultAccent),
							EndColor = UiValue.From(() => _gaugeColor.Value is { Length: > 0 } fallbackColor ? fallbackColor : WidgetChrome.DefaultAccent)
						}
					}
				},
				new UiStack
				{
					Key = "centre",
					Fill = UiValue.Of(true),
					Justify = UiValue.Of(UiComponentJustify.Center),
					Align = UiValue.Of(UiComponentAlignments.Center),
					Padding = UiSize.FromBasis(0.11 * scale),
					Gap = UiSize.FromBasis(0.008 * scale),
					Children =
					[
						ValueRun(scale),
						QualifierRun(scale)
					]
				}
			]
		};
	}

	private UiTextRun ValueRun(double scale)
	{
		var run = Run(
			"value",
			() => _value.Value,
			WidgetChrome.TextSize(0.24 * scale, 0.62, 28 * scale),
			UiComponentTextRoles.Primary,
			UiComponentTextWeights.Bold,
			UiComponentAlignments.Center,
			wrap: true,
			maxLines: 2);
		return run with
		{
			Role = UiValue.From(() => _valueRole.Value),
			Color = UiValue.Optional(() => _valueColor.Value is { Length: > 0 } color ? UiValue.Of(color) : UiValue.None<string>())
		};
	}

	private UiWhen QualifierRun(double scale)
	{
		return new UiWhen
		{
			Key = "qualifier-wrap",
			Condition = () => _hasQualifier.Value,
			Content = () => Run(
				"qualifier",
				() => _qualifier.Value,
				WidgetChrome.TextSize(0.078 * scale, 0.4, 12 * scale),
				UiComponentTextRoles.Secondary,
				UiComponentTextWeights.Medium,
				UiComponentAlignments.Center,
				wrap: true,
				maxLines: 2)
		};
	}

	private UiValue<string> GaugeColor()
	{
		return UiValue.Optional(() => _gaugeColor.Value is { Length: > 0 } color ? UiValue.Of(color) : UiValue.None<string>());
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

	internal static string BigValue(MetricSnapshot metric)
	{
		if (metric.IsPercentOnly)
		{
			return UsageText.Percent(metric.PercentUsed!.Value) + "%";
		}

		if (metric.Value is not { } value)
		{
			return LocalizedTexts.Resolve(Strings.Widgets.Usage.NotSupplied());
		}

		var unit = UsageText.UnitOf(metric);
		var number = UsageText.Number(value);
		return unit.Length > 0 ? $"{number} {unit}" : number;
	}

	internal static string Qualifier(MetricSnapshot metric)
	{
		if (metric.IsPercentOnly)
		{
			return LocalizedTexts.Resolve(Strings.Widgets.Usage.UsedWord());
		}

		if (metric.Value is null)
		{
			return string.Empty;
		}

		var unit = UsageText.UnitOf(metric);
		if (metric.Limit is { } limit)
		{
			var key = metric.Direction == MetricDirection.Remaining
				? Strings.Widgets.Usage.RemainingOfLimitShort(LocalizedText.FromLiteral(UsageText.Number(limit)), LocalizedText.FromLiteral(unit))
				: Strings.Widgets.Usage.UsedOfLimitShort(LocalizedText.FromLiteral(UsageText.Number(limit)), LocalizedText.FromLiteral(unit));
			return LocalizedTexts.Resolve(key);
		}

		return LocalizedTexts.Resolve(metric.Direction == MetricDirection.Remaining
			? Strings.Widgets.Usage.RemainingWord()
			: Strings.Widgets.Usage.UsedWord());
	}

	private sealed record TileModel
	{
		public string Overline { get; init; } = string.Empty;

		public string Title { get; init; } = string.Empty;

		public string Value { get; init; } = string.Empty;

		public string Qualifier { get; init; } = string.Empty;

		public string Footer { get; init; } = string.Empty;

		public string FooterIcon { get; init; } = string.Empty;

		public string Context { get; init; } = string.Empty;

		public string Status { get; init; } = string.Empty;

		public string StatusColor { get; init; } = WidgetChrome.WarningColor;

		public string ValueColor { get; init; } = string.Empty;

		public string ValueRole { get; init; } = UiComponentTextRoles.Primary;

		public bool HasGauge { get; init; }

		public double Level { get; init; }

		public string GaugeColor { get; init; } = string.Empty;
	}
}
