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
/// AI Usage Hub Overview: up to eight metrics across connections, drawn either as compact rows with slim
/// bars (default) or as compact rings. The optional selected-total row exists only in the rows layout and
/// is shown only when every selected row is a fresh supplied amount in the same unit, currency, window,
/// scope and direction; it is labelled as a computed sum of the selected rows, and percentages are never
/// added or averaged.
/// </summary>
internal static class UsageBoardWidget
{
	public const string TypeId = "usage-board";
	public const string ShowTotalKey = "showTotal";
	public const string LayoutKey = "layout";
	public const string LayoutRows = "rows";
	public const string LayoutRings = "rings";
	public const string LayoutGraph = "graph";
	public const int MaxRows = 8;

	private const string DataSchema = """
		{
		  "type": "object",
		  "properties": {
		    "layout": { "type": "string" },
		    "row1Connection": { "type": "string" }, "row1Metric": { "type": "string" },
		    "row2Connection": { "type": "string" }, "row2Metric": { "type": "string" },
		    "row3Connection": { "type": "string" }, "row3Metric": { "type": "string" },
		    "row4Connection": { "type": "string" }, "row4Metric": { "type": "string" },
		    "row5Connection": { "type": "string" }, "row5Metric": { "type": "string" },
		    "row6Connection": { "type": "string" }, "row6Metric": { "type": "string" },
		    "row7Connection": { "type": "string" }, "row7Metric": { "type": "string" },
		    "row8Connection": { "type": "string" }, "row8Metric": { "type": "string" },
		    "showTotal": { "type": "boolean" },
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
			Strings.Widgets.Overview.Name(),
			Strings.Widgets.Overview.Description(),
			DefaultData: $$"""{"{{LayoutKey}}":"{{LayoutRows}}","{{ShowTotalKey}}":true}""",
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
		var layout = new UiState<string>(ReadLayout(data));
		var showTotal = new UiState<bool>(
			data.ValueKind != JsonValueKind.Object || !data.TryGetProperty(ShowTotalKey, out var storedTotal) || storedTotal.ValueKind != JsonValueKind.False);
		var flows = new UiState<JsonElement>(WidgetData.Flows(data));

		var children = new List<UiElement>
		{
			new UiChoiceInput
			{
				Key = LayoutKey,
				Label = Strings.Widgets.Overview.Config.Layout(),
				Description = Strings.Widgets.Overview.Config.LayoutDescription(),
				Segmented = UiValue.Of(true),
				Options = UiValue.Of<IReadOnlyList<UiOption>>(
				[
					new UiOption { Value = LayoutRows, Label = Strings.Widgets.Overview.Config.LayoutRows() },
					new UiOption { Value = LayoutRings, Label = Strings.Widgets.Overview.Config.LayoutRings() },
					new UiOption { Value = LayoutGraph, Label = Strings.Widgets.Overview.Config.LayoutGraph() }
				]),
				Binding = Bind.To(layout)
			},
			new UiHeading
			{
				Key = "heading-rows",
				Text = Strings.Widgets.Overview.Config.ItemsHeading()
			}
		};

		for (var row = 1; row <= MaxRows; row++)
		{
			var connectionKey = ConnectionKey(row);
			var metricKey = MetricKey(row);
			var connection = new UiState<string>(WidgetData.ReadString(data, connectionKey) ?? string.Empty);
			var metric = new UiState<string>(WidgetData.ReadString(data, metricKey) ?? string.Empty);
			UiOptionsState? metricOptions = null;

			var connectionPicker = WidgetPickers.Connection(
				connectionKey,
				Strings.Widgets.Overview.Config.ItemConnection(LocalizedText.FromLiteral(row.ToString(CultureInfo.InvariantCulture))),
				Strings.Widgets.Overview.Config.ItemConnectionDescription(),
				connection,
				connections,
				() => metricOptions?.Reload(),
				Strings.Widgets.Tile.Config.NoConnections());

			var metricPicker = WidgetPickers.Metric(
				metricKey,
				Strings.Widgets.Overview.Config.ItemMetric(LocalizedText.FromLiteral(row.ToString(CultureInfo.InvariantCulture))),
				Strings.Widgets.Overview.Config.ItemMetricDescription(),
				connection,
				metric,
				connections,
				snapshots);
			metricOptions = metricPicker.OptionsState;

			children.Add(connectionPicker);
			children.Add(metricPicker);
		}

		children.Add(new UiBooleanInput
		{
			Key = ShowTotalKey,
			Label = Strings.Widgets.Board.Config.ShowTotal(),
			Description = Strings.Widgets.Board.Config.ShowTotalDescription(),
			Binding = Bind.To(showTotal),
			VisibleWhen = UiValue.Of(new UiVisibleWhen
			{
				ParameterName = LayoutKey,
				Values = [LayoutRows],
				SiblingValue = () => layout.Value
			})
		});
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

	/// <summary>The saved layout; unknown or missing values keep the original rows board.</summary>
	public static string ReadLayout(JsonElement data)
	{
		return WidgetData.ReadString(data, LayoutKey) switch
		{
			LayoutRings => LayoutRings,
			LayoutGraph => LayoutGraph,
			_ => LayoutRows
		};
	}

	public static IUsageWidgetController BuildView(
		UiSurface surface,
		Func<Guid, ConnectionSnapshot?> snapshots,
		Func<Guid, ConnectionHistory?>? history = null,
		TimeProvider? time = null,
		Func<Guid, string, string?>? metricLabels = null)
	{
		var data = UiWidgetSurface.Data(surface);
		var layout = ReadLayout(data);
		if (layout == LayoutRings)
		{
			return UsageGaugesWidget.BuildView(surface, snapshots, time, metricLabels);
		}

		if (layout == LayoutGraph)
		{
			return UsageGraphWidget.BuildView(surface, snapshots, history ?? (_ => null), time, metricLabels);
		}

		var appearance = UiWidgetAppearance.Read(data);
		var safeArea = UiWidgetSafeArea.For(surface);
		if (UiWidgetSurface.IsSampleRequested(surface))
		{
			return UsageBoardController.Sample(appearance, safeArea);
		}

		var rows = new List<RowSelection>();
		for (var row = 1; row <= MaxRows; row++)
		{
			var connectionId = WidgetData.ReadGuid(data, ConnectionKey(row));
			var metricId = WidgetData.ReadString(data, MetricKey(row));
			if (connectionId is not null && !string.IsNullOrEmpty(metricId))
			{
				rows.Add(new RowSelection(connectionId.Value, metricId));
			}
		}

		var showTotal = data.ValueKind != JsonValueKind.Object ||
			!data.TryGetProperty(ShowTotalKey, out var stored) ||
			stored.ValueKind != JsonValueKind.False;

		var controller = new UsageBoardController(appearance, safeArea, rows, showTotal, snapshots, time, metricLabels);
		controller.Update();
		return controller;
	}
}

internal sealed record RowSelection(Guid ConnectionId, string MetricId);

/// <summary>The board's rows, the computed total row and their reactive states.</summary>
internal sealed class UsageBoardController : IUsageWidgetController
{
	private readonly UiWidgetAppearanceValues _appearance;
	private readonly UiSize _safeArea;
	private readonly string? _accent;
	private readonly UiValue<string> _fontFace;
	private readonly double _fontScale;
	private readonly IReadOnlyList<RowSelection> _selections;
	private readonly bool _showTotal;
	private readonly Func<Guid, ConnectionSnapshot?>? _snapshots;
	private readonly Func<Guid, string, string?>? _metricLabels;
	private readonly TimeProvider _time;
	private readonly List<RowState> _rows = [];
	private readonly UiState<bool> _totalVisible = new(false);
	private readonly UiState<string> _totalLabel = new(string.Empty);
	private readonly UiState<string> _totalSub = new(string.Empty);
	private readonly UiState<string> _totalValue = new(string.Empty);

	public UsageBoardController(
		UiWidgetAppearanceValues appearance,
		UiSize safeArea,
		IReadOnlyList<RowSelection> selections,
		bool showTotal,
		Func<Guid, ConnectionSnapshot?> snapshots,
		TimeProvider? time = null,
		Func<Guid, string, string?>? metricLabels = null)
	{
		_appearance = appearance;
		_safeArea = safeArea;
		_accent = WidgetChrome.AccentOverride(appearance);
		_fontFace = WidgetChrome.FontFace(appearance);
		_fontScale = WidgetChrome.FontScale(appearance);
		_selections = selections;
		_showTotal = showTotal;
		_snapshots = snapshots;
		_metricLabels = metricLabels;
		_time = time ?? TimeProvider.System;
		Root = BuildRoot();
	}

	private UsageBoardController(
		UiWidgetAppearanceValues appearance,
		UiSize safeArea,
		IReadOnlyList<RowState> sampleRows)
	{
		_appearance = appearance;
		_safeArea = safeArea;
		_accent = WidgetChrome.AccentOverride(appearance);
		_fontFace = WidgetChrome.FontFace(appearance);
		_fontScale = WidgetChrome.FontScale(appearance);
		_selections = [];
		_totalLabel.Set(string.Empty);
		_showTotal = false;
		_snapshots = null;
		_metricLabels = null;
		_time = TimeProvider.System;
		_rows.AddRange(sampleRows);
		Root = BuildRoot();
	}

	public UiElement Root { get; }

	public static UsageBoardController Sample(UiWidgetAppearanceValues appearance, UiSize safeArea)
	{
		var rows = new List<RowState>
		{
			new(0),
			new(1),
			new(2)
		};
		var connection = LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.Connection());
		rows[0].Set(
			LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.RollingLabel()),
			$"{connection} · {LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.RollingContext())}",
			LocalizedTexts.Resolve(Strings.Widgets.Usage.PercentUsed(LocalizedText.FromLiteral("42"))),
			string.Empty,
			barFraction: 0.42,
			barColor: WidgetChrome.AccentOverride(appearance) ?? WidgetChrome.DefaultAccent);
		rows[1].Set(
			LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.WeeklyLabel()),
			$"{connection} · {LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.WeeklyContext())}",
			LocalizedTexts.Resolve(Strings.Widgets.Usage.PercentUsed(LocalizedText.FromLiteral("18"))),
			string.Empty,
			barFraction: 0.18,
			barColor: WidgetChrome.AccentOverride(appearance) ?? WidgetChrome.DefaultAccent);
		rows[2].Set(
			LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.MonthlyLabel()),
			$"{connection} · {LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.MonthlyContext())}",
			LocalizedTexts.Resolve(Strings.Widgets.Usage.UsedOfLimit(LocalizedText.FromLiteral("12.5"), LocalizedText.FromLiteral("100"), LocalizedText.FromLiteral("USD"))),
			string.Empty,
			barFraction: 0.125,
			barColor: WidgetChrome.AccentOverride(appearance) ?? WidgetChrome.DefaultAccent);
		return new UsageBoardController(appearance, safeArea, rows);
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
			var row = _rows[index];
			UpdateRow(row, selection, _snapshots(selection.ConnectionId));
		}

		UpdateTotal();
	}

	public void Dispose()
	{
	}

	private void UpdateRow(RowState row, RowSelection selection, ConnectionSnapshot? snapshot)
	{
		var label = WidgetChrome.MetricLabel(snapshot, selection.ConnectionId, selection.MetricId, _metricLabels, row.LastLabel);
		if (snapshot is null)
		{
			row.Set(
				label,
				selection.ConnectionId.ToString("N")[..8],
				LocalizedTexts.Resolve(Strings.Widgets.Tile.NotConfigured()),
				string.Empty);
			return;
		}

		if (snapshot.Status == ConnectionStatus.NeverFetched)
		{
			row.Set(label, snapshot.ConnectionName, LocalizedTexts.Resolve(Strings.Widgets.Tile.Waiting()), string.Empty);
			return;
		}

		if (snapshot.Status == ConnectionStatus.Error)
		{
			var failure = UsageText.FailureTitle(snapshot.Failure);
			var detail = string.IsNullOrEmpty(snapshot.FailureMessage)
				? snapshot.ConnectionName
				: $"{snapshot.ConnectionName} · {snapshot.FailureMessage}";
			row.Set(label, detail, failure, WidgetChrome.ErrorColor, alertColor: WidgetChrome.ErrorColor);
			return;
		}

		var stale = snapshot.Status == ConnectionStatus.Stale;
		var metric = snapshot.FindMetric(selection.MetricId);
		if (metric is null)
		{
			var sub = stale
				? $"{snapshot.ConnectionName} · {LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale())}"
				: snapshot.ConnectionName;
			row.Set(
				label,
				sub,
				LocalizedTexts.Resolve(Strings.Widgets.Usage.NotSupplied()),
				string.Empty,
				alertColor: stale ? WidgetChrome.WarningColor : null);
			return;
		}

		var context = UsageText.ContextLine(metric);
		var now = _time.GetUtcNow();
		var resetsIn = stale ? string.Empty : UsageText.ResetsInLine(metric, now);
		var parts = new List<string> { snapshot.ConnectionName };
		if (resetsIn.Length > 0)
		{
			parts.Add(resetsIn);
		}

		if (!string.IsNullOrEmpty(context))
		{
			parts.Add(context);
		}

		var left = string.Join(" · ", parts);
		if (stale)
		{
			var updated = snapshot.FetchedAt is { } at
				? LocalizedTexts.Resolve(Strings.Widgets.Usage.LastUpdated(LocalizedText.FromLiteral(UsageText.FormatTimestamp(at))))
				: LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale());
			left = $"{snapshot.ConnectionName} · {LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale())} · {updated}";
		}

		var value = UsageText.ValueText(metric);
		var stateColor = WidgetChrome.StateColor(metric.PercentUsed, metric.LimitReached, stale);
		var valueColor = stale
			? WidgetChrome.WarningColor
			: metric.LimitReached || metric.PercentUsed >= 100m ? WidgetChrome.ErrorColor : string.Empty;
		var barFraction = UsageText.BarFraction(metric);
		var barColor = stateColor.Length > 0 ? stateColor : _accent ?? WidgetChrome.DefaultAccent;
		var alertColor = valueColor.Length > 0 ? valueColor : null;
		row.Set(metric.Label, left, value, valueColor, barFraction, barColor, alertColor);
	}

	private void UpdateTotal()
	{
		if (!_showTotal)
		{
			_totalVisible.Set(false);
			return;
		}

		var contributions = new List<MetricSnapshot>();
		var seen = new HashSet<(Guid ConnectionId, string MetricId)>();
		foreach (var selection in _selections)
		{
			if (!seen.Add((selection.ConnectionId, selection.MetricId)))
			{
				continue;
			}

			var snapshot = _snapshots!(selection.ConnectionId);
			if (snapshot is not { Status: ConnectionStatus.Ok } ||
				snapshot.FindMetric(selection.MetricId) is not { } metric ||
				metric.Value is null ||
				metric.IsPercentOnly)
			{
				_totalVisible.Set(false);
				return;
			}

			contributions.Add(metric);
		}

		if (contributions.Count < 2)
		{
			_totalVisible.Set(false);
			return;
		}

		var first = contributions[0];
		foreach (var metric in contributions.Skip(1))
		{
			if (!string.Equals(metric.Unit, first.Unit, StringComparison.Ordinal) ||
				!string.Equals(metric.Currency ?? string.Empty, first.Currency ?? string.Empty, StringComparison.Ordinal) ||
				!string.Equals(metric.WindowLabel ?? string.Empty, first.WindowLabel ?? string.Empty, StringComparison.Ordinal) ||
				!string.Equals(metric.Scope ?? string.Empty, first.Scope ?? string.Empty, StringComparison.Ordinal) ||
				metric.Direction != first.Direction)
			{
				_totalVisible.Set(false);
				return;
			}
		}

		var sum = contributions.Aggregate(0m, (total, metric) => total + metric.Value!.Value);
		var unit = UsageText.UnitOf(first);
		var unitText = unit.Length > 0 ? $" {unit}" : string.Empty;
		var valueText = first.Direction == MetricDirection.Remaining
			? LocalizedTexts.Resolve(Strings.Widgets.Usage.TotalRemaining(LocalizedText.FromLiteral(UsageText.Number(sum)), LocalizedText.FromLiteral(unitText)))
			: LocalizedTexts.Resolve(Strings.Widgets.Usage.TotalUsed(LocalizedText.FromLiteral(UsageText.Number(sum)), LocalizedText.FromLiteral(unitText)));

		_totalLabel.Set(LocalizedTexts.Resolve(Strings.Widgets.Board.TotalLabel()));
		_totalSub.Set(LocalizedTexts.Resolve(Strings.Widgets.Board.TotalSub(LocalizedText.FromLiteral(contributions.Count.ToString(CultureInfo.InvariantCulture)))));
		_totalValue.Set(valueText);
		_totalVisible.Set(true);
	}

	private UiElement BuildRoot()
	{
		if (_rows.Count == 0 && _selections.Count == 0)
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
						Text = Strings.Widgets.Board.Empty(),
						Size = WidgetChrome.TextSize(0.09 * _fontScale, 0.8, 13 * _fontScale),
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

		while (_rows.Count < _selections.Count)
		{
			_rows.Add(new RowState(_rows.Count));
		}

		var rowScale = _fontScale * (_selections.Count switch
		{
			<= 2 => 1d,
			<= 5 => 0.93d,
			_ => 0.86d
		});
		var children = new List<UiElement>();
		foreach (var row in _rows)
		{
			children.Add(row.Build(_fontFace, rowScale));
		}

		children.Add(TotalRow(_fontFace, rowScale));

		var board = new UiStack
		{
			Key = "root",
			Fill = UiValue.Of(true),
			Direction = UiValue.Of(UiComponentDirections.Vertical),
			Background = WidgetChrome.OptionalBackground(_appearance),
			Padding = _safeArea,
			Gap = UiSize.Capped(0.022, 3),
			Children = children
		};

		return WithLabel(board);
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

	private UiWhen TotalRow(UiValue<string> fontFace, double scale)
	{
		return new UiWhen
		{
			Key = "total-wrap",
			Condition = () => _totalVisible.Value,
			Content = () => new UiStack
			{
				Key = "total",
				Direction = UiValue.Of(UiComponentDirections.Horizontal),
				Justify = UiValue.Of(UiComponentJustify.SpaceBetween),
				Align = UiValue.Of(UiComponentAlignments.Center),
				Gap = UiSize.FromBasis(0.02),
				Padding = UiSize.FromBasis(0.02),
				Children =
				[
					new UiStack
					{
						Key = "total-left",
						Fill = UiValue.Of(true),
						Direction = UiValue.Of(UiComponentDirections.Vertical),
						Gap = UiSize.FromBasis(0.004),
						Children =
						[
							new UiStack
							{
								Key = "total-heading",
								Direction = UiValue.Of(UiComponentDirections.Horizontal),
								Align = UiValue.Of(UiComponentAlignments.Center),
								Gap = UiSize.FromBasis(0.012 * scale),
								Children =
								[
									new UiIcon
									{
										Key = "total-icon",
										Icon = UiValue.Of(UiIcons.Chart),
										Size = WidgetChrome.TextSize(0.085 * scale, 0.5, 12 * scale),
										Role = UiValue.Of(UiComponentTextRoles.Muted)
									},
									new UiTextRun
									{
										Key = "total-label",
										Text = UiText.From(() => _totalLabel.Value),
										Size = WidgetChrome.TextSize(0.09 * scale, 0.5, 13 * scale),
										Weight = UiValue.Of(UiComponentTextWeights.Bold),
										Role = UiValue.Of(UiComponentTextRoles.Primary),
										MaxLines = UiValue.Of(1),
										Wrap = UiValue.Of(false),
										FontFace = fontFace
									}
								]
							},
							new UiTextRun
							{
								Key = "total-sub",
								Text = UiText.From(() => _totalSub.Value),
								Size = WidgetChrome.TextSize(0.064 * scale, 0.5, 10 * scale),
								Role = UiValue.Of(UiComponentTextRoles.Secondary),
								MaxLines = UiValue.Of(2),
								Wrap = UiValue.Of(true),
								FontFace = fontFace
							}
						]
					},
					new UiTextRun
					{
						Key = "total-value",
						Text = UiText.From(() => _totalValue.Value),
						Size = WidgetChrome.TextSize(0.105 * scale, 0.5, 17 * scale),
						Weight = UiValue.Of(UiComponentTextWeights.Bold),
						Role = UiValue.Of(UiComponentTextRoles.Primary),
						Align = UiValue.Of(UiComponentAlignments.End),
						MaxLines = UiValue.Of(2),
						Wrap = UiValue.Of(true),
						FontFace = fontFace
					}
				]
			}
		};
	}

	private sealed class RowState
	{
		private readonly UiState<string> _label = new(string.Empty);
		private readonly UiState<string> _sub = new(string.Empty);
		private readonly UiState<string> _value = new(string.Empty);
		private readonly UiState<string> _valueColor = new(string.Empty);
		private readonly UiState<bool> _hasBar = new(false);
		private readonly UiState<double> _barEnd = new(0);
		private readonly UiState<string> _barColor = new(WidgetChrome.DefaultAccent);
		private readonly UiState<bool> _hasAlert = new(false);
		private readonly UiState<string> _alertColor = new(WidgetChrome.ErrorColor);

		public RowState(int index)
		{
			Index = index;
		}

		public int Index { get; }

		public string LastLabel { get; private set; } = string.Empty;

		public void Set(string label, string sub, string value, string valueColor, double? barFraction = null, string? barColor = null, string? alertColor = null)
		{
			_label.Set(label);
			if (!string.IsNullOrEmpty(label))
			{
				LastLabel = label;
			}

			_sub.Set(sub);
			_value.Set(value);
			_valueColor.Set(valueColor);
			_hasAlert.Set(!string.IsNullOrEmpty(alertColor));
			if (!string.IsNullOrEmpty(alertColor))
			{
				_alertColor.Set(alertColor);
			}

			_hasBar.Set(barFraction is not null);
			if (barFraction is { } fraction)
			{
				_barEnd.Set(Math.Clamp(fraction, 0d, 1d));
				_barColor.Set(barColor ?? WidgetChrome.DefaultAccent);
			}
		}

		public UiStack Build(UiValue<string> fontFace, double scale)
		{
			var value = new UiTextRun
			{
				Key = $"row-{Index}-value",
				Text = UiText.From(() => _value.Value),
				Size = WidgetChrome.TextSize(0.09 * scale, 0.5, 13 * scale),
				Weight = UiValue.Of(UiComponentTextWeights.SemiBold),
				Role = UiValue.Of(UiComponentTextRoles.Primary),
				Color = UiValue.Optional(() => _valueColor.Value is { Length: > 0 } color ? UiValue.Of(color) : UiValue.None<string>()),
				Align = UiValue.Of(UiComponentAlignments.End),
				MaxLines = UiValue.Of(2),
				Wrap = UiValue.Of(true),
				FontFace = fontFace
			};

			return new UiStack
			{
				Key = $"row-{Index}",
				Fill = UiValue.Of(true),
				Direction = UiValue.Of(UiComponentDirections.Vertical),
				Justify = UiValue.Of(UiComponentJustify.Center),
				Gap = UiSize.FromBasis(0.012),
				Children =
				[
					new UiStack
					{
						Key = $"row-{Index}-line",
						Direction = UiValue.Of(UiComponentDirections.Horizontal),
						Justify = UiValue.Of(UiComponentJustify.SpaceBetween),
						Align = UiValue.Of(UiComponentAlignments.Center),
						Gap = UiSize.FromBasis(0.025),
						Children =
						[
							new UiStack
							{
								Key = $"row-{Index}-left",
								Fill = UiValue.Of(true),
								Direction = UiValue.Of(UiComponentDirections.Vertical),
								Gap = UiSize.FromBasis(0.004),
								Children =
								[
									new UiStack
									{
										Key = $"row-{Index}-heading",
										Direction = UiValue.Of(UiComponentDirections.Horizontal),
										Align = UiValue.Of(UiComponentAlignments.Center),
										Gap = UiSize.FromBasis(0.008 * scale),
										Children =
										[
											new UiWhen
											{
												Key = $"row-{Index}-alert-wrap",
												Condition = () => _hasAlert.Value,
												Content = () => new UiIcon
												{
													Key = $"row-{Index}-alert",
													Icon = UiValue.Of(UiIcons.AlertTriangle),
													Size = WidgetChrome.TextSize(0.078 * scale, 0.5, 11 * scale),
													Role = UiValue.Of(UiComponentTextRoles.Primary),
													Color = UiValue.From(() => _alertColor.Value)
												}
											},
											new UiTextRun
											{
												Key = $"row-{Index}-label",
												Text = UiText.From(() => _label.Value),
												Size = WidgetChrome.TextSize(0.085 * scale, 0.5, 13 * scale),
												Weight = UiValue.Of(UiComponentTextWeights.SemiBold),
												Role = UiValue.Of(UiComponentTextRoles.Primary),
												MaxLines = UiValue.Of(1),
												Wrap = UiValue.Of(false),
												FontFace = fontFace
											}
										]
									},
									new UiTextRun
									{
										Key = $"row-{Index}-sub",
										Text = UiText.From(() => _sub.Value),
										Size = WidgetChrome.TextSize(0.062 * scale, 0.5, 10 * scale),
										Role = UiValue.Of(UiComponentTextRoles.Secondary),
										MaxLines = UiValue.Of(1),
										Wrap = UiValue.Of(false),
										FontFace = fontFace
									}
								]
							},
							value
						]
					},
					new UiWhen
					{
						Key = $"row-{Index}-bar-wrap",
						Condition = () => _hasBar.Value,
						Content = () => new UiRangeBar
						{
							Key = $"row-{Index}-bar",
							Thickness = UiSize.FromBasis(0.028, 0.22),
							Start = UiValue.Of(0d),
							End = UiValue.From(() => _barEnd.Value),
							StartColor = UiValue.From(() => _barColor.Value),
							EndColor = UiValue.From(() => _barColor.Value)
						}
					}
				]
			};
		}
	}
}
