using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Actions;
using ItaiMarom.AiUsagePlugin.ConfigFlow;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Events;
using ItaiMarom.AiUsagePlugin.Pages;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using ItaiMarom.AiUsagePlugin.Variables;
using ItaiMarom.AiUsagePlugin.Widgets;
using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.ConfigFlow;
using MacroDeck.Sdk.Events;
using MacroDeck.Sdk.Issues;
using MacroDeck.Sdk.Ui;
using MacroDeck.Sdk.Variables;
using MacroDeck.Sdk.Widgets;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using MacroDeck.Ui.Widgets;
using Serilog;

namespace ItaiMarom.AiUsagePlugin;

/// <summary>
/// The plugin's integration: owns the central usage service and exposes it as configuration flows,
/// four widget types, variables, events, actions, issues and the hub page. Every surface reads the same
/// snapshot store, so widgets, variables, alerts and the page always agree.
/// </summary>
internal sealed class PluginIntegration : IPluginIntegration,
	IConfigFlowProvider,
	IWidgetTypeProvider,
	IUiProvider,
	IVariableProvider,
	IEventProvider,
	IDynamicEventOptionsProvider,
	IIntegrationIssueProvider,
	IAsyncDisposable
{
	private const string IssuePrefix = "connection-";
	private const string HubPageId = "hub";

	private static readonly string[] _widgetTypeIds =
	[
		UsageTileWidget.TypeId,
		UsageBoardWidget.TypeId
	];

	private readonly ProviderRegistry _providers;
	private readonly SnapshotStore _snapshots;
	private readonly ModelCatalogueStore _models;
	private readonly ProviderStatusStore _statuses;
	private readonly UsageService _usage;
	private readonly ProviderStatusService _statusService;
	private readonly HistoryStore _history;
	private readonly UsageVariableProvider _variables;
	private readonly UsageEventEvaluator _eventEvaluator;
	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;
	private readonly ILogger _logger;

	private readonly Dictionary<string, string> _registeredWidgetTypes = new(StringComparer.Ordinal);
	private IReadOnlyList<WidgetTypeDescriptor> _widgetTypes = [];
	private IVariableApi? _hostVariables;
	private CancellationTokenSource? _eventLoopCancellation;
	private Task? _eventLoop;
	private int _eventLoopRunning;

	public PluginIntegration(
		ProviderRegistry providers,
		SnapshotStore snapshots,
		ModelCatalogueStore models,
		ProviderStatusStore statuses,
		UsageService usage,
		ProviderStatusService statusService,
		HistoryStore history,
		UsageVariableProvider variables,
		UsageEventEvaluator eventEvaluator,
		IHttpClientFactory httpClientFactory,
		TimeProvider time,
		ILogger logger)
	{
		_providers = providers;
		_snapshots = snapshots;
		_models = models;
		_statuses = statuses;
		_usage = usage;
		_statusService = statusService;
		_history = history;
		_variables = variables;
		_eventEvaluator = eventEvaluator;
		_httpClientFactory = httpClientFactory;
		_time = time;
		_logger = logger.ForContext<PluginIntegration>();

		Actions =
		[
			new RefreshUsageAction(usage),
			new ExportHistoryAction(usage, history, time),
			new OpenQuickLinkAction(usage, providers),
			new OpenHubAction()
		];

		_snapshots.Changed += OnSnapshotChanged;
		_statuses.Changed += OnStoreChanged;
		_models.Changed += OnStoreChanged;
	}

	public IReadOnlyList<IActionDefinition> Actions { get; }

	public bool AllowsMultipleConfigurations => true;

	public bool RequiresConfiguration => true;

	public string ProviderName => UsageEvents.ProviderName;

	public IReadOnlyList<EventDefinition> EventDefinitions => UsageEvents.Definitions;

	public IReadOnlyList<UiPageDeclaration> Pages { get; } =
	[
		new UiPageDeclaration { Id = HubPageId, Title = Strings.Page.Title() }
	];

	public IReadOnlyList<UiSurfaceDeclaration> Surfaces { get; } =
	[
		new() { Kind = UiSurfaceKinds.Widget, SessionMode = UiSessionModes.Shared },
		new() { Kind = UiSurfaceKinds.Preview, SessionMode = UiSessionModes.Shared },
		new() { Kind = UiSurfaceKinds.Config, SessionMode = UiSessionModes.Exclusive },
		new() { Kind = UiSurfaceKinds.Dialog, SessionMode = UiSessionModes.Exclusive },
		new() { Kind = UiSurfaceKinds.Page, SessionMode = UiSessionModes.Exclusive }
	];

	public IConfigFlow CreateConfigFlow()
	{
		return new UsageConfigFlow(_providers, _httpClientFactory, _time, _logger);
	}

	public async Task InitializeAsync(IIntegrationContext context)
	{
		_eventEvaluator.Attach(context.Events, context.Notifications);

		var connections = await ConnectionLoader.ReadAsync(context.Config, CancellationToken.None).ConfigureAwait(false);
		_history.Attach(context.Storage);
		await _history.ConfigureAsync([.. connections.Select(connection => connection.Id)], CancellationToken.None).ConfigureAwait(false);
		_usage.Configure(connections);
		_statusService.Configure(connections);
		_hostVariables = context.Variables;

		// The host registers eager variables from the declarations it last read; tell it to read them
		// again now that the saved connections are loaded so per-connection variables appear.
		await NotifyVariableDeclarationsChangedAsync().ConfigureAwait(false);

		StartEventLoop();
		_eventEvaluator.Trigger();

		_logger.Information("Loaded {ConnectionCount} connection(s).", connections.Count);
	}

	public async Task ShutdownAsync()
	{
		_eventEvaluator.Attach(null, null);
		_hostVariables = null;
		await StopEventLoopAsync().ConfigureAwait(false);
		await _statusService.StopAsync().ConfigureAwait(false);
	}

	public Task InitializeAsync(IWidgetTypeProviderContext context, CancellationToken cancellationToken = default)
	{
		_widgetTypes = [UsageTileWidget.Descriptor(), UsageBoardWidget.Descriptor()];
		return RegisterWidgetTypesAsync(context, cancellationToken);
	}

	public IReadOnlyList<WidgetTypeDescriptor> GetWidgetTypes() => _widgetTypes;

	private async Task RegisterWidgetTypesAsync(IWidgetTypeProviderContext context, CancellationToken cancellationToken)
	{
		foreach (var descriptor in _widgetTypes)
		{
			var registration = await HostCalls.RunAsync(
				() => context.RegisterWidgetTypeAsync(descriptor, cancellationToken),
				cancellationToken).ConfigureAwait(false);
			_registeredWidgetTypes[descriptor.Id] = registration.WidgetTypeId;
		}
	}

	public Task<IUiSession?> CreateSessionAsync(UiSessionRequest request, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var surface = request.Surface;

		if (surface.Kind == UiSurfaceKinds.Page)
		{
			var pageId = Attribute(surface, UiPageSurfaceAttributes.PageId);
			if (IsMine(pageId, HubPageId))
			{
				return Task.FromResult<IUiSession?>(CreateHubSession(surface, modal: false));
			}

			return Task.FromResult<IUiSession?>(null);
		}

		if (surface.Kind == UiSurfaceKinds.Dialog)
		{
			var viewId = Attribute(surface, UiDialogSurfaceAttributes.ViewId);
			if (IsMine(viewId, ModalViewIds.Hub))
			{
				return Task.FromResult<IUiSession?>(CreateHubSession(surface, modal: true));
			}

			if (IsMine(viewId, ModalViewIds.QuickLinks))
			{
				var (root, links) = QuickLinksView.Build(surface, _usage, _providers);
				var view = new UiView(surface, ModalChrome.Wrap(root));
				return Task.FromResult<IUiSession?>(new LinkSession(view, links));
			}

			if (IsMine(viewId, ModalViewIds.Export))
			{
				var view = new UiView(surface, ModalChrome.Wrap(ExportViews.Build(surface)));
				return Task.FromResult<IUiSession?>(new UsageWidgetSession(view));
			}

			return Task.FromResult<IUiSession?>(null);
		}

		var widgetTypeId = ResolveWidgetType(surface);
		if (widgetTypeId is null)
		{
			return Task.FromResult<IUiSession?>(null);
		}

		var registeredId = _registeredWidgetTypes.TryGetValue(widgetTypeId, out var id) ? id : widgetTypeId;
		var reportedId = Attribute(surface, surface.Kind == UiSurfaceKinds.Config
			? UiConfigSurfaceAttributes.WidgetType
			: UiWidgetSurfaceAttributes.WidgetType);

		// The host may stamp a surface with the local id, the registered id or a qualified id; accept
		// whichever form the attribute carries.
		if (UiWidgetSurface.IsConfigurationFor(surface, registeredId) ||
			UiWidgetSurface.IsConfigurationFor(surface, widgetTypeId) ||
			(reportedId is not null && UiWidgetSurface.IsConfigurationFor(surface, reportedId)))
		{
			var root = widgetTypeId == UsageTileWidget.TypeId
				? UsageTileWidget.BuildConfiguration(surface, _usage.Connections, _snapshots.Get)
				: UsageBoardWidget.BuildConfiguration(surface, _usage.Connections, _snapshots.Get);
			return Task.FromResult<IUiSession?>(new UsageWidgetSession(new UiView(surface, root)));
		}

		if (UiWidgetSurface.IsFor(surface, registeredId) ||
			UiWidgetSurface.IsFor(surface, widgetTypeId) ||
			(reportedId is not null && UiWidgetSurface.IsFor(surface, reportedId)))
		{
			return Task.FromResult<IUiSession?>(CreateWidgetSession(surface, widgetTypeId));
		}

		return Task.FromResult<IUiSession?>(null);
	}

	private LinkSession CreateHubSession(UiSurface surface, bool modal)
	{
		var services = new HubServices(_usage, _snapshots, _models, _statuses, _providers, _history, _time);
		if (modal)
		{
			var dialog = new HubDialogController(services);
			var dialogView = new UiView(surface, dialog.Root);
			Action<Guid> onDialogSnapshots = _ => dialog.Update();
			Action<Guid> onDialogModels = _ => dialog.Update();
			Action<Guid> onDialogStatuses = _ => dialog.Update();
			_snapshots.Changed += onDialogSnapshots;
			_models.Changed += onDialogModels;
			_statuses.Changed += onDialogStatuses;
			var dialogUnsubscribe = new List<Action>
			{
				() => _snapshots.Changed -= onDialogSnapshots,
				() => _models.Changed -= onDialogModels,
				() => _statuses.Changed -= onDialogStatuses
			};
			return new LinkSession(dialogView, dialog.Links, dialog.Actions, dialogUnsubscribe, dialog.Update);
		}

		var controller = new HubController(services);
		var view = new UiView(surface, controller.Root);
		Action<Guid> onSnapshots = _ => controller.Update();
		Action<Guid> onModels = _ => controller.Update();
		Action<Guid> onStatuses = _ => controller.Update();
		_snapshots.Changed += onSnapshots;
		_models.Changed += onModels;
		_statuses.Changed += onStatuses;
		var unsubscribe = new List<Action>
		{
			() => _snapshots.Changed -= onSnapshots,
			() => _models.Changed -= onModels,
			() => _statuses.Changed -= onStatuses
		};

		return new LinkSession(view, controller.Links, controller.Actions, unsubscribe, controller.Update);
	}

	private UsageWidgetSession CreateWidgetSession(UiSurface surface, string widgetTypeId)
	{
		var controller = widgetTypeId == UsageTileWidget.TypeId
			? UsageTileWidget.BuildView(surface, _snapshots.Get, _time)
			: UsageBoardWidget.BuildView(surface, _snapshots.Get, _history.Get, _time, StaticMetricLabel);
		var view = new UiView(surface, controller.Root);
		Action<Guid> onSnapshots = _ => controller.Update();
		Action<Guid> onHistory = _ => controller.Update();
		_snapshots.Changed += onSnapshots;
		_history.Changed += onHistory;
		return new UsageWidgetSession(
			view,
			[
				() => _snapshots.Changed -= onSnapshots,
				() => _history.Changed -= onHistory
			],
			controller.Update,
			TimeSpan.FromSeconds(30));
	}

	private string? StaticMetricLabel(Guid connectionId, string metricId)
	{
		var connection = _usage.Connections.FirstOrDefault(item => item.Id == connectionId);
		return connection is null
			? null
			: MetricCatalogue.Static(connection)
				.FirstOrDefault(metric => string.Equals(metric.Id, metricId, StringComparison.Ordinal))?.Label;
	}

	private string? ResolveWidgetType(UiSurface surface)
	{
		var reported = Attribute(surface, surface.Kind == UiSurfaceKinds.Config
			? UiConfigSurfaceAttributes.WidgetType
			: UiWidgetSurfaceAttributes.WidgetType);

		foreach (var widgetTypeId in _widgetTypeIds)
		{
			if (IsMine(reported, widgetTypeId) ||
				(_registeredWidgetTypes.TryGetValue(widgetTypeId, out var registered) && string.Equals(reported, registered, StringComparison.Ordinal)))
			{
				return widgetTypeId;
			}
		}

		return null;
	}

	private static string? Attribute(UiSurface surface, string key)
	{
		return surface.Attributes.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;
	}

	private static bool IsMine(string? value, string localId)
	{
		return value is not null &&
			(value == localId || value.EndsWith("::" + localId, StringComparison.Ordinal));
	}

	// ----- Variables -----

	public IReadOnlyList<VariableDefinition> Variables => _variables.Variables;

	public IReadOnlyList<VariableDefinition> DeclaredVariables => UsageVariableProvider.DeclaredVariables;

	public bool VariablesDependOnConfiguration => UsageVariableProvider.VariablesDependOnConfiguration;

	public bool SupportsCatalog => UsageVariableProvider.SupportsCatalog;

	public bool SupportsSearch => UsageVariableProvider.SupportsSearch;

	public string CatalogName => UsageVariableProvider.CatalogName;

	public ValueTask<VariableReading> ReadAsync(string localId, CancellationToken cancellationToken = default)
	{
		return _variables.ReadAsync(localId, cancellationToken);
	}

	public ValueTask<VariableDefinition?> ResolveAsync(string localId, CancellationToken cancellationToken = default)
	{
		return _variables.ResolveAsync(localId, cancellationToken);
	}

	public ValueTask<VariableCatalogPage> DiscoverAsync(VariableCatalogQuery query, CancellationToken cancellationToken = default)
	{
		return _variables.DiscoverAsync(query, cancellationToken);
	}

	public ValueTask<IReadOnlyList<VariableValue>> SubscribeAsync(
		IReadOnlyCollection<string> localIds,
		CancellationToken cancellationToken = default)
	{
		// Pull model: the host reads each bound variable at its declared refresh interval from the
		// central snapshot, so nothing is pushed here.
		return new ValueTask<IReadOnlyList<VariableValue>>([]);
	}

	// ----- Event dynamic options -----

	public Task<DynamicOptionsResult> GetEventOptionsAsync(EventOptionsContext context, CancellationToken cancellationToken)
	{
		if (context.ParameterName == UsageEvents.ConnectionParameter)
		{
			var allowAny = context.EventId is UsageEvents.AuthFailureId or UsageEvents.StaleDataId or UsageEvents.ProviderStatusId;
			var filter = context.Filter?.Trim();
			var options = new List<ActionParameterOption>();
			if (allowAny)
			{
				options.Add(new ActionParameterOption { Value = UsageEvents.AnyConnection, Label = Strings.Events.AnyConnection() });
			}

			options.AddRange(_usage.Connections
				.OrderBy(connection => connection.Name, StringComparer.OrdinalIgnoreCase)
				.Where(connection => string.IsNullOrEmpty(filter) || connection.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
				.Select(connection => new ActionParameterOption
				{
					Value = connection.Id.ToString("D"),
					Label = LocalizedText.FromLiteral(connection.Name)
				}));

			return Task.FromResult(new DynamicOptionsResult { Options = options, CacheSeconds = 5 });
		}

		if (context.ParameterName == UsageEvents.MetricParameter)
		{
			var connectionId = context.CurrentParameters.TryGetValue(UsageEvents.ConnectionParameter, out var raw) ? raw as string : null;
			var connection = Guid.TryParse(connectionId, out var id)
				? _usage.Connections.FirstOrDefault(item => item.Id == id)
				: null;
			if (connection is null)
			{
				return Task.FromResult(new DynamicOptionsResult
				{
					Options = [],
					Error = Strings.Events.ChooseConnectionFirst()
				});
			}

			var filter = context.Filter?.Trim();
			var metrics = MetricCatalogue.Known(connection, _snapshots.Get(connection.Id))
				.Where(metric => string.IsNullOrEmpty(filter) ||
					metric.Label.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
					metric.Id.Contains(filter, StringComparison.OrdinalIgnoreCase))
				.Select(metric => new ActionParameterOption
				{
					Value = metric.Id,
					Label = LocalizedText.FromLiteral(metric.Label)
				})
				.ToList();

			return Task.FromResult(new DynamicOptionsResult
			{
				Options = metrics,
				Error = metrics.Count == 0 ? Strings.Events.NoMetricsYet() : null
			});
		}

		return Task.FromResult(new DynamicOptionsResult { Options = [] });
	}

	// ----- Issues -----

	public Task<IReadOnlyList<IntegrationIssue>> GetIssuesAsync(CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var issues = new List<IntegrationIssue>();
		foreach (var snapshot in _snapshots.GetAll())
		{
			var experimental = _providers.FindDescriptor(snapshot.ProviderId)?.Experimental == true;
			var hint = experimental ? " " + LocalizedTexts.Resolve(Strings.Issues.ExperimentalHint()) : string.Empty;
			Uri? help = experimental ? new Uri(CommunityLinks.ExperimentalIssueUrl) : null;
			if (snapshot.Status == ConnectionStatus.Error)
			{
				issues.Add(new IntegrationIssue
				{
					Id = IssuePrefix + snapshot.ConnectionId.ToString("N"),
					Title = Strings.Issues.Connection.Title(),
					Description = LocalizedText.FromLiteral(DescribeIssue(snapshot) + hint),
					Severity = IntegrationIssueSeverity.Error,
					ActionLabel = Strings.Issues.RetryNow(),
					HelpUrl = help
				});
			}
			else if (snapshot.Status == ConnectionStatus.Stale)
			{
				issues.Add(new IntegrationIssue
				{
					Id = IssuePrefix + snapshot.ConnectionId.ToString("N"),
					Title = Strings.Issues.Stale.Title(),
					Description = LocalizedText.FromLiteral(DescribeIssue(snapshot) + hint),
					Severity = IntegrationIssueSeverity.Warning,
					ActionLabel = Strings.Issues.RetryNow(),
					HelpUrl = help
				});
			}
		}

		return Task.FromResult<IReadOnlyList<IntegrationIssue>>(issues);
	}

	public async Task<IssueResolution> ResolveIssueAsync(string issueId, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (!issueId.StartsWith(IssuePrefix, StringComparison.Ordinal) ||
			!Guid.TryParseExact(issueId[IssuePrefix.Length..], "N", out var connectionId))
		{
			return IssueResolution.Failed(Strings.Issues.Unknown());
		}

		if (_usage.Connections.All(connection => connection.Id != connectionId))
		{
			return IssueResolution.Failed(Strings.Issues.Unknown());
		}

		try
		{
			await _usage.RefreshAsync(connectionId, force: true, cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception exception)
		{
			_logger.Debug("Issue retry for {ConnectionId} failed: {Reason}.", connectionId, exception.Message);
		}

		var snapshot = _snapshots.Get(connectionId);
		if (snapshot is { Status: ConnectionStatus.Ok })
		{
			return IssueResolution.Ok(Strings.Issues.Resolved());
		}

		var reason = snapshot is null ? LocalizedTexts.Resolve(Strings.Issues.Unknown()) : UsageText.DescribeFailure(snapshot);
		return IssueResolution.Failed(LocalizedText.FromLiteral(reason));
	}

	private static string DescribeIssue(ConnectionSnapshot snapshot)
	{
		var guidance = snapshot.Failure switch
		{
			FailureCategory.Authentication => Strings.Issues.Guidance.Authentication(),
			FailureCategory.Entitlement => Strings.Issues.Guidance.Entitlement(),
			FailureCategory.EndpointChanged => Strings.Issues.Guidance.EndpointChanged(),
			FailureCategory.Network => Strings.Issues.Guidance.Network(),
			FailureCategory.RateLimited => Strings.Issues.Guidance.RateLimited(),
			FailureCategory.ProviderError => Strings.Issues.Guidance.ProviderError(),
			FailureCategory.Rejected => Strings.Issues.Guidance.Rejected(),
			FailureCategory.InvalidResponse => Strings.Issues.Guidance.InvalidResponse(),
			FailureCategory.Configuration => Strings.Issues.Guidance.Configuration(),
			_ => Strings.Issues.Guidance.Unknown()
		};

		var guidanceText = LocalizedTexts.Resolve(guidance);
		var detail = string.IsNullOrWhiteSpace(snapshot.FailureMessage)
			? string.Empty
			: " (" + snapshot.FailureMessage + ")";
		return snapshot.Status == ConnectionStatus.Stale
			? LocalizedTexts.Resolve(Strings.Issues.Description.Stale(
				LocalizedText.FromLiteral(snapshot.ConnectionName),
				LocalizedText.FromLiteral(UsageText.FailureTitle(snapshot.Failure)),
				LocalizedText.FromLiteral(snapshot.FetchedAt is { } at ? UsageText.FormatTimestamp(at) : string.Empty),
				LocalizedText.FromLiteral(guidanceText + detail)))
			: LocalizedTexts.Resolve(Strings.Issues.Description.Error(
				LocalizedText.FromLiteral(snapshot.ConnectionName),
				LocalizedText.FromLiteral(guidanceText),
				LocalizedText.FromLiteral(detail.Trim())));
	}

	// ----- Event loop and store notifications -----

	private void OnSnapshotChanged(Guid connectionId)
	{
		_ = connectionId;
		_eventEvaluator.Trigger();

		// Eager variables are polled by the host; ask for a read on the next poll so they follow a
		// fresh snapshot instead of waiting for their own refresh interval.
		_ = RequestVariableRefreshAsync();
	}

	private void OnStoreChanged(Guid connectionId)
	{
		_ = connectionId;
		_eventEvaluator.Trigger();
	}

	private async Task NotifyVariableDeclarationsChangedAsync()
	{
		if (_hostVariables is not { } variables)
		{
			return;
		}

		try
		{
			await variables.NotifyDeclarationsChangedAsync().ConfigureAwait(false);
		}
		catch (Exception exception)
		{
			_logger.Debug("Variable declaration notice failed: {Reason}.", exception.Message);
		}
	}

	private async Task RequestVariableRefreshAsync()
	{
		if (_hostVariables is not { } variables)
		{
			return;
		}

		try
		{
			await variables.RequestRefreshAsync().ConfigureAwait(false);
		}
		catch (Exception exception)
		{
			_logger.Debug("Variable refresh request failed: {Reason}.", exception.Message);
		}
	}

	private void StartEventLoop()
	{
		if (Interlocked.Exchange(ref _eventLoopRunning, 1) == 1)
		{
			return;
		}

		_eventLoopCancellation = new CancellationTokenSource();
		var token = _eventLoopCancellation.Token;
		_eventLoop = Task.Run(async () =>
		{
			using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
			try
			{
				while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
				{
					_eventEvaluator.Trigger();
				}
			}
			catch (OperationCanceledException)
			{
			}
		});
	}

	public async ValueTask DisposeAsync()
	{
		_snapshots.Changed -= OnSnapshotChanged;
		_statuses.Changed -= OnStoreChanged;
		_models.Changed -= OnStoreChanged;
		_eventEvaluator.Attach(null, null);
		_hostVariables = null;
		await StopEventLoopAsync().ConfigureAwait(false);
	}

	private async Task StopEventLoopAsync()
	{
		if (Interlocked.Exchange(ref _eventLoopRunning, 0) == 0)
		{
			return;
		}

		_eventLoopCancellation?.Cancel();
		if (_eventLoop is { } loop)
		{
			try
			{
				await loop.ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
			}
		}

		_eventLoopCancellation?.Dispose();
		_eventLoopCancellation = null;
		_eventLoop = null;
	}
}
