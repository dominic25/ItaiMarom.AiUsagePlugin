using System.Globalization;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Actions;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Config;
using MacroDeck.Ui.Config.Options;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Runtime;

namespace ItaiMarom.AiUsagePlugin.Pages;

/// <summary>
/// The hub page: one rail entry per connection and a detail view with status, usage metrics, provider
/// status, model catalogue, quick links, read-only credential inventory and recorded history. Everything
/// shown is read from the same stores the widgets use, so the page never disagrees with the deck.
/// </summary>
internal sealed class HubController
{
	public const int MaxMetricSlots = 16;
	public const int MaxModelSlots = 24;
	public const int MaxInventorySlots = 8;
	public const int MaxIncidentSlots = 3;

	private readonly HubServices _services;
	private readonly List<ConnectionCard> _cards = [];
	private readonly UiState<int> _selected = new(0);
	private readonly Dictionary<string, Uri> _links = new(StringComparer.Ordinal);
	private readonly Dictionary<string, Func<IUiEventOrigin, CancellationToken, Task>> _actions = new(StringComparer.Ordinal);

	public HubController(HubServices services)
	{
		_services = services;
		var connections = services.Usage.Connections;
		for (var index = 0; index < connections.Count; index++)
		{
			_cards.Add(new ConnectionCard(services, connections[index], index, _links, _actions));
		}

		Root = Build(connections);
		Update();
	}

	public UiElement Root { get; }

	public IReadOnlyDictionary<string, Uri> Links => _links;

	public IReadOnlyDictionary<string, Func<IUiEventOrigin, CancellationToken, Task>> Actions => _actions;

	public void Update()
	{
		foreach (var card in _cards)
		{
			card.Update();
		}
	}

	private UiElement Build(IReadOnlyList<ProviderConnection> connections)
	{
		if (connections.Count == 0)
		{
			return new UiEmptyState
			{
				Key = "hub-empty",
				Icon = UiValue.Of("chart"),
				Title = Strings.Page.EmptyTitle(),
				Text = Strings.Page.EmptyText()
			};
		}

		var railItems = new List<UiElement>();
		for (var index = 0; index < _cards.Count; index++)
		{
			var card = _cards[index];
			railItems.Add(new UiConfigListItem
			{
				Key = $"hub-item-{index}",
				Label = card.Connection.Name,
				Description = UiText.From(() => card.RailStatus.Value),
				Severity = UiValue.Optional(() => card.RailSeverity.Value is { Length: > 0 } severity ? UiValue.Of(severity) : UiValue.None<string>()),
				Selected = UiValue.From(() => _selected.Value == card.Index),
				Events =
				[
					UiEventHandler.On(UiConfigEvents.Activate, () =>
					{
						_selected.Value = card.Index;
						card.Update();
					})
				]
			});
		}

		var detail = new List<UiElement>();
		foreach (var card in _cards)
		{
			detail.Add(new UiWhen
			{
				Key = $"card-wrap-{card.Index}",
				Condition = () => _selected.Value == card.Index,
				Content = () => card.Build()
			});
		}

		return new UiSplit
		{
			Key = "hub-page",
			RailTitle = Strings.Page.RailTitle(),
			Rail =
			[
				new UiConfigList
				{
					Key = "hub-list",
					Label = Strings.Page.RailTitle(),
					Children = railItems
				}
			],
			Detail = detail
		};
	}

	/// <summary>One connection's rail entry and detail card with its own reactive states.</summary>
	private sealed class ConnectionCard
	{
		private readonly HubServices _services;
		private readonly ProviderDescriptor? _descriptor;
		private readonly UiState<string> _banner = new(string.Empty);
		private readonly UiState<string> _bannerColor = new(WidgetChromeBridge.Warning);
		private readonly UiState<string> _statusLine = new(string.Empty);
		private readonly UiState<string> _providerStatus = new(string.Empty);
		private readonly UiState<string> _modelsSummary = new(string.Empty);
		private readonly UiState<string> _inventoryEmpty = new(string.Empty);
		private readonly UiState<string> _historySummary = new(string.Empty);
		private readonly List<TextSlot> _metricSlots = [];
		private readonly List<TextSlot> _modelSlots = [];
		private readonly List<TextSlot> _inventorySlots = [];
		private readonly List<TextSlot> _incidentSlots = [];
		private readonly IReadOnlyList<QuickLink> _links;

		public ConnectionCard(
			HubServices services,
			ProviderConnection connection,
			int index,
			Dictionary<string, Uri> linkTargets,
			Dictionary<string, Func<IUiEventOrigin, CancellationToken, Task>> actions)
		{
			_services = services;
			Connection = connection;
			Index = index;
			_descriptor = services.Providers.FindDescriptor(connection.ProviderId);
			_links = QuickLinks.For(connection, _descriptor);

			for (var slot = 0; slot < MaxMetricSlots; slot++)
			{
				_metricSlots.Add(new TextSlot($"metric-{index}-{slot}"));
			}

			for (var slot = 0; slot < MaxModelSlots; slot++)
			{
				_modelSlots.Add(new TextSlot($"model-{index}-{slot}"));
			}

			for (var slot = 0; slot < MaxInventorySlots; slot++)
			{
				_inventorySlots.Add(new TextSlot($"inventory-{index}-{slot}"));
			}

			for (var slot = 0; slot < MaxIncidentSlots; slot++)
			{
				_incidentSlots.Add(new TextSlot($"incident-{index}-{slot}"));
			}

			for (var linkIndex = 0; linkIndex < _links.Count; linkIndex++)
			{
				linkTargets[$"open-link-{index}-{linkIndex}"] = _links[linkIndex].Url;
			}

			actions[$"export-{index}"] = ExportAsync;
		}

		public ProviderConnection Connection { get; }

		public int Index { get; }

		public UiState<string> RailStatus { get; } = new(string.Empty);

		public UiState<string> RailSeverity { get; } = new(string.Empty);

		public UiConfigStack Build()
		{
			var children = new List<UiElement>
			{
				new UiHeading { Key = $"heading-{Index}", Text = UiText.Of(Connection.Name) },
				new UiTextRun
				{
					Key = $"provider-{Index}",
					Text = ProviderLine(),
					Size = 0.04,
					MinSize = 0.03,
					Role = UiValue.Of(UiComponentTextRoles.Secondary),
					MaxLines = 2,
					Wrap = UiValue.Of(true)
				},
				new UiWhen
				{
					Key = $"banner-wrap-{Index}",
					Condition = () => _banner.Value.Length > 0,
					Content = () => new UiStack
					{
						Key = $"banner-{Index}",
						Direction = UiValue.Of(UiComponentDirections.Horizontal),
						Align = UiValue.Of(UiComponentAlignments.Start),
						Padding = 0.025,
						Gap = 0.02,
						Background = UiValue.Of("#1a0b1220"),
						Children =
						[
							new UiTextRun
							{
								Key = $"banner-text-{Index}",
								Text = UiText.From(() => _banner.Value),
								Size = 0.045,
								MinSize = 0.032,
								Color = UiValue.From(() => _bannerColor.Value),
								Weight = UiValue.Of(UiComponentTextWeights.Bold),
								Wrap = UiValue.Of(true),
								MaxLines = 4
							}
						]
					}
				},
				new UiStack
				{
					Key = $"status-row-{Index}",
					Direction = UiValue.Of(UiComponentDirections.Horizontal),
					Align = UiValue.Of(UiComponentAlignments.Center),
					Justify = UiValue.Of(UiComponentJustify.SpaceBetween),
					Gap = 0.02,
					Children =
					[
						new UiTextRun
						{
							Key = $"status-line-{Index}",
							Text = UiText.From(() => _statusLine.Value),
							Size = 0.042,
							MinSize = 0.03,
							Role = UiValue.Of(UiComponentTextRoles.Secondary),
							Wrap = UiValue.Of(true),
							MaxLines = 2,
							Fill = UiValue.Of(true)
						},
						new UiConfigButton
						{
							Key = $"refresh-{Index}",
							Label = Strings.Common.Refresh(),
							Variant = UiValue.Of(UiButtonVariants.Primary),
							Events =
							[
								UiEventHandler.OnAsync(
									UiConfigEvents.Activate,
									async cancellationToken => await _services.Usage.RefreshAsync(Connection.Id, force: false, cancellationToken).ConfigureAwait(false))
							]
						}
					]
				}
			};

			children.Add(SectionHeading($"usage-heading-{Index}", Strings.Page.UsageHeading()));
			foreach (var slot in _metricSlots)
			{
				children.Add(slot.Build(primarySize: 0.052, secondarySize: 0.038, trailing: true));
			}

			children.Add(SectionHeading($"status-heading-{Index}", Strings.Page.StatusHeading()));
			children.Add(new UiTextRun
			{
				Key = $"provider-status-{Index}",
				Text = UiText.From(() => _providerStatus.Value),
				Size = 0.045,
				MinSize = 0.032,
				Wrap = UiValue.Of(true),
				MaxLines = 3
			});
			foreach (var slot in _incidentSlots)
			{
				children.Add(slot.Build(primarySize: 0.04, secondarySize: 0.03, trailing: false));
			}

			children.Add(SectionHeading($"models-heading-{Index}", Strings.Page.ModelsHeading()));
			children.Add(ReactiveText($"models-summary-{Index}", _modelsSummary, secondary: true));
			foreach (var slot in _modelSlots)
			{
				children.Add(slot.Build(primarySize: 0.045, secondarySize: 0.034, trailing: false));
			}

			if (_links.Count > 0)
			{
				children.Add(SectionHeading($"links-heading-{Index}", Strings.Page.LinksHeading()));
				var linkButtons = new List<UiElement>();
				for (var linkIndex = 0; linkIndex < _links.Count; linkIndex++)
				{
					var link = _links[linkIndex];
					linkButtons.Add(new UiConfigButton
					{
						Key = $"open-link-{Index}-{linkIndex}",
						Label = LocalizedText.FromLiteral(link.Label),
						Variant = UiValue.Of(UiButtonVariants.Secondary),
						Events = [UiEventHandler.On(UiConfigEvents.Activate, () => { })]
					});
				}

				children.Add(new UiStack
				{
					Key = $"links-{Index}",
					Direction = UiValue.Of(UiComponentDirections.Horizontal),
					Gap = 0.02,
					Align = UiValue.Of(UiComponentAlignments.Center),
					Children = linkButtons
				});
			}

			children.Add(SectionHeading($"credentials-heading-{Index}", Strings.Page.CredentialsHeading()));
			foreach (var slot in _inventorySlots)
			{
				children.Add(slot.Build(primarySize: 0.045, secondarySize: 0.034, trailing: false));
			}

			children.Add(new UiWhen
			{
				Key = $"inventory-empty-wrap-{Index}",
				Condition = () => _inventoryEmpty.Value.Length > 0,
				Content = () => ReactiveText($"inventory-empty-{Index}", _inventoryEmpty, secondary: true)
			});
			children.Add(ReactiveText($"controls-note-{Index}", UiText.Of(Strings.Page.ControlsNote()), secondary: true));

			children.Add(SectionHeading($"history-heading-{Index}", Strings.Page.HistoryHeading()));
			children.Add(ReactiveText($"history-summary-{Index}", _historySummary, secondary: true));
			children.Add(new UiConfigButton
			{
				Key = $"export-{Index}",
				Label = Strings.Page.ExportHistory(),
				Variant = UiValue.Of(UiButtonVariants.Ghost),
				Events = [UiEventHandler.On(UiConfigEvents.Activate, () => { })]
			});

			return new UiConfigStack
			{
				Key = $"card-{Index}",
				Gap = UiValue.Of(UiStackGaps.Medium),
				Children = children
			};
		}

		public void Update()
		{
			var now = _services.Time.GetUtcNow();
			var snapshot = _services.Snapshots.Get(Connection.Id);
			UpdateStatus(snapshot, now);
			UpdateMetrics(snapshot);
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
				RailStatus.Set(LocalizedTexts.Resolve(Strings.Page.RailWaiting()));
				RailSeverity.Set(string.Empty);
				return;
			}

			var updated = snapshot.FetchedAt is { } fetchedAt
				? LocalizedTexts.Resolve(Strings.Page.StatusLineOk(
					Literal(UsageText.FormatTimestamp(fetchedAt)),
					Literal(UsageText.FormatAge(now - fetchedAt))))
				: string.Empty;

			switch (snapshot.Status)
			{
				case ConnectionStatus.Ok:
					_banner.Set(string.Empty);
					_statusLine.Set(updated);
					RailStatus.Set(LocalizedTexts.Resolve(Strings.Page.RailOk()));
					RailSeverity.Set("success");
					break;

				case ConnectionStatus.Stale:
					var title = UsageText.FailureTitle(snapshot.Failure);
					_banner.Set(string.IsNullOrWhiteSpace(snapshot.FailureMessage)
						? LocalizedTexts.Resolve(Strings.Page.BannerStale(
							Literal(title),
							Literal(snapshot.FetchedAt is { } staleAt ? UsageText.FormatTimestamp(staleAt) : string.Empty)))
						: LocalizedTexts.Resolve(Strings.Page.BannerStaleWithDetail(
							Literal(title),
							Literal(snapshot.FailureMessage),
							Literal(snapshot.FetchedAt is { } staleAt2 ? UsageText.FormatTimestamp(staleAt2) : string.Empty))));
					_bannerColor.Set(WidgetChromeBridge.Warning);
					_statusLine.Set(snapshot.FetchedAt is { } staleFetch
						? LocalizedTexts.Resolve(Strings.Page.StatusLineStale(
							Literal(UsageText.FormatTimestamp(staleFetch)),
							Literal(UsageText.FormatAge(now - staleFetch))))
						: string.Empty);
					RailStatus.Set(LocalizedTexts.Resolve(Strings.Page.RailStale()));
					RailSeverity.Set("warning");
					break;

				default:
					_banner.Set(LocalizedTexts.Resolve(Strings.Page.BannerError(Literal(UsageText.DescribeFailure(snapshot)))));
					_bannerColor.Set(WidgetChromeBridge.Error);
					_statusLine.Set(snapshot.AttemptedAt is { } attemptedAt
						? LocalizedTexts.Resolve(Strings.Page.StatusLineError(Literal(UsageText.FormatTimestamp(attemptedAt))))
						: LocalizedTexts.Resolve(Strings.Page.BannerError(Literal(UsageText.DescribeFailure(snapshot)))));
					RailStatus.Set(LocalizedTexts.Resolve(Strings.Page.RailError()));
					RailSeverity.Set("error");
					break;
			}
		}

		private void UpdateMetrics(ConnectionSnapshot? snapshot)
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

				var resets = UsageText.ResetsLine(metric);
				if (resets.Length > 0)
				{
					details.Add(resets);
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

				_metricSlots[slot].Show(metric.Label, string.Join(" · ", details), UsageText.ValueText(metric));
			}
		}

		private void UpdateProviderStatus()
		{
			var status = _services.Statuses.Get(Connection.Id);
			if (status is null || status.Indicator == StatusIndicator.Unknown)
			{
				_providerStatus.Set(LocalizedTexts.Resolve(Strings.Page.StatusUnknown()));
				foreach (var slot in _incidentSlots)
				{
					slot.Hide();
				}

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

			_providerStatus.Set(string.IsNullOrWhiteSpace(status.Description)
				? indicator
				: LocalizedTexts.Resolve(Strings.Page.StatusKnown(Literal(indicator), Literal(status.Description))));

			for (var slot = 0; slot < _incidentSlots.Count; slot++)
			{
				if (slot < status.Incidents.Count)
				{
					var incident = status.Incidents[slot];
					_incidentSlots[slot].Show(
						LocalizedTexts.Resolve(Strings.Page.IncidentLine(Literal(incident.Name), Literal(incident.Status))),
						incident.Url ?? string.Empty,
						string.Empty);
				}
				else
				{
					_incidentSlots[slot].Hide();
				}
			}
		}

		private void UpdateModels(ConnectionSnapshot? snapshot, DateTimeOffset now)
		{
			var catalogue = _services.Models.Get(Connection.Id);
			var error = _services.Models.ErrorOf(Connection.Id);
			if (catalogue is null)
			{
				_modelsSummary.Set(error is not null
					? LocalizedTexts.Resolve(Strings.Page.ModelsError(Literal(error)))
					: snapshot is { Status: ConnectionStatus.Error }
						? LocalizedTexts.Resolve(Strings.Page.ModelsUnavailable())
						: LocalizedTexts.Resolve(Strings.Page.ModelsNone()));
				foreach (var slot in _modelSlots)
				{
					slot.Hide();
				}

				return;
			}

			var shown = Math.Min(catalogue.Models.Count, _modelSlots.Count);
			var when = UsageText.FormatTimestamp(catalogue.FetchedAt);
			var age = UsageText.FormatAge(now - catalogue.FetchedAt);
			_modelsSummary.Set(catalogue.Models.Count > shown
				? LocalizedTexts.Resolve(Strings.Page.ModelsSummaryTruncated(Literal(catalogue.Models.Count.ToString(CultureInfo.InvariantCulture)), Literal(when), Literal(age)))
				: LocalizedTexts.Resolve(Strings.Page.ModelsSummary(Literal(catalogue.Models.Count.ToString(CultureInfo.InvariantCulture)), Literal(when), Literal(age))));

			for (var slot = 0; slot < _modelSlots.Count; slot++)
			{
				if (slot >= shown)
				{
					_modelSlots[slot].Hide();
					continue;
				}

				var model = catalogue.Models[slot];
				_modelSlots[slot].Show(model.Name ?? model.Id, ModelDetails(model), string.Empty);
			}
		}

		private static string ModelDetails(ModelInfo model)
		{
			var parts = new List<string>();
			if (!string.Equals(model.Name, model.Id, StringComparison.Ordinal))
			{
				parts.Add(model.Id);
			}

			if (model.Type is { Length: > 0 } type)
			{
				parts.Add(type);
			}

			if (model.ContextLimit is { } context)
			{
				parts.Add(LocalizedTexts.Resolve(Strings.Page.ModelContext(Literal(context.ToString(CultureInfo.InvariantCulture)))));
			}

			if (model.OutputLimit is { } output)
			{
				parts.Add(LocalizedTexts.Resolve(Strings.Page.ModelOutput(Literal(output.ToString(CultureInfo.InvariantCulture)))));
			}

			if (model.InputPricePerMillion is { } inputPrice)
			{
				parts.Add(model.Currency is { Length: > 0 } inputCurrency
					? LocalizedTexts.Resolve(Strings.Page.ModelInputPrice(Literal(UsageText.Number(inputPrice)), Literal(inputCurrency)))
					: LocalizedTexts.Resolve(Strings.Page.ModelInputPriceNoCurrency(Literal(UsageText.Number(inputPrice)))));
			}

			if (model.OutputPricePerMillion is { } outputPrice)
			{
				parts.Add(model.Currency is { Length: > 0 } outputCurrency
					? LocalizedTexts.Resolve(Strings.Page.ModelOutputPrice(Literal(UsageText.Number(outputPrice)), Literal(outputCurrency)))
					: LocalizedTexts.Resolve(Strings.Page.ModelOutputPriceNoCurrency(Literal(UsageText.Number(outputPrice)))));
			}

			foreach (var allowance in model.Allowances)
			{
				parts.Add(LocalizedTexts.Resolve(Strings.Page.ModelAllowance(Literal(allowance.Plan), Literal(allowance.Value))));
			}

			parts.AddRange(model.Notes);
			return string.Join(" · ", parts);
		}

		private void UpdateInventory(ConnectionSnapshot? snapshot)
		{
			var items = snapshot is { Status: ConnectionStatus.Ok or ConnectionStatus.Stale } ? snapshot.Inventory : [];
			for (var slot = 0; slot < _inventorySlots.Count; slot++)
			{
				if (slot < items.Count)
				{
					var item = items[slot];
					var head = LocalizedTexts.Resolve(Strings.Page.InventoryItem(Literal(item.Kind), Literal(item.Label)));
					_inventorySlots[slot].Show(item.Detail is { Length: > 0 } detail ? LocalizedTexts.Resolve(Strings.Page.InventoryDetail(Literal(head), Literal(detail))) : head, string.Empty, string.Empty);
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
			var history = _services.History.Get(Connection.Id);
			var samples = history?.Metrics.Sum(metric => metric.Samples.Count) ?? 0;
			_historySummary.Set(history is null || samples == 0
				? LocalizedTexts.Resolve(Strings.Page.HistoryEmpty())
				: LocalizedTexts.Resolve(Strings.Page.HistorySummary(
					Literal(samples.ToString(CultureInfo.InvariantCulture)),
					Literal(history.Metrics.Count.ToString(CultureInfo.InvariantCulture)))));
		}

		private async Task ExportAsync(IUiEventOrigin origin, CancellationToken cancellationToken)
		{
			var history = _services.History.Get(Connection.Id);
			if (history is null || history.Metrics.Sum(metric => metric.Samples.Count) == 0)
			{
				await origin.ReportFailureAsync(Strings.Actions.Export.Empty(), cancellationToken).ConfigureAwait(false);
				return;
			}

			var json = _services.History.ExportJson([Connection], Connection.Id, _services.Time.GetUtcNow());
			var data = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[ExportViews.JsonKey] = JsonSerializer.SerializeToElement(json),
				[ExportViews.NameKey] = JsonSerializer.SerializeToElement(Connection.Name)
			};
			var opened = await origin.ShowModalAsync(
				new MacroDeck.Sdk.Ui.ModalDefinition
				{
					ViewId = ModalViewIds.Export,
					Title = Strings.Page.ExportTitle(),
					Data = data
				},
				cancellationToken).ConfigureAwait(false);
			if (!opened)
			{
				await origin.ReportFailureAsync(Strings.Page.OpenFailed(), cancellationToken).ConfigureAwait(false);
			}
		}

		private UiText ProviderLine()
		{
			var provider = _descriptor is null
				? Connection.ProviderId
				: LocalizedTexts.Resolve(_descriptor.DisplayName);
			var line = _descriptor?.Experimental == true
				? $"{provider} · {LocalizedTexts.Resolve(Strings.Page.ExperimentalBadge())}"
				: provider;
			return UiText.From(() => line);
		}

		private static UiHeading SectionHeading(string key, LocalizedText text)
		{
			return new UiHeading { Key = key, Text = text };
		}

		private static UiTextRun ReactiveText(string key, UiState<string> state, bool secondary)
		{
			return ReactiveText(key, UiText.From(() => state.Value), secondary);
		}

		private static UiTextRun ReactiveText(string key, UiText text, bool secondary)
		{
			return new UiTextRun
			{
				Key = key,
				Text = text,
				Size = 0.042,
				MinSize = 0.03,
				Role = secondary ? UiValue.Of(UiComponentTextRoles.Secondary) : UiValue.Of(UiComponentTextRoles.Primary),
				Wrap = UiValue.Of(true),
				MaxLines = 4
			};
		}

		private static LocalizedText Literal(string text) => LocalizedText.FromLiteral(text);
	}

	/// <summary>A text element shown only while it has content: title, secondary line and trailing value.</summary>
	private sealed class TextSlot
	{
		private readonly UiState<bool> _visible = new(false);
		private readonly UiState<string> _title = new(string.Empty);
		private readonly UiState<string> _secondary = new(string.Empty);
		private readonly UiState<string> _trailing = new(string.Empty);

		public TextSlot(string key)
		{
			Key = key;
		}

		public string Key { get; }

		public void Show(string title, string secondary, string trailing)
		{
			_title.Set(title);
			_secondary.Set(secondary);
			_trailing.Set(trailing);
			_visible.Set(true);
		}

		public void Hide()
		{
			_visible.Set(false);
		}

		public UiWhen Build(double primarySize, double secondarySize, bool trailing)
		{
			var left = new UiStack
			{
				Key = $"{Key}-left",
				Fill = UiValue.Of(true),
				Gap = 0.004,
				Children =
				[
					new UiTextRun
					{
						Key = $"{Key}-title",
						Text = UiText.From(() => _title.Value),
						Size = primarySize,
						MinSize = secondarySize,
						Weight = UiValue.Of(UiComponentTextWeights.Bold),
						Wrap = UiValue.Of(true),
						MaxLines = 2
					},
					new UiWhen
					{
						Key = $"{Key}-secondary-wrap",
						Condition = () => _secondary.Value.Length > 0,
						Content = () => new UiTextRun
						{
							Key = $"{Key}-secondary",
							Text = UiText.From(() => _secondary.Value),
							Size = secondarySize,
							MinSize = secondarySize * 0.75,
							Role = UiValue.Of(UiComponentTextRoles.Secondary),
							Wrap = UiValue.Of(true),
							MaxLines = 3
						}
					}
				]
			};

			var children = new List<UiElement> { left };
			if (trailing)
			{
				children.Add(new UiTextRun
				{
					Key = $"{Key}-value",
					Text = UiText.From(() => _trailing.Value),
					Size = primarySize,
					MinSize = secondarySize,
					Weight = UiValue.Of(UiComponentTextWeights.Bold),
					Align = UiValue.Of(UiComponentAlignments.End),
					Wrap = UiValue.Of(true),
					MaxLines = 2
				});
			}

			return new UiWhen
			{
				Key = $"{Key}-wrap",
				Condition = () => _visible.Value,
				Content = () => new UiStack
				{
					Key = Key,
					Direction = UiValue.Of(UiComponentDirections.Horizontal),
					Justify = UiValue.Of(UiComponentJustify.SpaceBetween),
					Align = UiValue.Of(UiComponentAlignments.Center),
					Gap = 0.02,
					Children = children
				}
			};
		}
	}
}

/// <summary>Colours shared with the page without depending on widget code.</summary>
internal static class WidgetChromeBridge
{
	public const string Warning = "#f59e0b";
	public const string Error = "#ef4444";
}
