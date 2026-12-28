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
/// Usage Tile: one metric from one connection. The bar is drawn only when the provider supplied a
/// percentage or a used value with a limit; an error replaces the number, and a stale value keeps an
/// explicit stale marker with its timestamp.
/// </summary>
internal static class UsageTileWidget
{
	public const string TypeId = "usage-tile";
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
			Strings.Widgets.Tile.Name(),
			Strings.Widgets.Tile.Description(),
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

		// The metric picker reads the connection state when its options reload, so changing the
		// connection reloads the metric list from the same instance.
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

	public static UsageTileController BuildView(UiSurface surface, Func<Guid, ConnectionSnapshot?> snapshots)
	{
		var data = UiWidgetSurface.Data(surface);
		var appearance = UiWidgetAppearance.Read(data);
		if (UiWidgetSurface.IsSampleRequested(surface))
		{
			return UsageTileController.Sample(appearance);
		}

		var connectionId = WidgetData.ReadGuid(data, ConnectionKey);
		var metricId = WidgetData.ReadString(data, MetricKey);
		var controller = new UsageTileController(appearance, connectionId, metricId, snapshots);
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
internal sealed class UsageTileController : IDisposable
{
	private readonly UiWidgetAppearanceValues _appearance;
	private readonly Guid? _connectionId;
	private readonly string? _metricId;
	private readonly Func<Guid, ConnectionSnapshot?>? _snapshots;
	private readonly UiState<string> _title = new(string.Empty);
	private readonly UiState<string> _big = new(string.Empty);
	private readonly UiState<string> _qualifier = new(string.Empty);
	private readonly UiState<string> _footer = new(string.Empty);
	private readonly UiState<string> _status = new(string.Empty);
	private readonly UiState<string> _statusColor = new(WidgetChrome.WarningColor);
	private readonly UiState<double> _barEnd = new(0);
	private readonly UiState<string> _barColor = new(WidgetChrome.DefaultAccent);
	private readonly UiState<bool> _showStatus = new(false);
	private readonly UiState<bool> _showBar = new(false);
	private readonly UiState<bool> _hasTitle = new(false);
	private readonly UiState<bool> _hasQualifier = new(false);
	private readonly UiState<bool> _hasFooter = new(false);

	public UsageTileController(
		UiWidgetAppearanceValues appearance,
		Guid? connectionId,
		string? metricId,
		Func<Guid, ConnectionSnapshot?> snapshots)
	{
		_appearance = appearance;
		_connectionId = connectionId;
		_metricId = metricId;
		_snapshots = snapshots;
		Root = BuildRoot();
	}

	private UsageTileController(UiWidgetAppearanceValues appearance, TileModel sample)
	{
		_appearance = appearance;
		Root = BuildRoot();
		Apply(sample);
	}

	public UiElement Root { get; }

	public static UsageTileController Sample(UiWidgetAppearanceValues appearance)
	{
		return new UsageTileController(
			appearance,
			new TileModel
			{
				Title = "Sample",
				Big = "42%",
				Qualifier = "used",
				Footer = "Sample preview",
				HasBar = true,
				BarFraction = 0.42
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
		var now = DateTimeOffset.UtcNow;
		if (_connectionId is not { } connectionId || string.IsNullOrEmpty(_metricId))
		{
			return new TileModel
			{
				Big = LocalizedTexts.Resolve(Strings.Widgets.Tile.NotConfigured()),
				Qualifier = LocalizedTexts.Resolve(Strings.Widgets.Tile.NotConfiguredHint())
			};
		}

		var snapshot = _snapshots!(connectionId);
		if (snapshot is null || snapshot.Status == ConnectionStatus.NeverFetched)
		{
			return new TileModel
			{
				Big = LocalizedTexts.Resolve(Strings.Widgets.Tile.Waiting()),
				Qualifier = snapshot?.ConnectionName ?? string.Empty
			};
		}

		if (snapshot.Status == ConnectionStatus.Error)
		{
			return new TileModel
			{
				Title = snapshot.ConnectionName,
				Big = UsageText.FailureTitle(snapshot.Failure),
				Qualifier = snapshot.FailureMessage ?? string.Empty,
				Footer = string.IsNullOrEmpty(snapshot.FailureMessage) ? snapshot.ConnectionName : string.Empty,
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
				Title = snapshot.ConnectionName,
				Big = LocalizedTexts.Resolve(Strings.Widgets.Usage.NotSupplied()),
				Qualifier = stale
					? LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale())
					: string.Empty,
				Footer = stale && snapshot.FetchedAt is { } oldAt
					? LocalizedTexts.Resolve(Strings.Widgets.Usage.LastUpdated(LocalizedText.FromLiteral(UsageText.FormatTimestamp(oldAt))))
					: string.Empty,
				Status = stale ? LocalizedTexts.Resolve(Strings.Widgets.Usage.Stale()) : string.Empty,
				StatusColor = WidgetChrome.WarningColor
			};
		}

		var fraction = metric.PercentUsed is { } percent ? (double)Math.Clamp(percent, 0m, 100m) / 100d : (double?)null;
		var accent = metric.LimitReached ? WidgetChrome.ErrorColor : WidgetChrome.Accent(_appearance);
		var resets = UsageText.ResetsLine(metric);
		var context = UsageText.ContextLine(metric);
		string footer;
		if (stale && snapshot.FetchedAt is { } fetchedAt)
		{
			footer = LocalizedTexts.Resolve(Strings.Widgets.Usage.LastUpdated(LocalizedText.FromLiteral(UsageText.FormatTimestamp(fetchedAt))));
		}
		else
		{
			footer = string.IsNullOrEmpty(resets) ? context : resets;
		}

		return new TileModel
		{
			Title = metric.Label,
			Big = BigValue(metric),
			Qualifier = Qualifier(metric),
			Footer = footer,
			HasBar = fraction is not null,
			BarFraction = fraction ?? 0,
			BarColor = accent,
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
		_title.Set(model.Title);
		_hasTitle.Set(!string.IsNullOrEmpty(model.Title));
		_big.Set(model.Big);
		_qualifier.Set(model.Qualifier);
		_hasQualifier.Set(!string.IsNullOrEmpty(model.Qualifier));
		_footer.Set(model.Footer);
		_hasFooter.Set(!string.IsNullOrEmpty(model.Footer));
		_status.Set(model.Status);
		_showStatus.Set(!string.IsNullOrEmpty(model.Status));
		_statusColor.Set(model.StatusColor);
		_showBar.Set(model.HasBar);
		if (model.HasBar)
		{
			_barEnd.Set(Math.Clamp(model.BarFraction, 0d, 1d));
			_barColor.Set(model.BarColor);
		}
	}

	private UiLayer BuildRoot()
	{
		var accent = WidgetChrome.Accent(_appearance);
		_barColor.Set(accent);

		var children = new List<UiElement>
		{
			new UiWhen
			{
				Key = "title-wrap",
				Condition = () => _hasTitle.Value,
				Content = () => new UiTextRun
				{
					Key = "title",
					Text = UiText.From(() => _title.Value),
					Size = 0.062,
					MinSize = 0.04,
					Role = UiValue.Of(UiComponentTextRoles.Secondary),
					MaxLines = 1,
					Wrap = UiValue.Of(false)
				}
			},
			new UiStack
			{
				Key = "value-block",
				Fill = UiValue.Of(true),
				Direction = UiValue.Of(UiComponentDirections.Vertical),
				Justify = UiValue.Of(UiComponentJustify.Center),
				Gap = 0.01,
				Children =
				[
					new UiTextRun
					{
						Key = "value",
						Text = UiText.From(() => _big.Value),
						Size = 0.15,
						MinSize = 0.075,
						Weight = UiValue.Of(UiComponentTextWeights.Bold),
						Color = UiValue.Of(WidgetChrome.DefaultValueColor),
						MaxLines = 2,
						Wrap = UiValue.Of(true),
						Align = UiValue.Of(UiComponentAlignments.Center)
					},
					new UiWhen
					{
						Key = "qualifier-wrap",
						Condition = () => _hasQualifier.Value,
						Content = () => new UiTextRun
						{
							Key = "qualifier",
							Text = UiText.From(() => _qualifier.Value),
							Size = 0.058,
							MinSize = 0.036,
							Role = UiValue.Of(UiComponentTextRoles.Secondary),
							MaxLines = 2,
							Wrap = UiValue.Of(true),
							Align = UiValue.Of(UiComponentAlignments.Center)
						}
					},
					new UiWhen
					{
						Key = "bar-wrap",
						Condition = () => _showBar.Value,
						Content = () => new UiRangeBar
						{
							Key = "bar",
							Fill = UiValue.Of(true),
							Thickness = UiSize.FromBasis(0.035, 0.3),
							Start = UiValue.Of(0d),
							End = UiValue.From(() => _barEnd.Value),
							StartColor = UiValue.From(() => _barColor.Value),
							EndColor = UiValue.From(() => _barColor.Value)
						}
					}
				]
			},
			new UiWhen
			{
				Key = "footer-wrap",
				Condition = () => _hasFooter.Value,
				Content = () => new UiTextRun
				{
					Key = "footer",
					Text = UiText.From(() => _footer.Value),
					Size = 0.048,
					MinSize = 0.03,
					Role = UiValue.Of(UiComponentTextRoles.Muted),
					MaxLines = 1,
					Wrap = UiValue.Of(false)
				}
			}
		};

		var content = new UiStack
		{
			Key = "content",
			Fill = UiValue.Of(true),
			Background = UiValue.Of(WidgetChrome.Background(_appearance)),
			Padding = 0.06,
			Gap = 0.018,
			Children = children
		};

		var layered = new List<UiElement>
		{
			content,
			new UiWhen
			{
				Key = "status-wrap",
				Condition = () => _showStatus.Value,
				Content = () => new UiStack
				{
					Key = "status-anchor",
					Fill = UiValue.Of(true),
					Align = UiValue.Of(UiComponentAlignments.End),
					Justify = UiValue.Of(UiComponentJustify.Start),
					Padding = 0.045,
					Children =
					[
						new UiTextRun
						{
							Key = "status",
							Text = UiText.From(() => _status.Value),
							Size = 0.042,
							MinSize = 0.028,
							Weight = UiValue.Of(UiComponentTextWeights.Bold),
							Color = UiValue.From(() => _statusColor.Value),
							MaxLines = 1
						}
					]
				}
			}
		};

		if (WidgetChrome.BuildLabel(_appearance) is { } label)
		{
			layered.Add(label);
		}

		return new UiLayer
		{
			Key = "root",
			Fill = UiValue.Of(true),
			Children = layered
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
		public string Title { get; init; } = string.Empty;

		public string Big { get; init; } = string.Empty;

		public string Qualifier { get; init; } = string.Empty;

		public string Footer { get; init; } = string.Empty;

		public string Status { get; init; } = string.Empty;

		public string StatusColor { get; init; } = WidgetChrome.WarningColor;

		public bool HasBar { get; init; }

		public double BarFraction { get; init; }

		public string BarColor { get; init; } = WidgetChrome.DefaultAccent;
	}
}
