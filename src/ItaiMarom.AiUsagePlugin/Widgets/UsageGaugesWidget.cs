using System.Globalization;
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
/// AI Usage Hub · Gauges: up to four metrics as compact ring gauges in one tile. A ring is drawn only when
/// the provider supplied a percentage or a used value with a limit; errors replace the number and a stale
/// value keeps an explicit stale marker with its timestamp.
/// </summary>
internal static class UsageGaugesWidget
{
	public const string TypeId = "usage-gauges";
	public const int MaxItems = 4;

	private const string DataSchema = """
		{
		  "type": "object",
		  "properties": {
		    "row1Connection": { "type": "string" }, "row1Metric": { "type": "string" },
		    "row2Connection": { "type": "string" }, "row2Metric": { "type": "string" },
		    "row3Connection": { "type": "string" }, "row3Metric": { "type": "string" },
		    "row4Connection": { "type": "string" }, "row4Metric": { "type": "string" },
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

	public static string ConnectionKey(int row) => $"row{row}Connection";

	public static string MetricKey(int row) => $"row{row}Metric";

	public static WidgetTypeDescriptor Descriptor()
	{
		return new WidgetTypeDescriptor(
			TypeId,
			Strings.Widgets.Gauges.Name(),
			Strings.Widgets.Gauges.Description(),
			DefaultData: "{}",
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
		var flows = new UiState<JsonElement>(WidgetData.Flows(data));
		var children = new List<UiElement>
		{
			new UiHeading
			{
				Key = "heading-gauges",
				Text = Strings.Widgets.Gauges.Config.Heading()
			}
		};

		for (var row = 1; row <= MaxItems; row++)
		{
			var connectionKey = ConnectionKey(row);
			var metricKey = MetricKey(row);
			var connection = new UiState<string>(WidgetData.ReadString(data, connectionKey) ?? string.Empty);
			var metric = new UiState<string>(WidgetData.ReadString(data, metricKey) ?? string.Empty);
			UiOptionsState? metricOptions = null;

			var connectionPicker = WidgetPickers.Connection(
				connectionKey,
				Strings.Widgets.Gauges.Config.RowConnection(LocalizedText.FromLiteral(row.ToString(CultureInfo.InvariantCulture))),
				Strings.Widgets.Gauges.Config.RowConnectionDescription(),
				connection,
				connections,
				() => metricOptions?.Reload(),
				Strings.Widgets.Tile.Config.NoConnections());
			var metricPicker = WidgetPickers.Metric(
				metricKey,
				Strings.Widgets.Gauges.Config.RowMetric(LocalizedText.FromLiteral(row.ToString(CultureInfo.InvariantCulture))),
				Strings.Widgets.Gauges.Config.RowMetricDescription(),
				connection,
				metric,
				connections);
			metricOptions = metricPicker.OptionsState;

			children.Add(connectionPicker);
			children.Add(metricPicker);
		}

		children.Add(UiWidgetAppearance.Section(data, UiWidgetAppearanceFields.All));

		return new UiWidgetConfiguration
		{
			Key = "root",
			Properties = new UiWidgetProperties
			{
				Key = "properties",
				Children = children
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

	public static UsageGaugesController BuildView(UiSurface surface, Func<Guid, ConnectionSnapshot?> snapshots, TimeProvider? time = null)
	{
		var data = UiWidgetSurface.Data(surface);
		var appearance = UiWidgetAppearance.Read(data);
		var safeArea = UiWidgetSafeArea.For(surface);
		if (UiWidgetSurface.IsSampleRequested(surface))
		{
			return UsageGaugesController.Sample(appearance, safeArea);
		}

		var rows = new List<RowSelection>();
		for (var row = 1; row <= MaxItems; row++)
		{
			var connectionId = WidgetData.ReadGuid(data, ConnectionKey(row));
			var metricId = WidgetData.ReadString(data, MetricKey(row));
			if (connectionId is not null && !string.IsNullOrEmpty(metricId))
			{
				rows.Add(new RowSelection(connectionId.Value, metricId));
			}
		}

		var controller = new UsageGaugesController(appearance, safeArea, rows, snapshots, time);
		controller.Update();
		return controller;
	}
}

/// <summary>The gauges grid's reactive states, root tree and update logic.</summary>
internal sealed class UsageGaugesController : IDisposable
{
	private readonly UiWidgetAppearanceValues _appearance;
	private readonly UiSize _safeArea;
	private readonly string? _accent;
	private readonly UiValue<string> _fontFace;
	private readonly double _fontScale;
	private readonly IReadOnlyList<RowSelection> _selections;
	private readonly Func<Guid, ConnectionSnapshot?>? _snapshots;
	private readonly TimeProvider _time;
	private readonly List<GaugeCell> _cells = [];

	public UsageGaugesController(
		UiWidgetAppearanceValues appearance,
		UiSize safeArea,
		IReadOnlyList<RowSelection> selections,
		Func<Guid, ConnectionSnapshot?> snapshots,
		TimeProvider? time = null)
	{
		_appearance = appearance;
		_safeArea = safeArea;
		_accent = WidgetChrome.AccentOverride(appearance);
		_fontFace = WidgetChrome.FontFace(appearance);
		_fontScale = WidgetChrome.FontScale(appearance);
		_selections = selections;
		_snapshots = snapshots;
		_time = time ?? TimeProvider.System;
		for (var index = 0; index < selections.Count; index++)
		{
			_cells.Add(new GaugeCell(index));
		}

		Root = BuildRoot();
	}

	private UsageGaugesController(UiWidgetAppearanceValues appearance, UiSize safeArea, List<GaugeCell> sampleCells)
	{
		_appearance = appearance;
		_safeArea = safeArea;
		_accent = WidgetChrome.AccentOverride(appearance);
		_fontFace = WidgetChrome.FontFace(appearance);
		_fontScale = WidgetChrome.FontScale(appearance);
		_selections = [];
		_snapshots = null;
		_time = TimeProvider.System;
		_cells = sampleCells;
		Root = BuildRoot();
	}

	public UiElement Root { get; }

	public static UsageGaugesController Sample(UiWidgetAppearanceValues appearance, UiSize safeArea)
	{
		var accent = WidgetChrome.AccentOverride(appearance);
		var cells = new List<GaugeCell>
		{
			new(0),
			new(1),
			new(2),
			new(3)
		};
		var footer = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Footer());
		var used = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Qualifier());
		cells[0].Set(
			LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.RollingLabel()),
			"42%",
			used,
			footer,
			UiIcons.Refresh,
			hasGauge: true,
			level: 0.42,
			gaugeColor: accent ?? string.Empty,
			valueColor: string.Empty,
			alertColor: null);
		cells[1].Set(
			LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.WeeklyLabel()),
			"18%",
			used,
			footer,
			UiIcons.Refresh,
			hasGauge: true,
			level: 0.18,
			gaugeColor: accent ?? string.Empty,
			valueColor: string.Empty,
			alertColor: null);
		cells[2].Set(
			LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.MonthlyLabel()),
			"7%",
			used,
			footer,
			UiIcons.Refresh,
			hasGauge: true,
			level: 0.07,
			gaugeColor: accent ?? string.Empty,
			valueColor: string.Empty,
			alertColor: null);
		cells[3].Set(
			LocalizedTexts.Resolve(Strings.Widgets.Gauges.Sample.FourthLabel()),
			"65%",
			used,
			footer,
			UiIcons.Refresh,
			hasGauge: true,
			level: 0.65,
			gaugeColor: accent ?? string.Empty,
			valueColor: string.Empty,
			alertColor: null);
		return new UsageGaugesController(appearance, safeArea, cells);
	}

	public void Update()
	{
		if (_snapshots is null)
		{
			return;
		}

		for (var index = 0; index < _selections.Count; index++)
		{
			var selection = _selections[index];
			UpdateCell(_cells[index], selection, _snapshots(selection.ConnectionId));
		}
	}

	public void Dispose()
	{
	}

	private void UpdateCell(GaugeCell cell, RowSelection selection, ConnectionSnapshot? snapshot)
	{
		if (snapshot is null)
		{
			cell.Set(
				selection.MetricId,
				LocalizedTexts.Resolve(Strings.Widgets.Tile.NotConfigured()),
				string.Empty,
				string.Empty,
				string.Empty,
				hasGauge: false,
				level: 0,
				gaugeColor: string.Empty,
				valueColor: string.Empty,
				alertColor: null);
			return;
		}

		if (snapshot.Status == ConnectionStatus.NeverFetched)
		{
			cell.Set(
				snapshot.ConnectionName,
				LocalizedTexts.Resolve(Strings.Widgets.Gauges.Waiting()),
				string.Empty,
				string.Empty,
				string.Empty,
				hasGauge: false,
				level: 0,
				gaugeColor: string.Empty,
				valueColor: string.Empty,
				alertColor: null);
			return;
		}

		if (snapshot.Status == ConnectionStatus.Error)
		{
			var detail = string.IsNullOrEmpty(snapshot.FailureMessage) ? string.Empty : snapshot.FailureMessage;
			cell.Set(
				snapshot.ConnectionName,
				UsageText.FailureTitle(snapshot.Failure),
				string.Empty,
				detail,
				string.Empty,
				hasGauge: false,
				level: 0,
				gaugeColor: string.Empty,
				valueColor: WidgetChrome.ErrorColor,
				alertColor: WidgetChrome.ErrorColor);
			return;
		}

		var stale = snapshot.Status == ConnectionStatus.Stale;
		var metric = snapshot.FindMetric(selection.MetricId);
		if (metric is null)
		{
			var footer = stale && snapshot.FetchedAt is { } oldAt
				? LocalizedTexts.Resolve(Strings.Widgets.Usage.LastUpdated(LocalizedText.FromLiteral(UsageText.FormatTimestamp(oldAt))))
				: string.Empty;
			cell.Set(
				selection.MetricId,
				LocalizedTexts.Resolve(Strings.Widgets.Usage.NotSupplied()),
				stale ? LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale()) : string.Empty,
				footer,
				stale ? UiIcons.Info : string.Empty,
				hasGauge: false,
				level: 0,
				gaugeColor: string.Empty,
				valueColor: stale ? WidgetChrome.WarningColor : string.Empty,
				alertColor: stale ? WidgetChrome.WarningColor : null);
			return;
		}

		var now = _time.GetUtcNow();
		var fraction = UsageText.BarFraction(metric);
		var stateColor = WidgetChrome.StateColor(metric.PercentUsed, metric.LimitReached, stale);
		var resets = UsageText.ResetsInLine(metric, now);
		var context = UsageText.ContextLine(metric);
		string footerText;
		string footerIcon;
		if (stale && snapshot.FetchedAt is { } fetchedAt)
		{
			var updated = LocalizedTexts.Resolve(Strings.Widgets.Usage.LastUpdated(LocalizedText.FromLiteral(UsageText.FormatTimestamp(fetchedAt))));
			footerText = LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale()) + " · " + updated;
			footerIcon = UiIcons.Info;
		}
		else if (!string.IsNullOrEmpty(resets))
		{
			footerText = resets;
			footerIcon = UiIcons.Refresh;
		}
		else
		{
			footerText = context;
			footerIcon = context.Length > 0 ? UiIcons.Info : string.Empty;
		}

		var valueColor = !stale && (metric.LimitReached || metric.PercentUsed >= 100m) ? WidgetChrome.ErrorColor : string.Empty;
		var alertColor = stateColor.Length > 0 ? stateColor : null;
		cell.Set(
			metric.Label,
			UsageTileController.BigValue(metric),
			UsageTileController.Qualifier(metric),
			footerText,
			footerIcon,
			hasGauge: fraction is not null,
			level: fraction ?? 0,
			gaugeColor: stateColor.Length > 0 ? stateColor : _accent ?? string.Empty,
			valueColor: valueColor,
			alertColor: alertColor);
	}

	private UiElement BuildRoot()
	{
		if (_cells.Count == 0)
		{
			var empty = new UiStack
			{
				Key = "root",
				Fill = UiValue.Of(true),
				Background = WidgetChrome.OptionalBackground(_appearance),
				Justify = UiValue.Of(UiComponentJustify.Center),
				Align = UiValue.Of(UiComponentAlignments.Center),
				Gap = UiSize.FromBasis(0.02),
				Padding = _safeArea,
				Children =
				[
					new UiIcon
					{
						Key = "empty-icon",
						Icon = UiValue.Of(UiIcons.Chart),
						Size = WidgetChrome.TextSize(0.16 * _fontScale, 0.4, 28 * _fontScale),
						Role = UiValue.Of(UiComponentTextRoles.Muted)
					},
					new UiTextRun
					{
						Key = "empty",
						Text = Strings.Widgets.Gauges.Empty(),
						Size = WidgetChrome.TextSize(0.08 * _fontScale, 0.8, 13 * _fontScale),
						Weight = UiValue.Of(UiComponentTextWeights.Medium),
						Role = UiValue.Of(UiComponentTextRoles.Muted),
						Align = UiValue.Of(UiComponentAlignments.Center),
						Wrap = UiValue.Of(true),
						MaxLines = UiValue.Of(3),
						FontFace = _fontFace
					}
				]
			};
			return WithLabel(empty);
		}

		var count = _cells.Count;
		var cellScale = _fontScale * (count switch
		{
			1 => 1d,
			2 => 0.94d,
			3 => 0.82d,
			_ => 0.74d
		});
		var columns = count == 1 ? 1 : 2;
		var rows = new List<UiElement>();
		for (var start = 0; start < count; start += columns)
		{
			var cells = new List<UiElement>();
			for (var offset = 0; offset < columns; offset++)
			{
				var index = start + offset;
				if (index < count)
				{
					cells.Add(_cells[index].Build(_fontFace, cellScale));
				}
				else
				{
					cells.Add(new UiStack { Key = $"cell-spacer-{offset}", Fill = UiValue.Of(true) });
				}
			}

			rows.Add(new UiStack
			{
				Key = $"grid-row-{start / columns}",
				Fill = UiValue.Of(true),
				Direction = UiValue.Of(UiComponentDirections.Horizontal),
				Align = UiValue.Of(UiComponentAlignments.Stretch),
				Gap = UiSize.FromBasis(0.025),
				Children = cells
			});
		}

		var grid = new UiStack
		{
			Key = "root",
			Fill = UiValue.Of(true),
			Direction = UiValue.Of(UiComponentDirections.Vertical),
			Background = WidgetChrome.OptionalBackground(_appearance),
			Padding = _safeArea,
			Gap = UiSize.FromBasis(0.02),
			Children = rows
		};
		return WithLabel(grid);
	}

	private UiElement WithLabel(UiElement content)
	{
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

	private sealed class GaugeCell
	{
		private readonly int _index;
		private readonly UiState<string> _label = new(string.Empty);
		private readonly UiState<string> _value = new(string.Empty);
		private readonly UiState<string> _qualifier = new(string.Empty);
		private readonly UiState<string> _footer = new(string.Empty);
		private readonly UiState<string> _footerIcon = new(string.Empty);
		private readonly UiState<string> _valueColor = new(string.Empty);
		private readonly UiState<string> _gaugeColor = new(string.Empty);
		private readonly UiState<double> _level = new(0);
		private readonly UiState<bool> _hasGauge = new(false);
		private readonly UiState<bool> _hasQualifier = new(false);
		private readonly UiState<bool> _hasFooter = new(false);
		private readonly UiState<bool> _hasAlert = new(false);
		private readonly UiState<string> _alertColor = new(WidgetChrome.WarningColor);

		public GaugeCell(int index)
		{
			_index = index;
		}

		public void Set(
			string label,
			string value,
			string qualifier,
			string footer,
			string footerIcon,
			bool hasGauge,
			double level,
			string gaugeColor,
			string valueColor,
			string? alertColor)
		{
			_label.Set(label);
			_value.Set(value);
			_qualifier.Set(qualifier);
			_hasQualifier.Set(!string.IsNullOrEmpty(qualifier));
			_footer.Set(footer);
			_hasFooter.Set(!string.IsNullOrEmpty(footer));
			_footerIcon.Set(footerIcon);
			_hasAlert.Set(!string.IsNullOrEmpty(alertColor));
			if (!string.IsNullOrEmpty(alertColor))
			{
				_alertColor.Set(alertColor);
			}

			_valueColor.Set(valueColor);
			_hasGauge.Set(hasGauge);
			if (hasGauge)
			{
				_level.Set(Math.Clamp(level, 0d, 1d));
				_gaugeColor.Set(gaugeColor);
			}
		}

		public UiStack Build(UiValue<string> fontFace, double scale)
		{
			var gauge = new UiLayer
			{
				Key = $"dial-{_index}",
				Fill = UiValue.Of(true),
				Children =
				[
					new UiWhen
					{
						Key = $"gauge-wrap-{_index}",
						Condition = () => _hasGauge.Value,
						Content = () => new UiGauge
						{
							Key = $"gauge-{_index}",
							Fill = UiValue.Of(true),
							Thickness = UiSize.FromBasis(0.06 * scale),
							StartAngle = 0d,
							EndAngle = 360d,
							Level = UiValue.From(() => _level.Value),
							LevelColor = UiValue.Optional(() => _gaugeColor.Value is { Length: > 0 } color ? UiValue.Of(color) : UiValue.None<string>())
						}
					},
					new UiStack
					{
						Key = $"centre-{_index}",
						Fill = UiValue.Of(true),
						Justify = UiValue.Of(UiComponentJustify.Center),
						Align = UiValue.Of(UiComponentAlignments.Center),
						Padding = UiSize.FromBasis(0.09 * scale),
						Gap = UiSize.FromBasis(0.004 * scale),
						Children =
						[
							new UiTextRun
							{
								Key = $"value-{_index}",
								Text = UiText.From(() => _value.Value),
								Size = WidgetChrome.TextSize(0.2 * scale, 0.62, 26 * scale),
								Weight = UiValue.Of(UiComponentTextWeights.Bold),
								Role = UiValue.Of(UiComponentTextRoles.Primary),
								Color = UiValue.Optional(() => _valueColor.Value is { Length: > 0 } color ? UiValue.Of(color) : UiValue.None<string>()),
								Align = UiValue.Of(UiComponentAlignments.Center),
								Wrap = UiValue.Of(true),
								MaxLines = UiValue.Of(2),
								FontFace = fontFace
							},
							new UiWhen
							{
								Key = $"qualifier-wrap-{_index}",
								Condition = () => _hasQualifier.Value,
								Content = () => new UiTextRun
								{
									Key = $"qualifier-{_index}",
									Text = UiText.From(() => _qualifier.Value),
									Size = WidgetChrome.TextSize(0.06 * scale, 0.4, 11 * scale),
									Role = UiValue.Of(UiComponentTextRoles.Secondary),
									Weight = UiValue.Of(UiComponentTextWeights.Medium),
									Align = UiValue.Of(UiComponentAlignments.Center),
									MaxLines = UiValue.Of(2),
									Wrap = UiValue.Of(true),
									FontFace = fontFace
								}
							}
						]
					}
				]
			};

			var footerChildren = new List<UiElement>
			{
				new UiWhen
				{
					Key = $"footer-icon-wrap-{_index}",
					Condition = () => _hasFooter.Value && _footerIcon.Value.Length > 0,
					Content = () => new UiIcon
					{
						Key = $"footer-icon-{_index}",
						Icon = UiValue.From(() => _footerIcon.Value),
						Size = WidgetChrome.TextSize(0.06 * scale, 0.5, 9 * scale),
						Role = UiValue.Of(UiComponentTextRoles.Muted)
					}
				},
				new UiTextRun
				{
					Key = $"footer-{_index}",
					Text = UiText.From(() => _footer.Value),
					Size = WidgetChrome.TextSize(0.058 * scale, 0.5, 10 * scale),
					Role = UiValue.Of(UiComponentTextRoles.Muted),
					Align = UiValue.Of(UiComponentAlignments.Center),
					MaxLines = UiValue.Of(1),
					Wrap = UiValue.Of(false),
					FontFace = fontFace
				}
			};

			return new UiStack
			{
				Key = $"cell-{_index}",
				Fill = UiValue.Of(true),
				Direction = UiValue.Of(UiComponentDirections.Vertical),
				Align = UiValue.Of(UiComponentAlignments.Center),
				Gap = UiSize.FromBasis(0.008 * scale),
				Children =
				[
					gauge,
					new UiStack
					{
						Key = $"label-row-{_index}",
						Direction = UiValue.Of(UiComponentDirections.Horizontal),
						Align = UiValue.Of(UiComponentAlignments.Center),
						Justify = UiValue.Of(UiComponentJustify.Center),
						Gap = UiSize.FromBasis(0.008 * scale),
						Children =
						[
							new UiWhen
							{
								Key = $"alert-wrap-{_index}",
								Condition = () => _hasAlert.Value,
								Content = () => new UiIcon
								{
									Key = $"alert-icon-{_index}",
									Icon = UiValue.Of(UiIcons.AlertTriangle),
									Size = WidgetChrome.TextSize(0.065 * scale, 0.5, 10 * scale),
									Role = UiValue.Of(UiComponentTextRoles.Primary),
									Color = UiValue.From(() => _alertColor.Value)
								}
							},
							new UiTextRun
							{
								Key = $"label-{_index}",
								Text = UiText.From(() => _label.Value),
								Size = WidgetChrome.TextSize(0.068 * scale, 0.5, 11 * scale),
								Weight = UiValue.Of(UiComponentTextWeights.SemiBold),
								Role = UiValue.Of(UiComponentTextRoles.Primary),
								Align = UiValue.Of(UiComponentAlignments.Center),
								MaxLines = UiValue.Of(1),
								Wrap = UiValue.Of(false),
								FontFace = fontFace
							}
						]
					},
					new UiWhen
					{
						Key = $"footer-wrap-{_index}",
						Condition = () => _hasFooter.Value,
						Content = () => new UiStack
						{
							Key = $"footer-row-{_index}",
							Direction = UiValue.Of(UiComponentDirections.Horizontal),
							Align = UiValue.Of(UiComponentAlignments.Center),
							Justify = UiValue.Of(UiComponentJustify.Center),
							Gap = UiSize.FromBasis(0.008 * scale),
							Children = footerChildren
						}
					}
				]
			};
		}
	}
}
