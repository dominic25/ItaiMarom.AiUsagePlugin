using System.Globalization;
using ItaiMarom.AiUsagePlugin.Actions;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using ItaiMarom.AiUsagePlugin.Widgets;
using MacroDeck.Localization;
using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Events;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Runtime;

namespace ItaiMarom.AiUsagePlugin.Pages;

/// <summary>
/// The hub dialog opened from the Show AI Usage Hub action. Dialog surfaces render the generic ui.*
/// components, so this view presents the same live connection data as the hub page with plain stacks,
/// text runs and link buttons.
/// </summary>
internal sealed class HubDialogController
{
	private readonly List<Card> _cards = [];
	private readonly Dictionary<string, Uri> _links = new(StringComparer.Ordinal);

	public HubDialogController(HubServices services)
	{
		var connections = services.Usage.Connections;
		if (connections.Count == 0)
		{
			Root = ModalChrome.Wrap(new UiStack
			{
				Key = "hub-dialog-empty",
				Direction = UiValue.Of(UiComponentDirections.Vertical),
				Gap = UiSize.FromBasis(0.014),
				Children =
				[
					new UiTextRun
					{
						Key = "hub-dialog-empty-title",
						Text = Strings.Page.EmptyTitle(),
						Size = UiSize.FromBasis(0.05),
						Weight = UiValue.Of(UiComponentTextWeights.Bold),
						Role = UiValue.Of(UiComponentTextRoles.Primary),
						Wrap = UiValue.Of(true),
						MaxLines = UiValue.Of(2)
					},
					new UiTextRun
					{
						Key = "hub-dialog-empty-text",
						Text = Strings.Page.EmptyText(),
						Size = UiSize.FromBasis(0.032),
						Role = UiValue.Of(UiComponentTextRoles.Secondary),
						Wrap = UiValue.Of(true),
						MaxLines = UiValue.Of(4)
					}
				]
			});
			return;
		}

		var cards = new List<UiElement>();
		for (var index = 0; index < connections.Count; index++)
		{
			var card = new Card(services, connections[index], index, _links);
			_cards.Add(card);
			cards.Add(card.Build());
		}

		Root = ModalChrome.Wrap(new UiStack
		{
			Key = "hub-dialog",
			Direction = UiValue.Of(UiComponentDirections.Vertical),
			Gap = UiSize.FromBasis(0.022),
			Children = cards
		});
		Update();
	}

	public UiElement Root { get; }

	public IReadOnlyDictionary<string, Uri> Links => _links;

	public IReadOnlyDictionary<string, Func<IUiEventOrigin, CancellationToken, Task>> Actions { get; } =
		new Dictionary<string, Func<IUiEventOrigin, CancellationToken, Task>>(StringComparer.Ordinal);

	public void Update()
	{
		foreach (var card in _cards)
		{
			card.Update();
		}
	}

	private sealed class Card
	{
		private const int MaxMetricSlots = 16;
		private const int MaxInventorySlots = 8;

		private readonly HubServices _services;
		private readonly ProviderConnection _connection;
		private readonly int _index;
		private readonly Dictionary<string, Uri> _links;
		private readonly UiState<string> _banner = new(string.Empty);
		private readonly UiState<string> _bannerColor = new(WidgetChrome.WarningColor);
		private readonly UiState<string> _statusLine = new(string.Empty);
		private readonly UiState<string> _providerStatus = new(string.Empty);
		private readonly UiState<string> _modelsSummary = new(string.Empty);
		private readonly UiState<string> _inventoryEmpty = new(string.Empty);
		private readonly UiState<string> _historySummary = new(string.Empty);
		private readonly List<LineSlot> _metricSlots = [];
		private readonly List<LineSlot> _inventorySlots = [];

		public Card(HubServices services, ProviderConnection connection, int index, Dictionary<string, Uri> links)
		{
			_services = services;
			_connection = connection;
			_index = index;
			_links = links;
			for (var slot = 0; slot < MaxMetricSlots; slot++)
			{
				_metricSlots.Add(new LineSlot());
			}

			for (var slot = 0; slot < MaxInventorySlots; slot++)
			{
				_inventorySlots.Add(new LineSlot());
			}
		}

		public UiStack Build()
		{
			var children = new List<UiElement>
			{
				new UiTextRun
				{
					Key = $"hub-name-{_index}",
					Text = UiText.Of(_connection.Name),
					Size = UiSize.FromBasis(0.048),
					Weight = UiValue.Of(UiComponentTextWeights.Bold),
					Role = UiValue.Of(UiComponentTextRoles.Primary),
					MaxLines = UiValue.Of(2),
					Wrap = UiValue.Of(true)
				},
				new UiTextRun
				{
					Key = $"hub-status-{_index}",
					Text = UiText.From(() => _statusLine.Value),
					Size = UiSize.FromBasis(0.03),
					Role = UiValue.Of(UiComponentTextRoles.Secondary),
					Wrap = UiValue.Of(true),
					MaxLines = UiValue.Of(2)
				},
				new UiWhen
				{
					Key = $"hub-banner-wrap-{_index}",
					Condition = () => _banner.Value.Length > 0,
					Content = () => new UiTextRun
					{
						Key = $"hub-banner-{_index}",
						Text = UiText.From(() => _banner.Value),
						Size = UiSize.FromBasis(0.032),
						Weight = UiValue.Of(UiComponentTextWeights.SemiBold),
						Role = UiValue.Of(UiComponentTextRoles.Primary),
						Color = UiValue.From(() => _bannerColor.Value),
						Wrap = UiValue.Of(true),
						MaxLines = UiValue.Of(3)
					}
				}
			};

			for (var slot = 0; slot < _metricSlots.Count; slot++)
			{
				children.Add(_metricSlots[slot].Build($"hub-metric-{_index}-{slot}", 0.03));
			}

			children.Add(new UiTextRun
			{
				Key = $"hub-provider-{_index}",
				Text = UiText.From(() => _providerStatus.Value),
				Size = UiSize.FromBasis(0.029),
				Role = UiValue.Of(UiComponentTextRoles.Secondary),
				Wrap = UiValue.Of(true),
				MaxLines = UiValue.Of(3)
			});

			children.Add(new UiTextRun
			{
				Key = $"hub-models-{_index}",
				Text = UiText.From(() => _modelsSummary.Value),
				Size = UiSize.FromBasis(0.029),
				Role = UiValue.Of(UiComponentTextRoles.Secondary),
				Wrap = UiValue.Of(true),
				MaxLines = UiValue.Of(4)
			});

			children.Add(new UiWhen
			{
				Key = $"hub-inventory-empty-wrap-{_index}",
				Condition = () => _inventoryEmpty.Value.Length > 0,
				Content = () => new UiTextRun
				{
					Key = $"hub-inventory-empty-{_index}",
					Text = UiText.From(() => _inventoryEmpty.Value),
					Size = UiSize.FromBasis(0.029),
					Role = UiValue.Of(UiComponentTextRoles.Secondary),
					Wrap = UiValue.Of(true),
					MaxLines = UiValue.Of(2)
				}
			});

			for (var slot = 0; slot < _inventorySlots.Count; slot++)
			{
				children.Add(_inventorySlots[slot].Build($"hub-inventory-{_index}-{slot}", 0.029));
			}

			children.Add(new UiTextRun
			{
				Key = $"hub-history-{_index}",
				Text = UiText.From(() => _historySummary.Value),
				Size = UiSize.FromBasis(0.029),
				Role = UiValue.Of(UiComponentTextRoles.Secondary),
				Wrap = UiValue.Of(true),
				MaxLines = UiValue.Of(2)
			});

			var connectionLinks = QuickLinks.For(_connection, _services.Providers.FindDescriptor(_connection.ProviderId));
			if (connectionLinks.Count == 0)
			{
				children.Add(new UiTextRun
				{
					Key = $"hub-links-none-{_index}",
					Text = Strings.Page.NoLinks(),
					Size = UiSize.FromBasis(0.029),
					Role = UiValue.Of(UiComponentTextRoles.Secondary),
					Wrap = UiValue.Of(true),
					MaxLines = UiValue.Of(2)
				});
			}

			for (var linkIndex = 0; linkIndex < connectionLinks.Count; linkIndex++)
			{
				var link = connectionLinks[linkIndex];
				var key = $"hub-open-link-{_index}-{linkIndex}";
				_links[key] = link.Url;
				children.Add(new UiButton
				{
					Key = key,
					Direction = UiValue.Of(UiComponentDirections.Vertical),
					Align = UiValue.Of(UiComponentAlignments.Start),
					Justify = UiValue.Of(UiComponentJustify.Center),
					Gap = UiSize.FromBasis(0.004),
					Padding = UiSize.FromBasis(0.02),
					Events = [UiEventHandler.On(UiComponentEvents.Press, () => { })],
					Children =
					[
						new UiTextRun
						{
							Key = $"{key}-label",
							Text = UiText.Of(link.Label),
							Size = UiSize.FromBasis(0.032),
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
							Size = UiSize.FromBasis(0.024),
							Role = UiValue.Of(UiComponentTextRoles.Secondary),
							MaxLines = UiValue.Of(1),
							Wrap = UiValue.Of(false),
							Align = UiValue.Of(UiComponentAlignments.Start)
						}
					]
				});
			}

			return new UiStack
			{
				Key = $"hub-card-{_index}",
				Direction = UiValue.Of(UiComponentDirections.Vertical),
				Gap = UiSize.FromBasis(0.008),
				Children = children
			};
		}

		public void Update()
		{
			var now = _services.Time.GetUtcNow();
			var snapshot = _services.Snapshots.Get(_connection.Id);
			UpdateStatus(snapshot, now);
			UpdateMetrics(snapshot, now);
			UpdateProviderStatus();
			UpdateModels(snapshot, now);
			UpdateInventory(snapshot);
			UpdateHistory();
		}

		private void UpdateStatus(ConnectionSnapshot? snapshot, DateTimeOffset now)
		{
			if (snapshot is null || snapshot.Status == ConnectionStatus.NeverFetched)
			{
				_banner.Set(string.Empty);
				_statusLine.Set(LocalizedTexts.Resolve(Strings.Page.StatusLineNever()));
				return;
			}

			var updated = snapshot.FetchedAt is { } fetchedAt
				? LocalizedTexts.Resolve(Strings.Page.StatusLineOk(
					LocalizedText.FromLiteral(UsageText.FormatTimestamp(fetchedAt)),
					LocalizedText.FromLiteral(UsageText.FormatAge(now - fetchedAt))))
				: string.Empty;

			switch (snapshot.Status)
			{
				case ConnectionStatus.Ok:
					_banner.Set(string.Empty);
					_statusLine.Set(updated);
					break;

				case ConnectionStatus.Stale:
					var title = UsageText.FailureTitle(snapshot.Failure);
					_banner.Set(string.IsNullOrWhiteSpace(snapshot.FailureMessage)
						? LocalizedTexts.Resolve(Strings.Page.BannerStale(
							LocalizedText.FromLiteral(title),
							LocalizedText.FromLiteral(snapshot.FetchedAt is { } staleAt ? UsageText.FormatTimestamp(staleAt) : string.Empty)))
						: LocalizedTexts.Resolve(Strings.Page.BannerStaleWithDetail(
							LocalizedText.FromLiteral(title),
							LocalizedText.FromLiteral(snapshot.FailureMessage),
							LocalizedText.FromLiteral(snapshot.FetchedAt is { } staleAt2 ? UsageText.FormatTimestamp(staleAt2) : string.Empty))));
					_bannerColor.Set(WidgetChrome.WarningColor);
					_statusLine.Set(snapshot.FetchedAt is { } staleFetch
						? LocalizedTexts.Resolve(Strings.Page.StatusLineStale(
							LocalizedText.FromLiteral(UsageText.FormatTimestamp(staleFetch)),
							LocalizedText.FromLiteral(UsageText.FormatAge(now - staleFetch))))
						: string.Empty);
					break;

				default:
					var failure = UsageText.DescribeFailure(snapshot);
					_banner.Set(LocalizedTexts.Resolve(Strings.Page.BannerError(LocalizedText.FromLiteral(failure))));
					_bannerColor.Set(WidgetChrome.ErrorColor);
					_statusLine.Set(snapshot.AttemptedAt is { } attemptedAt
						? LocalizedTexts.Resolve(Strings.Page.StatusLineError(LocalizedText.FromLiteral(UsageText.FormatTimestamp(attemptedAt))))
						: _banner.Value);
					break;
			}
		}

		private void UpdateMetrics(ConnectionSnapshot? snapshot, DateTimeOffset now)
		{
			for (var slot = 0; slot < _metricSlots.Count; slot++)
			{
				var metric = snapshot is { Status: ConnectionStatus.Ok or ConnectionStatus.Stale } && slot < snapshot.Metrics.Count
					? snapshot.Metrics[slot]
					: null;
				if (metric is null)
				{
					_metricSlots[slot].Hide();
					continue;
				}

				var details = new List<string>();
				var context = UsageText.ContextLine(metric);
				if (context.Length > 0)
				{
					details.Add(context);
				}

				var resets = UsageText.ResetsInLine(metric, now);
				if (resets.Length > 0)
				{
					details.Add(resets);
				}
				else
				{
					var absolute = UsageText.ResetsLine(metric);
					if (absolute.Length > 0)
					{
						details.Add(absolute);
					}
				}

				var expires = UsageText.ExpiresLine(metric);
				if (expires.Length > 0)
				{
					details.Add(expires);
				}

				if (metric.LimitReached)
				{
					details.Add(LocalizedTexts.Resolve(Strings.Widgets.Usage.LimitReached()));
				}

				var line = $"{metric.Label}: {UsageText.ValueText(metric)}";
				if (details.Count > 0)
				{
					line += " · " + string.Join(" · ", details);
				}

				var color = snapshot!.Status == ConnectionStatus.Stale
					? WidgetChrome.WarningColor
					: metric.LimitReached || metric.PercentUsed >= 100m
						? WidgetChrome.ErrorColor
						: metric.PercentUsed >= WidgetChrome.WarningPercent
							? WidgetChrome.WarningColor
							: string.Empty;
				_metricSlots[slot].Show(line, color);
			}
		}

		private void UpdateProviderStatus()
		{
			var status = _services.Statuses.Get(_connection.Id);
			if (status is null || status.Indicator == StatusIndicator.Unknown)
			{
				_providerStatus.Set(LocalizedTexts.Resolve(Strings.Page.StatusUnknown()));
				return;
			}

			var indicator = status.Indicator switch
			{
				StatusIndicator.None => LocalizedTexts.Resolve(Strings.Page.StatusIndicatorNone()),
				StatusIndicator.Minor => LocalizedTexts.Resolve(Strings.Page.StatusIndicatorMinor()),
				StatusIndicator.Major => LocalizedTexts.Resolve(Strings.Page.StatusIndicatorMajor()),
				StatusIndicator.Critical => LocalizedTexts.Resolve(Strings.Page.StatusIndicatorCritical()),
				StatusIndicator.Maintenance => LocalizedTexts.Resolve(Strings.Page.StatusIndicatorMaintenance()),
				_ => LocalizedTexts.Resolve(Strings.Page.StatusUnknown())
			};
			var text = string.IsNullOrWhiteSpace(status.Description)
				? indicator
				: LocalizedTexts.Resolve(Strings.Page.StatusKnown(
					LocalizedText.FromLiteral(indicator),
					LocalizedText.FromLiteral(status.Description)));
			if (status.Incidents.Count > 0)
			{
				var incident = status.Incidents[0];
				text += " · " + LocalizedTexts.Resolve(Strings.Page.IncidentLine(
					LocalizedText.FromLiteral(incident.Name),
					LocalizedText.FromLiteral(incident.Status)));
			}

			_providerStatus.Set(text);
		}

		private void UpdateModels(ConnectionSnapshot? snapshot, DateTimeOffset now)
		{
			var catalogue = _services.Models.Get(_connection.Id);
			var error = _services.Models.ErrorOf(_connection.Id);
			if (catalogue is null)
			{
				_modelsSummary.Set(error is not null
					? LocalizedTexts.Resolve(Strings.Page.ModelsError(LocalizedText.FromLiteral(error)))
					: snapshot is { Status: ConnectionStatus.Error }
						? LocalizedTexts.Resolve(Strings.Page.ModelsUnavailable())
						: LocalizedTexts.Resolve(Strings.Page.ModelsNone()));
				return;
			}

			var when = UsageText.FormatTimestamp(catalogue.FetchedAt);
			var age = UsageText.FormatAge(now - catalogue.FetchedAt);
			var count = catalogue.Models.Count.ToString(CultureInfo.InvariantCulture);
			var summary = LocalizedTexts.Resolve(Strings.Page.ModelsSummary(
				LocalizedText.FromLiteral(count),
				LocalizedText.FromLiteral(when),
				LocalizedText.FromLiteral(age)));
			if (catalogue.Models.Count > 0)
			{
				var names = string.Join(", ", catalogue.Models.Take(6).Select(model => model.Name ?? model.Id));
				summary += " · " + names;
			}

			_modelsSummary.Set(summary);
		}

		private void UpdateInventory(ConnectionSnapshot? snapshot)
		{
			var items = snapshot is { Status: ConnectionStatus.Ok or ConnectionStatus.Stale } ? snapshot.Inventory : [];
			for (var slot = 0; slot < _inventorySlots.Count; slot++)
			{
				if (slot < items.Count)
				{
					var item = items[slot];
					var head = LocalizedTexts.Resolve(Strings.Page.InventoryItem(
						LocalizedText.FromLiteral(item.Kind),
						LocalizedText.FromLiteral(item.Label)));
					var line = item.Detail is { Length: > 0 } detail
						? LocalizedTexts.Resolve(Strings.Page.InventoryDetail(
							LocalizedText.FromLiteral(head),
							LocalizedText.FromLiteral(detail)))
						: head;
					_inventorySlots[slot].Show(line, string.Empty);
				}
				else
				{
					_inventorySlots[slot].Hide();
				}
			}

			_inventoryEmpty.Set(items.Count == 0 ? LocalizedTexts.Resolve(Strings.Page.InventoryEmpty()) : string.Empty);
		}

		private void UpdateHistory()
		{
			var history = _services.History.Get(_connection.Id);
			var samples = history?.Metrics.Sum(metric => metric.Samples.Count) ?? 0;
			_historySummary.Set(history is null || samples == 0
				? LocalizedTexts.Resolve(Strings.Page.HistoryEmpty())
				: LocalizedTexts.Resolve(Strings.Page.HistorySummary(
					LocalizedText.FromLiteral(samples.ToString(CultureInfo.InvariantCulture)),
					LocalizedText.FromLiteral(history.Metrics.Count.ToString(CultureInfo.InvariantCulture)))));
		}
	}

	private sealed class LineSlot
	{
		private readonly UiState<string> _text = new(string.Empty);
		private readonly UiState<string> _color = new(string.Empty);

		public UiWhen Build(string keyPrefix, double size)
		{
			return new UiWhen
			{
				Key = $"{keyPrefix}-wrap",
				Condition = () => _text.Value.Length > 0,
				Content = () => new UiTextRun
				{
					Key = keyPrefix,
					Text = UiText.From(() => _text.Value),
					Size = UiSize.FromBasis(size),
					Role = UiValue.Of(UiComponentTextRoles.Secondary),
					Color = UiValue.Optional(() => _color.Value is { Length: > 0 } color ? UiValue.Of(color) : UiValue.None<string>()),
					Wrap = UiValue.Of(true),
					MaxLines = UiValue.Of(2)
				}
			};
		}

		public void Show(string text, string color)
		{
			_text.Set(text);
			_color.Set(color);
		}

		public void Hide()
		{
			_text.Set(string.Empty);
			_color.Set(string.Empty);
		}
	}
}
