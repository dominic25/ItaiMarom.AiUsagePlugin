using System.Net;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Actions;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Pages;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Plugin.Testing;
using MacroDeck.Plugin.Testing.Fakes;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Config;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Events;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using NUnit.Framework;
using Serilog;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class ActionTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
	private static readonly ILogger _logger = new LoggerConfiguration().CreateLogger();

	[OneTimeTearDown]
	public void DisposeLogger()
	{
		(_logger as IDisposable)?.Dispose();
	}

	private sealed class StubUi : IUiInteractions
	{
		public List<ModalDefinition> Modals { get; } = [];

		public Task<bool> ShowModalAsync(string? originClientId, ModalDefinition modal, CancellationToken cancellationToken = default)
		{
			Modals.Add(modal);
			return Task.FromResult(true);
		}

		public Task<ModalResult<T>> ShowModalAsync<T>(string? originClientId, ModalDefinition modal, CancellationToken cancellationToken = default)
		{
			throw new NotSupportedException();
		}
	}

	private static ActionExecutionContext Context(IUiInteractions? ui = null, bool withClient = true, params (string Key, object Value)[] parameters)
	{
		return new ActionExecutionContext
		{
			Ui = ui,
			OriginClientId = withClient ? "client-1" : null,
			Parameters = parameters.ToDictionary(pair => pair.Key, pair => pair.Value)
		};
	}

	private static (UsageService Usage, ProviderRegistry Providers, SnapshotStore Snapshots, ModelCatalogueStore Models, ProviderStatusStore Statuses, HistoryStore History) CreateServices(
		params ProviderConnection[] connections)
	{
		var time = new ManualTimeProvider(_now);
		var registry = ProviderRegistry.CreateDefault(new FixedHttpClientFactory(new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, "{}"))), time);
		var snapshots = new SnapshotStore();
		var models = new ModelCatalogueStore();
		var history = new HistoryStore(_logger);
		var usage = new UsageService(registry, snapshots, models, history, _logger, time);
		usage.Configure(connections);
		return (usage, registry, snapshots, models, new ProviderStatusStore(), history);
	}

	[Test]
	public async Task The_hub_action_opens_the_hub_modal_or_fails_without_a_client()
	{
		var executor = new OpenHubAction().CreateExecutor();
		var ui = new StubUi();

		var opened = await executor.ExecuteAsync(Context(ui));
		var noClient = await executor.ExecuteAsync(Context(ui, withClient: false));

		Assert.That(opened.Status, Is.EqualTo(ActionResultStatus.Succeeded));
		Assert.That(ui.Modals.Single().ViewId, Is.EqualTo(ModalViewIds.Hub));
		Assert.That(noClient.Status, Is.EqualTo(ActionResultStatus.Failed));
		Assert.That(noClient.ErrorCode, Is.EqualTo(ActionErrorCodes.Unavailable));
	}

	[Test]
	public async Task The_quick_link_action_offers_provider_links_and_opens_the_links_modal()
	{
		var go = Fixtures.OpenCode(Guid.NewGuid(), "My Go");
		var generic = Fixtures.Generic(
			Guid.NewGuid(),
			"https://api.example.com/usage",
			Fixtures.Mapping("""[ { "id": "a", "path": "$.a" } ]"""),
			extraSettings: new Dictionary<string, string> { [GenericKeys.LinksJson] = """{ "Billing": "https://billing.example.com" }""" });
		var (usage, providers, _, _, _, _) = CreateServices(go, generic);
		await using var _usage = usage;
		var action = new OpenQuickLinkAction(usage, providers);

		var connections = await action.GetDynamicOptionsAsync(new DynamicOptionsContext { ParameterName = OpenQuickLinkAction.ConnectionParameter, CurrentParameters = new Dictionary<string, object?>() }, CancellationToken.None);
		Assert.That(connections.Options.Select(option => option.Value), Is.EquivalentTo(new[] { go.Id.ToString("D"), generic.Id.ToString("D") }));

		var goLinks = await action.GetDynamicOptionsAsync(new DynamicOptionsContext
		{
			ParameterName = OpenQuickLinkAction.LinkParameter,
			CurrentParameters = new Dictionary<string, object?> { [OpenQuickLinkAction.ConnectionParameter] = go.Id.ToString("D") }
		}, CancellationToken.None);
		Assert.That(goLinks.Options.Select(option => option.Value), Is.EquivalentTo(new List<string> { "console", "usage", "keys" }));

		var genericLinks = await action.GetDynamicOptionsAsync(new DynamicOptionsContext
		{
			ParameterName = OpenQuickLinkAction.LinkParameter,
			CurrentParameters = new Dictionary<string, object?> { [OpenQuickLinkAction.ConnectionParameter] = generic.Id.ToString("D") }
		}, CancellationToken.None);
		Assert.That(genericLinks.Options.Select(option => option.Label.Literal), Is.EqualTo(new List<string> { "Billing" }));

		var noConnection = await action.GetDynamicOptionsAsync(new DynamicOptionsContext { ParameterName = OpenQuickLinkAction.LinkParameter, CurrentParameters = new Dictionary<string, object?>() }, CancellationToken.None);
		Assert.That(noConnection.Options, Is.Empty);
		Assert.That(noConnection.Error.IsEmpty, Is.False);

		var ui = new StubUi();
		var result = await action.CreateExecutor().ExecuteAsync(Context(ui, parameters: (OpenQuickLinkAction.ConnectionParameter, go.Id.ToString("D"))));
		Assert.That(result.Status, Is.EqualTo(ActionResultStatus.Succeeded));
		Assert.That(ui.Modals.Single().ViewId, Is.EqualTo(ModalViewIds.QuickLinks));
		Assert.That(ui.Modals.Single().Data![QuickLinksView.ConnectionKey].GetString(), Is.EqualTo(go.Id.ToString("D")));

		var missing = await action.CreateExecutor().ExecuteAsync(Context(ui));
		Assert.That(missing.Status, Is.EqualTo(ActionResultStatus.Failed));
		Assert.That(missing.ErrorCode, Is.EqualTo(ActionErrorCodes.NotConfigured));
	}

	[Test]
	public async Task Exporting_history_without_samples_fails_with_an_explanation_and_with_samples_opens_the_export_modal()
	{
		var go = Fixtures.OpenCode(Guid.NewGuid(), "My Go");
		var (usage, _, snapshots, _, _, history) = CreateServices(go);
		await using var _usage = usage;
		using var _history = history;
		history.Attach(new FakeIntegrationStorage());
		var action = new ExportHistoryAction(usage, history, new ManualTimeProvider(_now));
		var executor = action.CreateExecutor();
		var ui = new StubUi();

		var empty = await executor.ExecuteAsync(Context(ui));
		Assert.That(empty.Status, Is.EqualTo(ActionResultStatus.Failed));
		Assert.That(empty.ErrorCode, Is.EqualTo(ActionErrorCodes.NotFound));

		await history.RecordAsync(new ConnectionSnapshot
		{
			ConnectionId = go.Id,
			ProviderId = go.ProviderId,
			ConnectionName = go.Name,
			Status = ConnectionStatus.Ok,
			FetchedAt = _now,
			Metrics = [Fixtures.PercentMetric(percent: 30)]
		}, CancellationToken.None);

		var exported = await executor.ExecuteAsync(Context(ui, parameters: (ExportHistoryAction.ConnectionParameter, go.Id.ToString("D"))));
		Assert.That(exported.Status, Is.EqualTo(ActionResultStatus.Succeeded));
		var modal = ui.Modals.Single();
		Assert.That(modal.ViewId, Is.EqualTo(ModalViewIds.Export));
		Assert.That(modal.Data![ExportViews.NameKey].GetString(), Is.EqualTo("My Go"));
		using var json = JsonDocument.Parse(modal.Data[ExportViews.JsonKey].GetString()!);
		Assert.That(json.RootElement.GetProperty("connections")[0].GetProperty("name").GetString(), Is.EqualTo("My Go"));
	}

	[Test]
	public async Task The_quick_links_view_lists_links_for_the_connection_in_the_modal_data()
	{
		var go = Fixtures.OpenCode(Guid.NewGuid(), "My Go");
		var (usage, providers, _, _, _, _) = CreateServices(go);
		await using var _usage = usage;
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Dialog,
			SessionMode = UiSessionModes.Exclusive,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[QuickLinksView.ConnectionKey] = JsonSerializer.SerializeToElement(go.Id.ToString("D"))
			}
		};

		var (root, links) = QuickLinksView.Build(surface, usage, providers);

		Assert.That(links.Values.Select(uri => uri.ToString()), Does.Contain("https://opencode.ai/console"));
		Assert.That(SessionTestText.All(root), Has.Some.EqualTo("My Go"));
		Assert.That(SessionTestText.All(root), Has.Some.EqualTo("Console"));
	}

	[Test]
	public async Task The_export_view_shows_the_json_and_the_copy_action()
	{
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Dialog,
			SessionMode = UiSessionModes.Exclusive,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[ExportViews.JsonKey] = JsonSerializer.SerializeToElement("{\"note\":\"recorded\"}"),
				[ExportViews.NameKey] = JsonSerializer.SerializeToElement("My Go")
			}
		};

		var root = ExportViews.Build(surface);

		var texts = SessionTestText.All(root);
		Assert.That(texts, Has.Some.EqualTo("Recorded history export"));
		Assert.That(texts, Has.Some.EqualTo("My Go"));
		Assert.That(texts.Any(text => text.Contains("{\"note\":\"recorded\"}", StringComparison.Ordinal) || text.Contains("Copy JSON", StringComparison.Ordinal)), Is.True);
	}

	[Test]
	public void The_export_view_handles_missing_surface_data()
	{
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Dialog,
			SessionMode = UiSessionModes.Exclusive,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
		};

		var root = ExportViews.Build(surface);

		Assert.That(SessionTestText.All(root), Has.Some.EqualTo("Recorded history export"));
	}

	[Test]
	public async Task A_link_session_routes_registered_buttons_to_the_origin_and_leaves_other_events_alone()
	{
		var surface = new UiSurface { Kind = UiSurfaceKinds.Dialog, SessionMode = UiSessionModes.Exclusive, Attributes = new Dictionary<string, JsonElement>() };
		var clicked = 0;
		var root = new UiStack
		{
			Key = "root",
			Children =
			[
				new UiConfigButton { Key = "open-link-0", Label = "Open", Events = [UiEventHandler.On(UiConfigEvents.Activate, () => { })] },
				new UiConfigButton { Key = "export-0", Label = "Export", Events = [UiEventHandler.On(UiConfigEvents.Activate, () => { })] },
				new UiConfigButton { Key = "refresh-0", Label = "Refresh", Events = [UiEventHandler.On(UiConfigEvents.Activate, () => clicked++)] }
			]
		};
		var view = new UiView(surface, root);
		var exportRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var session = new LinkSession(
			view,
			new Dictionary<string, Uri> { ["open-link-0"] = new("https://example.com/usage") },
			new Dictionary<string, Func<IUiEventOrigin, CancellationToken, Task>> { ["export-0"] = (_, _) => { exportRan.TrySetResult(); return Task.CompletedTask; } });
		var origin = new FakeUiEventOrigin();

		session.Dispatch(new UiEvent { Name = UiConfigEvents.Activate, NodeId = "root.open-link-0" }, origin);
		session.Dispatch(new UiEvent { Name = UiConfigEvents.Activate, NodeId = "root.export-0" }, origin);
		await exportRan.Task.WaitAsync(TimeSpan.FromSeconds(2));
		await Wait.UntilAsync(() => origin.OpenedUrls.Count == 1, TimeSpan.FromSeconds(2));
		Assert.That(origin.OpenedUrls.Single().ToString(), Is.EqualTo("https://example.com/usage"));

		session.Dispatch(new UiEvent { Name = UiConfigEvents.Activate, NodeId = "root.refresh-0" }, origin);
		Assert.That(clicked, Is.EqualTo(1));
		await session.DisposeAsync();
	}
}

[TestFixture]
public sealed class HubControllerTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

	private static (HubController Controller, UsageService Usage, SnapshotStore Snapshots, ModelCatalogueStore Models, ProviderStatusStore Statuses, HistoryStore History, ProviderConnection Connection) Create(
		params ProviderConnection[] connections)
	{
		var logger = new LoggerConfiguration().CreateLogger();
		var time = new ManualTimeProvider(_now);
		var registry = ProviderRegistry.CreateDefault(new FixedHttpClientFactory(new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, "{}"))), time);
		var snapshots = new SnapshotStore();
		var models = new ModelCatalogueStore();
		var statuses = new ProviderStatusStore();
		var history = new HistoryStore(logger);
		var usage = new UsageService(registry, snapshots, models, history, logger, time);
		usage.Configure(connections);
		var services = new HubServices(usage, snapshots, models, statuses, registry, history, time);
		var controller = new HubController(services);
		return (controller, usage, snapshots, models, statuses, history, connections[0]);
	}

	[Test]
	public async Task The_page_explains_when_there_are_no_connections()
	{
		var logger = new LoggerConfiguration().CreateLogger();
		var time = new ManualTimeProvider(_now);
		var registry = ProviderRegistry.CreateDefault(new FixedHttpClientFactory(new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, "{}"))), time);
		var snapshots = new SnapshotStore();
		var models = new ModelCatalogueStore();
		var statuses = new ProviderStatusStore();
		var history = new HistoryStore(logger);
		var usage = new UsageService(registry, snapshots, models, history, logger, time);
		await using var _usage = usage;
		var controller = new HubController(new HubServices(usage, snapshots, models, statuses, registry, history, time));
		var surface = new UiSurface { Kind = UiSurfaceKinds.Page, SessionMode = UiSessionModes.Exclusive, Attributes = new Dictionary<string, JsonElement>() };

		using var view = new UiView(surface, controller.Root);

		Assert.That(SessionTestText.All(view.Tree.Root), Has.Some.EqualTo("No connections yet"));
	}

	[Test]
	public async Task A_connection_card_shows_status_usage_models_inventory_links_and_history()
	{
		var go = Fixtures.OpenCode(Guid.NewGuid(), "My Go");
		var (controller, usage, snapshots, models, statuses, history, connection) = Create(go);
		await using var _usage = usage;
		using var _history = history;
		history.Attach(new FakeIntegrationStorage());
		await history.ConfigureAsync([go.Id], CancellationToken.None);
		var snapshot = new ConnectionSnapshot
		{
			ConnectionId = go.Id,
			ProviderId = go.ProviderId,
			ConnectionName = go.Name,
			Status = ConnectionStatus.Ok,
			FetchedAt = _now,
			AttemptedAt = _now,
			Metrics = [Fixtures.PercentMetric(percent: 30, resetsAt: _now.AddHours(5))],
			Inventory = [new InventoryItem("API key", "go-...123", "label")]
		};
		snapshots.Set(snapshot);
		await history.RecordAsync(snapshot, CancellationToken.None);
		models.Set(new ModelCatalogue
		{
			ConnectionId = go.Id,
			FetchedAt = _now,
			Models = [new ModelInfo { Id = "m1", Name = "Model One", ContextLimit = 128000, InputPricePerMillion = 0.5m, Currency = "USD", Allowances = [new ModelAllowance("Go", "100")], Notes = ["Zero data retention: yes"] }]
		});
		statuses.Set(new ProviderStatusSnapshot { Source = "feed", FetchedAt = _now, Indicator = StatusIndicator.Minor, Description = "Elevated errors", Incidents = [new IncidentInfo("API", "investigating", null, null)] }, go.Id);

		controller.Update();
		var surface = new UiSurface { Kind = UiSurfaceKinds.Page, SessionMode = UiSessionModes.Exclusive, Attributes = new Dictionary<string, JsonElement>() };
		using var view = new UiView(surface, controller.Root);

		var texts = SessionTestText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("My Go"));
			Assert.That(texts, Has.Some.EqualTo("30% used"));
			Assert.That(texts, Has.Some.EqualTo("API key: go-...123 · label"));
			Assert.That(texts, Has.Some.Contains("Models: 1"));
			Assert.That(texts, Has.Some.Contains("Model One"));
			Assert.That(texts, Has.Some.Contains("context 128000"));
			Assert.That(texts, Has.Some.Contains("Go: 100"));
			Assert.That(texts, Has.Some.Contains("Minor incident: Elevated errors"));
			Assert.That(texts, Has.Some.Contains("API · investigating"));
			Assert.That(texts, Has.Some.Contains("Samples recorded: 1"));
			Assert.That(texts, Has.Some.Contains("Read-only:"));
		});
		Assert.That(controller.Links.Values.Select(uri => uri.ToString()), Does.Contain("https://opencode.ai/console"));
		Assert.That(controller.Actions.Keys, Has.Some.EqualTo("export-0"));
	}

	[Test]
	public async Task An_error_banner_replaces_old_values_and_unknown_status_is_stated_plainly()
	{
		var go = Fixtures.OpenCode(Guid.NewGuid(), "My Go");
		var (controller, usage, snapshots, _, _, _, _) = Create(go);
		await using var _usage = usage;
		snapshots.Set(new ConnectionSnapshot
		{
			ConnectionId = go.Id,
			ProviderId = go.ProviderId,
			ConnectionName = go.Name,
			Status = ConnectionStatus.Ok,
			FetchedAt = _now,
			Metrics = [Fixtures.PercentMetric(percent: 30)]
		});
		var surface = new UiSurface { Kind = UiSurfaceKinds.Page, SessionMode = UiSessionModes.Exclusive, Attributes = new Dictionary<string, JsonElement>() };
		using var view = new UiView(surface, controller.Root);
		controller.Update();
		Assert.That(SessionTestText.All(view.Tree.Root), Has.Some.EqualTo("30% used"));

		snapshots.Set(new ConnectionSnapshot
		{
			ConnectionId = go.Id,
			ProviderId = go.ProviderId,
			ConnectionName = go.Name,
			Status = ConnectionStatus.Error,
			Failure = FailureCategory.Authentication,
			FailureMessage = "HTTP 401",
			AttemptedAt = _now.AddMinutes(5)
		});
		controller.Update();

		var texts = SessionTestText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.StartsWith("Error: Sign-in failed (HTTP 401)"));
			Assert.That(texts, Has.None.EqualTo("30% used"));
			Assert.That(texts, Has.Some.Contains("Unknown: this connection has no status feed configured."));
		});
	}

	[Test]
	public async Task A_stale_snapshot_keeps_values_behind_a_stale_banner_with_the_last_success_time()
	{
		var go = Fixtures.OpenCode(Guid.NewGuid(), "My Go");
		var (controller, usage, snapshots, _, _, _, _) = Create(go);
		await using var _usage = usage;
		snapshots.Set(new ConnectionSnapshot
		{
			ConnectionId = go.Id,
			ProviderId = go.ProviderId,
			ConnectionName = go.Name,
			Status = ConnectionStatus.Stale,
			FetchedAt = _now.AddMinutes(-15),
			AttemptedAt = _now,
			Failure = FailureCategory.Network,
			FailureMessage = "timeout",
			Metrics = [Fixtures.PercentMetric(percent: 44)]
		});
		controller.Update();
		var surface = new UiSurface { Kind = UiSurfaceKinds.Page, SessionMode = UiSessionModes.Exclusive, Attributes = new Dictionary<string, JsonElement>() };
		using var view = new UiView(surface, controller.Root);

		var texts = SessionTestText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.Contains("Network unreachable (timeout)"));
			Assert.That(texts, Has.Some.Contains("showing the last successful values from"));
			Assert.That(texts, Has.Some.EqualTo("44% used"));
		});
	}
}

[TestFixture]
public sealed class HubDialogTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

	private static (HubServices Services, UsageService Usage, SnapshotStore Snapshots, ProviderConnection Connection) Create(params ProviderConnection[] connections)
	{
		var logger = new LoggerConfiguration().CreateLogger();
		var time = new ManualTimeProvider(_now);
		var registry = ProviderRegistry.CreateDefault(new FixedHttpClientFactory(new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, "{}"))), time);
		var snapshots = new SnapshotStore();
		var models = new ModelCatalogueStore();
		var statuses = new ProviderStatusStore();
		var history = new HistoryStore(logger);
		var usage = new UsageService(registry, snapshots, models, history, logger, time);
		usage.Configure(connections);
		var services = new HubServices(usage, snapshots, models, statuses, registry, history, time);
		return (services, usage, snapshots, connections.FirstOrDefault()!);
	}

	[Test]
	public async Task The_hub_dialog_renders_usage_and_links_with_generic_components_on_a_dialog_surface()
	{
		var go = Fixtures.OpenCode(Guid.NewGuid(), "My Go");
		var (services, usage, snapshots, _) = Create(go);
		await using var _usage = usage;
		using var _history = services.History;
		snapshots.Set(Fixtures.Snapshot(go.Id, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 30, resetsAt: _now.AddHours(5))) with
		{
			ConnectionName = "My Go",
			FetchedAt = _now
		});

		var controller = new HubDialogController(services);
		var surface = new UiSurface { Kind = UiSurfaceKinds.Dialog, SessionMode = UiSessionModes.Exclusive, Attributes = new Dictionary<string, JsonElement>() };
		using var view = new UiView(surface, controller.Root);

		var texts = SessionTestText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("My Go"));
			Assert.That(texts, Has.Some.Contains("30% used"));
			Assert.That(texts, Has.Some.Contains("Resets in"));
			Assert.That(texts, Has.None.Contains("ago ago"));
			Assert.That(controller.Links.Values.Select(uri => uri.ToString()), Does.Contain("https://opencode.ai/console"));
		});
	}

	[Test]
	public async Task The_hub_dialog_explains_when_there_are_no_connections()
	{
		var (services, usage, _, _) = Create();
		await using var _usage = usage;
		using var _history = services.History;

		var controller = new HubDialogController(services);
		var surface = new UiSurface { Kind = UiSurfaceKinds.Dialog, SessionMode = UiSessionModes.Exclusive, Attributes = new Dictionary<string, JsonElement>() };
		using var view = new UiView(surface, controller.Root);

		Assert.That(SessionTestText.All(view.Tree.Root), Has.Some.EqualTo("No connections yet"));
	}
}

internal static class SessionTestText
{
	public static IReadOnlyList<string> All(UiElement root)
	{
		var surface = new UiSurface { Kind = UiSurfaceKinds.Dialog, SessionMode = UiSessionModes.Exclusive, Attributes = new Dictionary<string, JsonElement>() };
		using var view = new UiView(surface, root);
		var texts = new List<string>();
		Collect(view.Tree.Root, texts);
		return texts;
	}

	public static IReadOnlyList<string> All(UiNode root)
	{
		var texts = new List<string>();
		Collect(root, texts);
		return texts;
	}

	private static void Collect(UiNode node, List<string> texts)
	{
		foreach (var pair in node.Properties)
		{
			if (pair.Key is not ("text" or "label" or "title"))
			{
				continue;
			}

			if (pair.Value.ValueKind == JsonValueKind.String && pair.Value.GetString() is { } text)
			{
				texts.Add(text);
			}
			else if (pair.Value.ValueKind == JsonValueKind.Object &&
				pair.Value.TryGetProperty("$localized", out var localized) &&
				localized.TryGetProperty("key", out var keyElement) &&
				keyElement.GetString() is { } key &&
				Strings.LocalizationCatalog.TryGetTemplate("en", key, out var template))
			{
				texts.Add(template);
			}
		}

		foreach (var child in node.Children)
		{
			Collect(child, texts);
		}
	}
}
