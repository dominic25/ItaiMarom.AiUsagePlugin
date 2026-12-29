using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Sdk.Ui;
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
/// Graph layout of the AI Usage Hub Overview widget: up to eight metrics across connections as small
/// line charts of plugin-recorded percentage history. For Used-direction metrics with a documented
/// window and a future reset the chart appends a clearly labelled linear end-of-period projection.
/// </summary>
internal static class UsageGraphWidget
{
	public const int MaxItems = 8;

	public static UsageGraphController BuildView(
		UiSurface surface,
		Func<Guid, ConnectionSnapshot?> snapshots,
		Func<Guid, ConnectionHistory?> history,
		TimeProvider? time = null)
	{
		var data = UiWidgetSurface.Data(surface);
		var appearance = UiWidgetAppearance.Read(data);
		var safeArea = UiWidgetSafeArea.For(surface);
		if (UiWidgetSurface.IsSampleRequested(surface))
		{
			return UsageGraphController.Sample(appearance, safeArea);
		}

		var rows = new List<RowSelection>();
		for (var row = 1; row <= MaxItems; row++)
		{
			var connectionId = WidgetData.ReadGuid(data, UsageBoardWidget.ConnectionKey(row));
			var metricId = WidgetData.ReadString(data, UsageBoardWidget.MetricKey(row));
			if (connectionId is not null && !string.IsNullOrEmpty(metricId))
			{
				rows.Add(new RowSelection(connectionId.Value, metricId));
			}
		}

		var controller = new UsageGraphController(appearance, safeArea, rows, snapshots, history, time);
		controller.Update();
		return controller;
	}
}

/// <summary>The graph grid's reactive states, root tree and update logic.</summary>
internal sealed class UsageGraphController : IUsageWidgetController
{
	private readonly UiWidgetAppearanceValues _appearance;
	private readonly UiSize _safeArea;
	private readonly string? _accent;
	private readonly UiValue<string> _fontFace;
	private readonly double _fontScale;
	private readonly IReadOnlyList<RowSelection> _selections;
	private readonly Func<Guid, ConnectionSnapshot?>? _snapshots;
	private readonly Func<Guid, ConnectionHistory?>? _history;
	private readonly TimeProvider _time;
	private readonly List<GraphCell> _cells = [];

	public UsageGraphController(
		UiWidgetAppearanceValues appearance,
		UiSize safeArea,
		IReadOnlyList<RowSelection> selections,
		Func<Guid, ConnectionSnapshot?> snapshots,
		Func<Guid, ConnectionHistory?> history,
		TimeProvider? time = null)
	{
		_appearance = appearance;
		_safeArea = safeArea;
		_accent = WidgetChrome.AccentOverride(appearance);
		_fontFace = WidgetChrome.FontFace(appearance);
		_fontScale = WidgetChrome.FontScale(appearance);
		_selections = selections;
		_snapshots = snapshots;
		_history = history;
		_time = time ?? TimeProvider.System;
		for (var index = 0; index < selections.Count; index++)
		{
			_cells.Add(new GraphCell(index));
		}

		Root = BuildRoot();
	}

	private UsageGraphController(UiWidgetAppearanceValues appearance, UiSize safeArea, List<GraphCell> sampleCells)
	{
		_appearance = appearance;
		_safeArea = safeArea;
		_accent = WidgetChrome.AccentOverride(appearance);
		_fontFace = WidgetChrome.FontFace(appearance);
		_fontScale = WidgetChrome.FontScale(appearance);
		_selections = [];
		_snapshots = null;
		_history = null;
		_time = TimeProvider.System;
		_cells = sampleCells;
		Root = BuildRoot();
	}

	public UiElement Root { get; }

	public static UsageGraphController Sample(UiWidgetAppearanceValues appearance, UiSize safeArea)
	{
		var accent = WidgetChrome.AccentOverride(appearance) ?? string.Empty;
		var footer = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Footer());
		var cells = new List<GraphCell>
		{
			SampleCell(
				0,
				LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.RollingLabel()),
				"42%",
				LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Qualifier()),
				footer,
				[0.18, 0.25, 0.34, 0.42, 0.6],
				accent),
			SampleCell(
				1,
				LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.WeeklyLabel()),
				"18%",
				LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Qualifier()),
				footer,
				[0.06, 0.1, 0.18, 0.24],
				accent),
			SampleCell(
				2,
				LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.MonthlyLabel()),
				"12.5 of 100 USD",
				LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Qualifier()),
				footer,
				[0.03, 0.05, 0.08, 0.125, 0.2],
				accent),
			SampleCell(
				3,
				LocalizedTexts.Resolve(Strings.Widgets.Gauges.Sample.FourthLabel()),
				"65%",
				LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Qualifier()),
				footer,
				[0.4, 0.5, 0.65, 0.72],
				accent)
		};

		cells[0].SetProjection(Text(Strings.Widgets.Graph.Projected(LocalizedText.FromLiteral("60"))), string.Empty);
		cells[1].SetProjection(Text(Strings.Widgets.Graph.Projected(LocalizedText.FromLiteral("24"))), string.Empty);
		cells[2].SetProjection(Text(Strings.Widgets.Graph.Projected(LocalizedText.FromLiteral("20"))), string.Empty);
		cells[3].SetProjection(Text(Strings.Widgets.Graph.Projected(LocalizedText.FromLiteral("72"))), string.Empty);
		return new UsageGraphController(appearance, safeArea, cells);
	}

	private static GraphCell SampleCell(int index, string label, string value, string qualifier, string footer, double[] points, string accent)
	{
		var cell = new GraphCell(index);
		cell.Set(
			label,
			value,
			qualifier,
			footer,
			UiIcons.Refresh,
			hasChart: true,
			points,
			accent,
			string.Empty,
			alertColor: null);
		return cell;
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
			UpdateCell(_cells[index], selection, _snapshots(selection.ConnectionId), _history?.Invoke(selection.ConnectionId));
		}
	}

	public void Dispose()
	{
	}

	private void UpdateCell(GraphCell cell, RowSelection selection, ConnectionSnapshot? snapshot, ConnectionHistory? history)
	{
		if (snapshot is null)
		{
			cell.Set(
				selection.MetricId,
				Text(Strings.Widgets.Tile.NotConfigured()),
				string.Empty,
				string.Empty,
				string.Empty,
				hasChart: false,
				[],
				string.Empty,
				string.Empty,
				alertColor: null);
			cell.SetPlaceholder(string.Empty);
			cell.SetProjection(string.Empty, string.Empty);
			return;
		}

		if (snapshot.Status == ConnectionStatus.NeverFetched)
		{
			cell.Set(
				snapshot.ConnectionName,
				Text(Strings.Widgets.Tile.Waiting()),
				string.Empty,
				string.Empty,
				string.Empty,
				hasChart: false,
				[],
				string.Empty,
				string.Empty,
				alertColor: null);
			cell.SetPlaceholder(string.Empty);
			cell.SetProjection(string.Empty, string.Empty);
			return;
		}

		if (snapshot.Status == ConnectionStatus.Error)
		{
			cell.Set(
				snapshot.ConnectionName,
				UsageText.FailureTitle(snapshot.Failure),
				string.Empty,
				snapshot.FailureMessage ?? string.Empty,
				string.Empty,
				hasChart: false,
				[],
				string.Empty,
				WidgetChrome.ErrorColor,
				alertColor: WidgetChrome.ErrorColor);
			cell.SetPlaceholder(string.Empty);
			cell.SetProjection(string.Empty, string.Empty);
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
				Text(Strings.Widgets.Usage.NotSupplied()),
				stale ? Text(Strings.Widgets.Usage.Stale()) : string.Empty,
				footer,
				stale ? UiIcons.Info : string.Empty,
				hasChart: false,
				[],
				string.Empty,
				stale ? WidgetChrome.WarningColor : string.Empty,
				alertColor: stale ? WidgetChrome.WarningColor : null);
			cell.SetPlaceholder(string.Empty);
			cell.SetProjection(string.Empty, string.Empty);
			return;
		}

		var now = _time.GetUtcNow();
		var stateColor = WidgetChrome.StateColor(metric.PercentUsed, metric.LimitReached, stale);
		var historyPercentages = HistoryPercentages(metric, history);
		var currentPercent = CurrentPercent(metric);
		var points = historyPercentages
			.TakeLast(24)
			.Select(percent => Math.Clamp((double)percent, 0d, 100d) / 100d)
			.ToList();
		if (points.Count == 0 && currentPercent is { } current)
		{
			points.Add(Math.Clamp((double)current, 0d, 100d) / 100d);
		}

		var projection = stale ? null : UsageForecast.Project(metric, now);
		if (projection is not null)
		{
			points.Add(Math.Clamp(projection.ProjectedPercent, 0d, 100d) / 100d);
		}

		var hasPercent = currentPercent is not null || historyPercentages.Count > 0;
		var hasChart = hasPercent && points.Count >= 2;

		string footerText;
		string footerIcon;
		if (stale && snapshot.FetchedAt is { } fetchedAt)
		{
			var updated = LocalizedTexts.Resolve(Strings.Widgets.Usage.LastUpdated(LocalizedText.FromLiteral(UsageText.FormatTimestamp(fetchedAt))));
			footerText = LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale()) + " · " + updated;
			footerIcon = UiIcons.Info;
		}
		else
		{
			var resets = UsageText.ResetsInLine(metric, now);
			if (resets.Length > 0)
			{
				footerText = resets;
				footerIcon = UiIcons.Refresh;
			}
			else
			{
				footerText = UsageText.ContextLine(metric);
				footerIcon = footerText.Length > 0 ? UiIcons.Info : string.Empty;
			}
		}

		var chartColor = stateColor.Length > 0 ? stateColor : _accent ?? string.Empty;
		var valueColor = !stale && (metric.LimitReached || metric.PercentUsed >= 100m) ? WidgetChrome.ErrorColor : string.Empty;
		var alertColor = stateColor.Length > 0 ? stateColor : null;
		var value = UsageText.ValueText(metric);
		cell.Set(
			metric.Label,
			value,
			string.Empty,
			footerText,
			footerIcon,
			hasChart,
			points,
			chartColor,
			valueColor,
			alertColor);

		if (!hasPercent)
		{
			cell.SetPlaceholder(Text(Strings.Widgets.Graph.NoPercent()));
		}
		else if (!hasChart)
		{
			cell.SetPlaceholder(Text(Strings.Widgets.Graph.Collecting()));
		}
		else
		{
			cell.SetPlaceholder(string.Empty);
		}

		if (projection is not null)
		{
			var text = Text(Strings.Widgets.Graph.Projected(LocalizedText.FromLiteral(UsageText.Percent((decimal)projection.ProjectedPercent))));
			var color = projection.ReachesLimit
				? WidgetChrome.ErrorColor
				: projection.ProjectedPercent >= (double)WidgetChrome.WarningPercent ? WidgetChrome.WarningColor : string.Empty;
			cell.SetProjection(text, color);
		}
		else
		{
			cell.SetProjection(string.Empty, string.Empty);
		}
	}

	private static decimal? CurrentPercent(MetricSnapshot metric)
	{
		if (metric.PercentUsed is { } percent)
		{
			return percent;
		}

		return metric.Direction == MetricDirection.Remaining &&
			metric.Value is { } value &&
			metric.Limit is { } limit &&
			limit > 0m
				? value / limit * 100m
				: null;
	}

	private static List<decimal> HistoryPercentages(MetricSnapshot metric, ConnectionHistory? history)
	{
		var metricHistory = history?.Metrics.FirstOrDefault(item => string.Equals(item.Id, metric.Id, StringComparison.Ordinal));
		if (metricHistory is null)
		{
			return [];
		}

		var values = new List<decimal>();
		foreach (var sample in metricHistory.Samples)
		{
			decimal? percent = metric.Direction == MetricDirection.Remaining
				? sample.Value is { } value && sample.Limit is { } limit && limit > 0m
					? value / limit * 100m
					: null
				: sample.PercentUsed ?? (sample.Value is { } used && sample.Limit is { } total && total > 0m
					? MetricSnapshot.PercentFrom(used, total)
					: null);
			if (percent is not null)
			{
				values.Add(percent.Value);
			}
		}

		return values;
	}

	private static string Text(LocalizedString value)
	{
		return LocalizedTexts.Resolve(value);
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
						Text = Strings.Widgets.Graph.Empty(),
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
			3 => 0.86d,
			4 => 0.8d,
			<= 6 => 0.68d,
			_ => 0.58d
		});
		var columns = count switch
		{
			1 => 1,
			2 => 2,
			3 => 3,
			4 => 2,
			<= 6 => 3,
			_ => 4
		};
		var rows = new List<UiElement>();
		var rowIndex = 0;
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
					cells.Add(new UiStack { Key = $"cell-spacer-{rowIndex}-{offset}", Fill = UiValue.Of(true) });
				}
			}

			rows.Add(new UiStack
			{
				Key = $"grid-row-{rowIndex}",
				Fill = UiValue.Of(true),
				Direction = UiValue.Of(UiComponentDirections.Horizontal),
				Align = UiValue.Of(UiComponentAlignments.Stretch),
				Gap = UiSize.FromBasis(0.025),
				Children = cells
			});
			rowIndex++;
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

	private sealed class GraphCell
	{
		private readonly int _index;
		private readonly UiState<string> _label = new(string.Empty);
		private readonly UiState<string> _value = new(string.Empty);
		private readonly UiState<string> _footer = new(string.Empty);
		private readonly UiState<string> _footerIcon = new(string.Empty);
		private readonly UiState<string> _valueColor = new(string.Empty);
		private readonly UiState<string> _chartColor = new(string.Empty);
		private readonly UiState<IReadOnlyList<double>> _points = new([]);
		private readonly UiState<bool> _hasChart = new(false);
		private readonly UiState<bool> _hasFooter = new(false);
		private readonly UiState<bool> _hasAlert = new(false);
		private readonly UiState<string> _alertColor = new(WidgetChrome.WarningColor);
		private readonly UiState<string> _placeholder = new(string.Empty);
		private readonly UiState<string> _projection = new(string.Empty);
		private readonly UiState<string> _projectionColor = new(string.Empty);

		public GraphCell(int index)
		{
			_index = index;
		}

		public void Set(
			string label,
			string value,
			string qualifier,
			string footer,
			string footerIcon,
			bool hasChart,
			IReadOnlyList<double> points,
			string chartColor,
			string valueColor,
			string? alertColor)
		{
			_label.Set(label);
			_value.Set(qualifier.Length > 0 ? value + " " + qualifier : value);
			_footer.Set(footer);
			_hasFooter.Set(!string.IsNullOrEmpty(footer));
			_footerIcon.Set(footerIcon);
			_hasAlert.Set(!string.IsNullOrEmpty(alertColor));
			if (!string.IsNullOrEmpty(alertColor))
			{
				_alertColor.Set(alertColor);
			}

			_valueColor.Set(valueColor);
			_hasChart.Set(hasChart);
			if (hasChart)
			{
				_points.Set(points);
				_chartColor.Set(chartColor);
			}
		}

		public void SetPlaceholder(string text)
		{
			_placeholder.Set(text);
		}

		public void SetProjection(string text, string color)
		{
			_projection.Set(text);
			_projectionColor.Set(color);
		}

		public UiStack Build(UiValue<string> fontFace, double scale)
		{
			var chart = new UiWhen
			{
				Key = $"chart-wrap-{_index}",
				Condition = () => _hasChart.Value,
				Content = () => new UiChart
				{
					Key = $"chart-{_index}",
					Fill = UiValue.Of(true),
					Points = UiValue.From(() => _points.Value),
					Color = UiValue.Optional(() => _chartColor.Value is { Length: > 0 } color ? UiValue.Of(color) : UiValue.None<string>()),
					Thickness = UiSize.Capped(0.02 * scale, 3)
				}
			};

			var children = new List<UiElement>
			{
				new UiTextRun
				{
					Key = $"label-{_index}",
					Text = UiText.From(() => _label.Value),
					Size = WidgetChrome.TextSize(0.07 * scale, 0.45, 12 * scale),
					Weight = UiValue.Of(UiComponentTextWeights.SemiBold),
					Role = UiValue.Of(UiComponentTextRoles.Primary),
					MaxLines = UiValue.Of(1),
					Wrap = UiValue.Of(false),
					FontFace = fontFace
				},
				new UiTextRun
				{
					Key = $"value-{_index}",
					Text = UiText.From(() => _value.Value),
					Size = WidgetChrome.TextSize(0.062 * scale, 0.42, 11 * scale),
					Weight = UiValue.Of(UiComponentTextWeights.Bold),
					Role = UiValue.Of(UiComponentTextRoles.Primary),
					Color = UiValue.Optional(() => _valueColor.Value is { Length: > 0 } color ? UiValue.Of(color) : UiValue.None<string>()),
					MaxLines = UiValue.Of(1),
					Wrap = UiValue.Of(false),
					FontFace = fontFace
				},
				chart,
				new UiWhen
				{
					Key = $"placeholder-wrap-{_index}",
					Condition = () => _placeholder.Value.Length > 0,
					Content = () => new UiTextRun
					{
						Key = $"placeholder-{_index}",
						Text = UiText.From(() => _placeholder.Value),
						Size = WidgetChrome.TextSize(0.058 * scale, 0.45, 10 * scale),
						Role = UiValue.Of(UiComponentTextRoles.Muted),
						Align = UiValue.Of(UiComponentAlignments.Center),
						Wrap = UiValue.Of(true),
						MaxLines = UiValue.Of(2),
						FontFace = fontFace
					}
				},
				new UiWhen
				{
					Key = $"projection-wrap-{_index}",
					Condition = () => _projection.Value.Length > 0,
					Content = () => new UiTextRun
					{
						Key = $"projection-{_index}",
						Text = UiText.From(() => _projection.Value),
						Size = WidgetChrome.TextSize(0.058 * scale, 0.45, 10 * scale),
						Weight = UiValue.Of(UiComponentTextWeights.SemiBold),
						Role = UiValue.Of(UiComponentTextRoles.Secondary),
						Color = UiValue.Optional(() => _projectionColor.Value is { Length: > 0 } color ? UiValue.Of(color) : UiValue.None<string>()),
						MaxLines = UiValue.Of(1),
						Wrap = UiValue.Of(false),
						FontFace = fontFace
					}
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
						Justify = UiValue.Of(UiComponentJustify.Start),
						Gap = UiSize.FromBasis(0.008 * scale),
						Children =
						[
							new UiWhen
							{
								Key = $"footer-icon-wrap-{_index}",
								Condition = () => _hasFooter.Value && _footerIcon.Value.Length > 0,
								Content = () => new UiIcon
								{
									Key = $"footer-icon-{_index}",
									Icon = UiValue.From(() => _footerIcon.Value),
									Size = WidgetChrome.TextSize(0.058 * scale, 0.5, 9 * scale),
									Role = UiValue.Of(UiComponentTextRoles.Muted)
								}
							},
							new UiTextRun
							{
								Key = $"footer-{_index}",
								Text = UiText.From(() => _footer.Value),
								Size = WidgetChrome.TextSize(0.056 * scale, 0.5, 10 * scale),
								Role = UiValue.Of(UiComponentTextRoles.Muted),
								MaxLines = UiValue.Of(1),
								Wrap = UiValue.Of(false),
								FontFace = fontFace
							}
						]
					}
				},
				new UiWhen
				{
					Key = $"alert-wrap-{_index}",
					Condition = () => _hasAlert.Value,
					Content = () => new UiIcon
					{
						Key = $"alert-icon-{_index}",
						Icon = UiValue.Of(UiIcons.AlertTriangle),
						Size = WidgetChrome.TextSize(0.06 * scale, 0.5, 9 * scale),
						Role = UiValue.Of(UiComponentTextRoles.Primary),
						Color = UiValue.From(() => _alertColor.Value)
					}
				}
			};

			return new UiStack
			{
				Key = $"cell-{_index}",
				Fill = UiValue.Of(true),
				Direction = UiValue.Of(UiComponentDirections.Vertical),
				Align = UiValue.Of(UiComponentAlignments.Stretch),
				Gap = UiSize.FromBasis(0.008 * scale),
				Children = children
			};
		}
	}
}
