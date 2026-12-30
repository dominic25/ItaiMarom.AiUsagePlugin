using System.Globalization;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Config;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using MacroDeck.Ui.Widgets;

namespace ItaiMarom.AiUsagePlugin.Widgets;

/// <summary>
/// Graph layout of the AI Usage Hub Overview widget: one combined chart plotting up to eight metrics
/// across connections on a shared real date/time axis spanning the selected metrics' current reset
/// windows (window start to reset), each series in its own colour from plugin-recorded percentage
/// history inside that window. For Used-direction metrics with a documented window and a future
/// reset, a dashed segment marks the labelled linear end-of-period projection from now to that
/// metric's reset.
/// </summary>
internal static class UsageGraphWidget
{
	public const int MaxItems = 8;

	// Chart scaffolding is neutral grey so it reads on the dark and light reader themes; series keep
	// their own data colours and amber/red stay reserved for data states.
	internal const string GridColor = "#4a5364";

	internal const string AxisColor = "#778296";

	// Categorical series colours. Amber and red stay reserved for data states.
	internal static readonly string[] Palette =
	[
		"#38bdf8",
		"#34d399",
		"#a78bfa",
		"#f472b6",
		"#22d3ee",
		"#818cf8",
		"#2dd4bf",
		"#c084fc"
	];

	public static UsageGraphController BuildView(
		UiSurface surface,
		Func<Guid, ConnectionSnapshot?> snapshots,
		Func<Guid, ConnectionHistory?> history,
		TimeProvider? time = null,
		Func<Guid, string, string?>? metricLabels = null)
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

		var controller = new UsageGraphController(appearance, safeArea, rows, snapshots, history, time, metricLabels);
		controller.Update();
		return controller;
	}
}

/// <summary>The combined graph's reactive states, root tree and update logic.</summary>
internal sealed class UsageGraphController : IUsageWidgetController
{
	private readonly UiWidgetAppearanceValues _appearance;
	private readonly UiSize _safeArea;
	private readonly double _fontScale;
	private readonly UiValue<string> _fontFace;
	private readonly IReadOnlyList<RowSelection> _selections;
	private readonly Func<Guid, ConnectionSnapshot?>? _snapshots;
	private readonly Func<Guid, ConnectionHistory?>? _history;
	private readonly Func<Guid, string, string?>? _metricLabels;
	private readonly TimeProvider _time;
	private readonly List<GraphSeries> _series = [];
	private readonly UiState<string> _placeholder = new(string.Empty);
	private readonly UiState<string> _axisCaption = new(string.Empty);
	private readonly UiState<string>[] _axisLabels =
	[
		new(string.Empty),
		new(string.Empty),
		new(string.Empty),
		new(string.Empty),
		new(string.Empty)
	];

	public UsageGraphController(
		UiWidgetAppearanceValues appearance,
		UiSize safeArea,
		IReadOnlyList<RowSelection> selections,
		Func<Guid, ConnectionSnapshot?> snapshots,
		Func<Guid, ConnectionHistory?> history,
		TimeProvider? time = null,
		Func<Guid, string, string?>? metricLabels = null)
	{
		_appearance = appearance;
		_safeArea = safeArea;
		_fontScale = WidgetChrome.FontScale(appearance);
		_fontFace = WidgetChrome.FontFace(appearance);
		_selections = selections;
		_snapshots = snapshots;
		_history = history;
		_metricLabels = metricLabels;
		_time = time ?? TimeProvider.System;
		for (var index = 0; index < selections.Count; index++)
		{
			_series.Add(new GraphSeries(index));
		}

		Root = BuildRoot();
	}

	private UsageGraphController(
		UiWidgetAppearanceValues appearance,
		UiSize safeArea,
		List<GraphSeries> sampleSeries,
		IReadOnlyList<PreparedSeries> samplePrepared)
	{
		_appearance = appearance;
		_safeArea = safeArea;
		_fontScale = WidgetChrome.FontScale(appearance);
		_fontFace = WidgetChrome.FontFace(appearance);
		_selections = [];
		_snapshots = null;
		_history = null;
		_metricLabels = null;
		_time = TimeProvider.System;
		_series = sampleSeries;
		Root = BuildRoot();
		ApplyPlots(samplePrepared);
	}

	public UiElement Root { get; }

	public static UsageGraphController Sample(UiWidgetAppearanceValues appearance, UiSize safeArea)
	{
		var now = TimeProvider.System.GetUtcNow();
		var labels = new[]
		{
			LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.RollingLabel()),
			LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.WeeklyLabel()),
			LocalizedTexts.Resolve(Strings.Widgets.Board.Sample.MonthlyLabel()),
			LocalizedTexts.Resolve(Strings.Widgets.Gauges.Sample.FourthLabel())
		};
		var values = new[] { "42%", "18%", "12.5 of 100 USD", "65%" };
		var qualifier = LocalizedTexts.Resolve(Strings.Widgets.Tile.Sample.Qualifier());
		var samples = new (double[] Percent, double[] Hours, double ResetHours, double WindowHours, double Projected)[]
		{
			([18, 25, 34, 42], [-1.6, -1.1, -0.5], 3, 5, 60),
			([6, 10, 14, 18], [-60, -36, -12], 96, 168, 24),
			([3, 5, 8, 12.5], [-192, -96, -24], 480, 720, 20),
			([40, 50, 65, 65], [-12, -8, -4], 10, 24, 72)
		};
		var series = new List<GraphSeries>();
		var prepared = new List<PreparedSeries>();
		for (var index = 0; index < samples.Length; index++)
		{
			var sample = samples[index];
			var resetAt = now.AddHours(sample.ResetHours);
			var item = new PreparedSeries
			{
				HasPercent = true,
				HasWindow = true,
				ResetAt = resetAt,
				WindowStart = now.AddHours(sample.ResetHours - sample.WindowHours)
			};
			for (var point = 0; point < sample.Hours.Length; point++)
			{
				item.History.Add(new GraphPoint(now.AddHours(sample.Hours[point]), ToY(sample.Percent[point])));
			}

			var currentY = ToY(sample.Percent[^1]);
			item.Live = new GraphPoint(now, currentY);
			item.Projection = (new GraphPoint(now, currentY), new GraphPoint(resetAt, ToY(sample.Projected)));
			var projection = LocalizedTexts.Resolve(Strings.Widgets.Graph.Projected(
				LocalizedText.FromLiteral(UsageText.Percent((decimal)sample.Projected))));
			item.Legend = $"{labels[index]}: {values[index]} {qualifier} · {projection}";
			prepared.Add(item);
			series.Add(new GraphSeries(index));
		}

		return new UsageGraphController(appearance, safeArea, series, prepared);
	}

	public void Update()
	{
		if (_snapshots is null)
		{
			return;
		}

		var now = _time.GetUtcNow();
		var prepared = new PreparedSeries[_selections.Count];
		var anyPercent = false;
		var anyWindow = false;
		var anyWaiting = false;
		var anyFailed = false;
		for (var index = 0; index < _selections.Count; index++)
		{
			var selection = _selections[index];
			var item = PrepareSeries(_series[index], selection, _snapshots(selection.ConnectionId), _history?.Invoke(selection.ConnectionId), now);
			prepared[index] = item;
			anyPercent |= item.HasPercent;
			anyWindow |= item.HasWindow;
			anyWaiting |= item.Waiting;
			anyFailed |= item.Failed;
		}

		var anyPath = ApplyPlots(prepared);
		_placeholder.Set(anyPath
			? string.Empty
			: anyFailed
				? LocalizedTexts.Resolve(Strings.Widgets.Graph.Failed())
				: anyWaiting
					? LocalizedTexts.Resolve(Strings.Widgets.Tile.Waiting())
					: !anyPercent
						? LocalizedTexts.Resolve(Strings.Widgets.Graph.NoPercent())
						: !anyWindow
							? LocalizedTexts.Resolve(Strings.Widgets.Graph.NoWindow())
							: LocalizedTexts.Resolve(Strings.Widgets.Graph.Collecting()));
	}

	public void Dispose()
	{
	}

	private PreparedSeries PrepareSeries(
		GraphSeries series,
		RowSelection selection,
		ConnectionSnapshot? snapshot,
		ConnectionHistory? history,
		DateTimeOffset now)
	{
		var prepared = new PreparedSeries();
		var label = WidgetChrome.MetricLabel(snapshot, selection.ConnectionId, selection.MetricId, _metricLabels, series.LastLabel);
		series.SetLabel(label);
		if (snapshot is null)
		{
			prepared.Legend = $"{label}: {Text(Strings.Widgets.Tile.NotConfigured())}";
			return prepared;
		}

		if (snapshot.Status == ConnectionStatus.NeverFetched)
		{
			prepared.Legend = $"{label}: {Text(Strings.Widgets.Tile.Waiting())} · {snapshot.ConnectionName}";
			prepared.Waiting = true;
			return prepared;
		}

		if (snapshot.Status == ConnectionStatus.Error)
		{
			var line = $"{label} · {snapshot.ConnectionName}: {UsageText.FailureTitle(snapshot.Failure)}";
			if (!string.IsNullOrWhiteSpace(snapshot.FailureMessage))
			{
				line += " · " + snapshot.FailureMessage;
			}

			prepared.Legend = line;
			prepared.LegendColor = WidgetChrome.ErrorColor;
			prepared.Failed = true;
			return prepared;
		}

		var stale = snapshot.Status == ConnectionStatus.Stale;
		var metric = snapshot.FindMetric(selection.MetricId);
		if (metric is null)
		{
			prepared.Legend = stale
				? $"{label}: {Text(Strings.Widgets.Usage.NotSupplied())} · {Text(Strings.Widgets.Usage.Stale())}"
				: $"{label}: {Text(Strings.Widgets.Usage.NotSupplied())}";
			prepared.LegendColor = stale ? WidgetChrome.WarningColor : string.Empty;
			return prepared;
		}

		series.SetLabel(metric.Label);
		var currentPercent = CurrentPercent(metric);
		var historyPercentages = HistoryPercentages(metric, history);
		prepared.HasPercent = currentPercent is not null || historyPercentages.Count > 0;
		var window = WindowOf(metric);
		prepared.HasWindow = window is not null;
		var legend = $"{metric.Label}: {UsageText.ValueText(metric)}";
		if (window is not { } windowValue)
		{
			prepared.Legend = legend + " · " + Text(Strings.Widgets.Graph.NoWindow());
			return prepared;
		}

		var (start, end) = windowValue;
		var projection = stale ? null : UsageForecast.Project(metric, now);
		if (prepared.HasPercent)
		{
			prepared.ResetAt = end;
			prepared.WindowStart = start;
			foreach (var sample in historyPercentages)
			{
				prepared.History.Add(new GraphPoint(sample.At, ToY((double)sample.Percent)));
			}

			DateTimeOffset? observedAt = stale ? snapshot.FetchedAt : now;
			if (currentPercent is { } current && observedAt is { } pointAt)
			{
				prepared.Live = new GraphPoint(pointAt, ToY((double)current));
			}

			if (projection is not null && currentPercent is { } projectedCurrent && now >= start && now < end)
			{
				prepared.Projection = (
					new GraphPoint(now, ToY((double)projectedCurrent)),
					new GraphPoint(projection.ResetsAt, ToY(projection.ProjectedPercent)));
			}
		}

		// Footer details: reset countdown or context, then the labelled projection.
		var footer = stale && snapshot.FetchedAt is { } fetchedAt
			? LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale()) + " · " +
				LocalizedTexts.Resolve(Strings.Widgets.Usage.LastUpdated(LocalizedText.FromLiteral(UsageText.FormatTimestamp(fetchedAt))))
			: UsageText.ResetsInLine(metric, now);
		if (footer.Length == 0 && !stale)
		{
			footer = UsageText.ContextLine(metric);
		}

		if (footer.Length > 0)
		{
			legend += " · " + footer;
		}

		var color = stale
			? WidgetChrome.WarningColor
			: metric.LimitReached || metric.PercentUsed >= 100m
				? WidgetChrome.ErrorColor
				: string.Empty;
		if (projection is not null)
		{
			var projectedText = LocalizedTexts.Resolve(Strings.Widgets.Graph.Projected(LocalizedText.FromLiteral(UsageText.Percent((decimal)projection.ProjectedPercent))));
			legend += " · " + projectedText;
			if (color.Length == 0)
			{
				color = projection.ReachesLimit
					? WidgetChrome.ErrorColor
					: projection.ProjectedPercent >= (double)WidgetChrome.WarningPercent ? WidgetChrome.WarningColor : string.Empty;
			}
		}

		prepared.Legend = legend;
		prepared.LegendColor = color;
		prepared.CollectingIfEmpty = prepared.HasPercent;
		return prepared;
	}

	private bool ApplyPlots(IReadOnlyList<PreparedSeries> prepared)
	{
		var domain = FindDomain(prepared);
		if (domain is { } bounds)
		{
			UpdateAxisLabels(bounds.Start, bounds.End);
		}
		else
		{
			foreach (var label in _axisLabels)
			{
				label.Set(string.Empty);
			}

			_axisCaption.Set(string.Empty);
		}

		var anyPath = false;
		for (var index = 0; index < _series.Count; index++)
		{
			var item = prepared[index];
			var historyPath = string.Empty;
			var projectionPath = string.Empty;
			if (domain is { } plotBounds &&
				item.HasPercent &&
				item.HasWindow &&
				item.WindowStart is { } windowStart &&
				item.ResetAt is { } windowEnd &&
				windowEnd > windowStart)
			{
				historyPath = BuildPath(BuildSolidPoints(
					item,
					windowStart,
					windowEnd,
					plotBounds.Start,
					plotBounds.End));
				if (item.Projection is { } projection)
				{
					var startPoint = (
						Normalize(projection.Start.At, plotBounds.Start, plotBounds.End),
						projection.Start.Y);
					var endPoint = (
						Normalize(projection.End.At, plotBounds.Start, plotBounds.End),
						projection.End.Y);
					projectionPath = BuildDashedPath(startPoint, endPoint);
				}
			}

			var legend = item.Legend;
			if (historyPath.Length == 0 && projectionPath.Length == 0 && item.CollectingIfEmpty)
			{
				legend += " · " + Text(Strings.Widgets.Graph.Collecting());
			}

			_series[index].SetPaths(historyPath, projectionPath);
			_series[index].SetLegend(legend, item.LegendColor);
			anyPath |= historyPath.Length > 0 || projectionPath.Length > 0;
		}

		return anyPath;
	}

	private static (DateTimeOffset Start, DateTimeOffset End)? FindDomain(IReadOnlyList<PreparedSeries> prepared)
	{
		DateTimeOffset? earliest = null;
		DateTimeOffset? latest = null;
		void Include(DateTimeOffset at)
		{
			if (earliest is null || at < earliest)
			{
				earliest = at;
			}

			if (latest is null || at > latest)
			{
				latest = at;
			}
		}

		foreach (var item in prepared)
		{
			if (!item.HasPercent || !item.HasWindow)
			{
				continue;
			}

			if (item.WindowStart is { } start)
			{
				Include(start);
			}

			if (item.ResetAt is { } reset)
			{
				Include(reset);
			}
		}

		return earliest is { } earliestTime && latest is { } latestTime && latestTime > earliestTime
			? (earliestTime, latestTime)
			: null;
	}

	private static List<(double X, double Y)> BuildSolidPoints(
		PreparedSeries item,
		DateTimeOffset windowStart,
		DateTimeOffset windowEnd,
		DateTimeOffset domainStart,
		DateTimeOffset domainEnd)
	{
		var timed = new List<GraphPoint>(item.History);
		if (item.Live is { } live)
		{
			timed.Add(live);
		}

		var points = new List<(double X, double Y)>(timed.Count);
		DateTimeOffset? last = null;
		foreach (var point in timed.OrderBy(point => point.At))
		{
			if (point.At < windowStart || point.At > windowEnd)
			{
				continue;
			}

			var normalized = (Normalize(point.At, domainStart, domainEnd), point.Y);
			if (last is { } previous && previous == point.At)
			{
				points[^1] = normalized;
				continue;
			}

			points.Add(normalized);
			last = point.At;
		}

		return points;
	}

	private void UpdateAxisLabels(DateTimeOffset start, DateTimeOffset end)
	{
		var span = end - start;
		for (var index = 0; index < _axisLabels.Length; index++)
		{
			var fraction = index / (double)(_axisLabels.Length - 1);
			var at = start + TimeSpan.FromTicks((long)Math.Round(span.Ticks * fraction));
			_axisLabels[index].Set(UsageText.FormatGraphAxis(at, span));
		}

		_axisCaption.Set(LocalizedTexts.Resolve(Strings.Widgets.Graph.AxisTimelineCaption()));
	}

	private static double Normalize(DateTimeOffset at, DateTimeOffset start, DateTimeOffset end)
	{
		var total = (end - start).TotalSeconds;
		return total <= 0d ? 0d : Math.Clamp((at - start).TotalSeconds / total, 0d, 1d);
	}

	private static double ToY(double percent)
	{
		return 1d - Math.Clamp(percent / 100d, 0d, 1d);
	}

	private static (DateTimeOffset Start, DateTimeOffset End)? WindowOf(MetricSnapshot metric)
	{
		if (metric.ResetsAt is not { } resetsAt || UsageForecast.PeriodStart(resetsAt, metric.Period) is not { } start)
		{
			return null;
		}

		return resetsAt > start ? (start, resetsAt) : null;
	}

	private static decimal? CurrentPercent(MetricSnapshot metric)
	{
		// The graph plots usage percentages only. Remaining-direction metrics never gain a derived
		// percentage; a used percentage (supplied, or derived from supplied used value + limit) is allowed.
		if (metric.Direction == MetricDirection.Remaining)
		{
			return null;
		}

		if (metric.PercentUsed is { } percent)
		{
			return percent;
		}

		return metric.Value is { } used && metric.Limit is { } limit
			? MetricSnapshot.PercentFrom(used, limit)
			: null;
	}

	private static List<(DateTimeOffset At, decimal Percent)> HistoryPercentages(MetricSnapshot metric, ConnectionHistory? history)
	{
		var metricHistory = history?.Metrics.FirstOrDefault(item => string.Equals(item.Id, metric.Id, StringComparison.Ordinal));
		if (metricHistory is null || metric.Direction == MetricDirection.Remaining)
		{
			return [];
		}

		var values = new List<(DateTimeOffset At, decimal Percent)>();
		foreach (var sample in metricHistory.Samples)
		{
			var percent = sample.PercentUsed ?? (sample.Value is { } used && sample.Limit is { } limit
				? MetricSnapshot.PercentFrom(used, limit)
				: null);
			if (percent is not null)
			{
				values.Add((sample.FetchedAt, percent.Value));
			}
		}

		values.Sort((left, right) => left.At.CompareTo(right.At));
		return values;
	}

	private static string BuildPath(List<(double X, double Y)> points)
	{
		if (points.Count < 2)
		{
			return string.Empty;
		}

		var builder = new System.Text.StringBuilder();
		for (var index = 0; index < points.Count; index++)
		{
			var (x, y) = points[index];
			builder.Append(index == 0 ? "M " : " L ");
			builder.Append(Format(x));
			builder.Append(' ');
			builder.Append(Format(y));
		}

		return builder.ToString();
	}

	private static string BuildDashedPath((double X, double Y) start, (double X, double Y) end)
	{
		const int Dashes = 9;
		const double Dash = 0.045;
		var gap = (1d - Dashes * Dash) / (Dashes - 1);
		var builder = new System.Text.StringBuilder();
		for (var dash = 0; dash < Dashes; dash++)
		{
			// The last dash ends exactly at the projection endpoint so the forecast reaches reset.
			var t0 = dash * (Dash + gap);
			var t1 = dash == Dashes - 1 ? 1d : t0 + Dash;
			var x0 = start.X + (end.X - start.X) * t0;
			var y0 = start.Y + (end.Y - start.Y) * t0;
			var x1 = start.X + (end.X - start.X) * t1;
			var y1 = start.Y + (end.Y - start.Y) * t1;
			if (builder.Length > 0)
			{
				builder.Append(' ');
			}

			builder.Append("M ");
			builder.Append(Format(x0));
			builder.Append(' ');
			builder.Append(Format(y0));
			builder.Append(" L ");
			builder.Append(Format(x1));
			builder.Append(' ');
			builder.Append(Format(y1));
		}

		return builder.ToString();
	}

	private static string Format(double value)
	{
		return Math.Clamp(value, 0d, 1d).ToString("0.####", CultureInfo.InvariantCulture);
	}

	private static string Text(LocalizedString value)
	{
		return LocalizedTexts.Resolve(value);
	}

	private UiElement BuildRoot()
	{
		if (_series.Count == 0)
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

		var count = _series.Count;
		var legendScale = _fontScale * (count switch
		{
			<= 2 => 1d,
			<= 4 => 0.9d,
			<= 6 => 0.78d,
			_ => 0.68d
		});

		var axisSize = 0.021 * _fontScale;
		var chartBody = new UiStack
		{
			Key = "chart-body",
			Fill = UiValue.Of(true),
			Direction = UiValue.Of(UiComponentDirections.Vertical),
			Gap = UiSize.FromBasis(axisSize * 0.25),
			Children =
			[
				BuildAxisRow(axisSize),
				BuildXAxis(axisSize),
				new UiTextRun
				{
					Key = "x-axis-caption",
					Text = UiText.From(() => _axisCaption.Value),
					Size = WidgetChrome.TextSize(0.018 * _fontScale, 0.32, 10 * _fontScale),
					Role = UiValue.Of(UiComponentTextRoles.Muted),
					Align = UiValue.Of(UiComponentAlignments.Center),
					Wrap = UiValue.Of(true),
					MaxLines = UiValue.Of(1),
					FontFace = _fontFace
				}
			]
		};

		var chartFrame = new UiStack
		{
			Key = "chart-frame",
			Fill = UiValue.Of(true),
			Padding = UiSize.FromBasis(0.012),
			Children =
			[
				new UiWhen
				{
					Key = "chart-body-wrap",
					Condition = () => _placeholder.Value.Length == 0,
					Content = () => chartBody
				},
				new UiWhen
				{
					Key = "chart-placeholder-wrap",
					Condition = () => _placeholder.Value.Length > 0,
					Content = () => BuildPlaceholder(legendScale)
				}
			]
		};

		var compactLegend = count > 4;
		var legendRows = new List<UiElement>();
		foreach (var series in _series)
		{
			legendRows.Add(new UiStack
			{
				Key = $"legend-row-{series.Index}",
				Direction = UiValue.Of(UiComponentDirections.Horizontal),
				Align = UiValue.Of(UiComponentAlignments.Center),
				Justify = UiValue.Of(UiComponentJustify.Start),
				Gap = UiSize.FromBasis(0.018 * legendScale),
				Children =
				[
					new UiTextRun
					{
						Key = $"legend-dot-{series.Index}",
						Text = UiText.Of("●"),
						Size = WidgetChrome.TextSize(0.085 * legendScale, 0.65, 16 * legendScale),
						Role = UiValue.Of(UiComponentTextRoles.Primary),
						Color = UiValue.Of(series.Color),
						FontFace = _fontFace
					},
					new UiTextRun
					{
						Key = $"legend-text-{series.Index}",
						Text = UiText.From(() => series.Legend.Value),
						Size = WidgetChrome.TextSize(0.09 * legendScale, 0.62, 17 * legendScale),
						Role = UiValue.Of(UiComponentTextRoles.Primary),
						Color = UiValue.Optional(() => series.LegendColor.Value is { Length: > 0 } color ? UiValue.Of(color) : UiValue.None<string>()),
						Fill = UiValue.Of(true),
						MaxLines = UiValue.Of(compactLegend ? 1 : 2),
						Wrap = UiValue.Of(!compactLegend),
						FontFace = _fontFace
					}
				]
			});
		}

		var legend = new UiStack
		{
			Key = "legend",
			Direction = UiValue.Of(UiComponentDirections.Vertical),
			Gap = UiSize.FromBasis(0.006 * legendScale),
			Children = legendRows
		};

		var root = new UiStack
		{
			Key = "root",
			Fill = UiValue.Of(true),
			Direction = UiValue.Of(UiComponentDirections.Vertical),
			Background = WidgetChrome.OptionalBackground(_appearance),
			Padding = _safeArea,
			Gap = UiSize.FromBasis(0.012),
			Children = [chartFrame, legend]
		};
		return WithLabel(root);
	}

	private UiStack BuildAxisRow(double axisSize)
	{
		var axisFont = UiSize.FromBasis(axisSize);
		var axisPad = axisSize / 2d;
		var yAxisWidth = 0.072 * _fontScale;
		var ticks = new (string Key, string Text, string Path)[]
		{
			("100", "100%", "M 0 0 L 1 0"),
			("75", "75%", "M 0 0.25 L 1 0.25"),
			("50", "50%", "M 0 0.5 L 1 0.5"),
			("25", "25%", "M 0 0.75 L 1 0.75"),
			("0", "0%", "M 0 1 L 1 1")
		};

		var yLabels = new List<UiElement>();
		var gridShapes = new List<UiElement>();
		foreach (var tick in ticks)
		{
			var baseline = tick.Key == "0";
			yLabels.Add(new UiTextRun
			{
				Key = $"axis-y-{tick.Key}",
				Text = tick.Text,
				Size = axisFont,
				Role = UiValue.Of(UiComponentTextRoles.Muted),
				Align = UiValue.Of(UiComponentAlignments.End),
				FontFace = _fontFace
			});
			gridShapes.Add(new UiShape
			{
				Key = baseline ? "grid-baseline" : $"grid-y-{tick.Key}",
				Fill = UiValue.Of(true),
				Shape = UiValue.Of(UiComponentShapes.Path),
				Path = UiValue.Of(tick.Path),
				StrokeColor = UiValue.Of(baseline ? UsageGraphWidget.AxisColor : UsageGraphWidget.GridColor),
				StrokeWidth = baseline ? UiSize.Capped(0.003, 1.5) : UiSize.Capped(0.002, 1)
			});
		}

		var seriesShapes = new List<UiElement>();
		foreach (var series in _series)
		{
			seriesShapes.Add(new UiShape
			{
				Key = $"series-line-{series.Index}",
				Fill = UiValue.Of(true),
				Shape = UiValue.Of(UiComponentShapes.Path),
				Path = UiValue.From(() => series.LinePath.Value),
				StrokeColor = UiValue.Of(series.Color),
				StrokeWidth = UiSize.Capped(0.022, 3)
			});
			seriesShapes.Add(new UiShape
			{
				Key = $"series-projection-{series.Index}",
				Fill = UiValue.Of(true),
				Shape = UiValue.Of(UiComponentShapes.Path),
				Path = UiValue.From(() => series.ProjectionPath.Value),
				StrokeColor = UiValue.Of(series.Color),
				StrokeWidth = UiSize.Capped(0.022, 3)
			});
		}

		var plotArea = new UiLayer
		{
			Key = "plot-area",
			Fill = UiValue.Of(true),
			Children =
			[
				new UiLayer
				{
					Key = "grid-layer",
					Fill = UiValue.Of(true),
					Children = gridShapes
				},
				new UiLayer
				{
					Key = "chart-layer",
					Fill = UiValue.Of(true),
					Children = seriesShapes
				}
			]
		};

		var plotWrap = new UiStack
		{
			Key = "plot-wrap",
			Fill = UiValue.Of(true),
			Padding = UiSize.FromBasis(axisPad),
			Children = [plotArea]
		};

		var yAxis = new UiStack
		{
			Key = "y-axis",
			Direction = UiValue.Of(UiComponentDirections.Vertical),
			Justify = UiValue.Of(UiComponentJustify.SpaceBetween),
			MainSize = UiSize.FromBasis(yAxisWidth),
			Children = yLabels
		};

		return new UiStack
		{
			Key = "axis-row",
			Direction = UiValue.Of(UiComponentDirections.Horizontal),
			Fill = UiValue.Of(true),
			Children = [yAxis, plotWrap]
		};
	}

	private UiStack BuildXAxis(double axisSize)
	{
		var axisFont = UiSize.FromBasis(axisSize);
		var axisPad = axisSize / 2d;
		var yAxisWidth = 0.072 * _fontScale;
		var labels = new List<UiElement>();
		for (var index = 0; index < _axisLabels.Length; index++)
		{
			var tick = index;
			labels.Add(new UiTextRun
			{
				Key = $"axis-x-{tick}",
				Text = UiText.From(() => _axisLabels[tick].Value),
				Size = axisFont,
				Role = UiValue.Of(UiComponentTextRoles.Muted),
				FontFace = _fontFace
			});
		}

		return new UiStack
		{
			Key = "x-axis",
			Direction = UiValue.Of(UiComponentDirections.Horizontal),
			Children =
			[
				new UiStack { Key = "x-axis-leading", MainSize = UiSize.FromBasis(yAxisWidth + axisPad) },
				new UiStack
				{
					Key = "x-axis-labels",
					Fill = UiValue.Of(true),
					Direction = UiValue.Of(UiComponentDirections.Horizontal),
					Justify = UiValue.Of(UiComponentJustify.SpaceBetween),
					Children = labels
				},
				new UiStack { Key = "x-axis-trailing", MainSize = UiSize.FromBasis(axisPad) }
			]
		};
	}

	private UiStack BuildPlaceholder(double legendScale)
	{
		return new UiStack
		{
			Key = "chart-placeholder-box",
			Fill = UiValue.Of(true),
			Justify = UiValue.Of(UiComponentJustify.Center),
			Align = UiValue.Of(UiComponentAlignments.Center),
			Children =
			[
				new UiTextRun
				{
					Key = "chart-placeholder",
					Text = UiText.From(() => _placeholder.Value),
					Size = WidgetChrome.TextSize(0.08 * legendScale, 0.6, 13 * legendScale),
					Role = UiValue.Of(UiComponentTextRoles.Muted),
					Align = UiValue.Of(UiComponentAlignments.Center),
					Wrap = UiValue.Of(true),
					MaxLines = UiValue.Of(2),
					FontFace = _fontFace
				}
			]
		};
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

	private readonly record struct GraphPoint(DateTimeOffset At, double Y);

	private sealed class PreparedSeries
	{
		public List<GraphPoint> History { get; } = [];

		public GraphPoint? Live { get; set; }

		public (GraphPoint Start, GraphPoint End)? Projection { get; set; }

		public DateTimeOffset? ResetAt { get; set; }

		public DateTimeOffset? WindowStart { get; set; }

		public string Legend { get; set; } = string.Empty;

		public string LegendColor { get; set; } = string.Empty;

		public bool HasPercent { get; set; }

		public bool HasWindow { get; set; }

		public bool Waiting { get; set; }

		public bool Failed { get; set; }

		public bool CollectingIfEmpty { get; set; }
	}

	private sealed class GraphSeries
	{
		public GraphSeries(int index)
		{
			Index = index;
			Color = UsageGraphWidget.Palette[index % UsageGraphWidget.Palette.Length];
		}

		public int Index { get; }

		public string Color { get; }

		public string LastLabel { get; private set; } = string.Empty;

		public UiState<string> LinePath { get; } = new(string.Empty);

		public UiState<string> ProjectionPath { get; } = new(string.Empty);

		public UiState<string> Legend { get; } = new(string.Empty);

		public UiState<string> LegendColor { get; } = new(string.Empty);

		public void SetLabel(string label)
		{
			if (!string.IsNullOrEmpty(label))
			{
				LastLabel = label;
			}
		}

		public void SetPaths(string linePath, string projectionPath)
		{
			LinePath.Set(linePath);
			ProjectionPath.Set(projectionPath);
		}

		public void SetLegend(string text, string color)
		{
			Legend.Set(text);
			LegendColor.Set(color);
		}
	}
}
