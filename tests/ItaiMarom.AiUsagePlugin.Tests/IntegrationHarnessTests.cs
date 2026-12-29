using System.Net;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Actions;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Events;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using ItaiMarom.AiUsagePlugin.Variables;
using ItaiMarom.AiUsagePlugin.Widgets;
using MacroDeck.Localization;
using MacroDeck.Plugin.Testing;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.Events;
using MacroDeck.Sdk.Identity;
using MacroDeck.Sdk.Issues;
using MacroDeck.Sdk.Ui;
using MacroDeck.Sdk.Variables;
using MacroDeck.Sdk.Widgets;
using MacroDeck.Ui.Model.Surfaces;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

/// <summary>
/// End-to-end tests through <see cref="PluginTestHarness" /> with a stub HTTP handler in place of the
/// provider: config entries, polling, widgets, variables, events, actions and issues all run for real.
/// </summary>
[TestFixture]
public sealed class IntegrationHarnessTests
{
	private static PluginTestHarness CreateHarness(StubHandler handler)
	{
		return PluginTestHarness.Create(builder =>
		{
			Composition.Register(builder.UseLocalization(Strings.LocalizationCatalog));
			builder.Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(handler));
		});
	}

	private static async Task<(PluginTestHarness Harness, PluginIntegration Integration, Guid EntryId)> StartOpenCodeAsync(StubHandler handler)
	{
		var harness = CreateHarness(handler);
		var entry = harness.Context.Config.AddEntry("My Go");
		harness.Context.Config.SeedString(entry, ConnectionKeys.Provider, OpenCodeGoProvider.ProviderId);
		harness.Context.Config.SeedString(entry, ConnectionKeys.RefreshSeconds, "3600");
		harness.Context.Config.SeedSecret(entry, ConnectionKeys.ApiKey, "go-super-secret-key");
		await harness.InitializeIntegrationsAsync();
		var integration = harness.Services.GetServices<IPluginIntegration>().OfType<PluginIntegration>().Single();
		await ((IWidgetTypeProvider)integration).InitializeAsync(harness.Context.WidgetTypes);
		return (harness, integration, entry);
	}

	private static async Task<ConnectionSnapshot> WaitForSnapshotAsync(PluginTestHarness harness, Guid entryId, Func<ConnectionSnapshot, bool> predicate)
	{
		var snapshots = harness.Services.GetRequiredService<SnapshotStore>();
		await Wait.UntilAsync(() => snapshots.Get(entryId) is { } snapshot && predicate(snapshot), TimeSpan.FromSeconds(10));
		return snapshots.Get(entryId)!;
	}

	private static UiSurface WidgetSurface(string typeId, object data)
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Widget,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::" + typeId),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data)
			}
		};
	}

	[Test]
	public async Task An_opencode_connection_polls_variables_and_a_live_widget_updates()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));
		var (harness, integration, entryId) = await StartOpenCodeAsync(handler);
		await using var _harness = harness;

		await harness.Services.GetRequiredService<UsageService>().RefreshAsync(entryId, force: true, CancellationToken.None);
		var snapshot = await WaitForSnapshotAsync(harness, entryId, item => item.Status == ConnectionStatus.Ok);
		Assert.That(snapshot.Metrics.Select(metric => metric.Id), Is.EqualTo(new List<string> { "rolling", "weekly", "monthly" }));
		Assert.That(snapshot.ConnectionName, Is.EqualTo("My Go"));
		Assert.That(handler.Requests.All(request => request.RequestUri!.Host == "opencode.ai"), Is.True);

		// Variables are served from the same snapshot.
		var container = await integration.DiscoverAsync(new VariableCatalogQuery());
		Assert.That(container.Items.Single().Id, Is.EqualTo(entryId.ToString("N")));
		var metricId = $"{entryId:N}/rolling";
		Assert.That((double?)(await integration.ReadAsync(metricId)).Value, Is.EqualTo(30d));
		Assert.That((string?)(await integration.ReadAsync(metricId + "/text")).Value, Is.EqualTo("30% used"));
		var resolved = await integration.ResolveAsync(metricId);
		Assert.That(resolved!.Unit, Is.EqualTo("%"));
		Assert.That(resolved.SemanticKind, Is.EqualTo(VariableSemanticKinds.Percentage));

		// A widget session for the tile renders the same value and follows later refreshes.
		var surface = WidgetSurface(UsageTileWidget.TypeId, new { connection = entryId.ToString("D"), metric = "rolling" });
		var session = await integration.CreateSessionAsync(new UiSessionRequest { Surface = surface, UiModelVersion = MacroDeck.Ui.Model.Versioning.UiModelVersions.Current }, CancellationToken.None);
		Assert.That(session, Is.Not.Null);
		await using (session)
		{
			Assert.That(UiText.All(session!.BuildTree().Root), Has.Some.EqualTo("30%"));
			var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			session.Changed += (_, _) => changed.TrySetResult();

			// A newer snapshot from the central store patches the open session without rebuilding it.
			harness.Services.GetRequiredService<SnapshotStore>().Set(snapshot with
			{
				Metrics = [Fixtures.PercentMetric(percent: 77), snapshot.Metrics[1], snapshot.Metrics[2]]
			});
			await Task.WhenAny(changed.Task, Task.Delay(TimeSpan.FromSeconds(2)));
			Assert.That(UiText.All(session.BuildTree().Root), Has.Some.EqualTo("77%"));
			Assert.That(session.DrainPatches(), Is.Not.Empty);
		}
	}

	[Test]
	public async Task Eager_variables_are_declared_per_connection_and_readable_by_their_own_ids()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));
		var (harness, integration, entryId) = await StartOpenCodeAsync(handler);
		await using var _harness = harness;

		await harness.Services.GetRequiredService<UsageService>().RefreshAsync(entryId, force: true, CancellationToken.None);
		await WaitForSnapshotAsync(harness, entryId, item => item.Status == ConnectionStatus.Ok);

		Assert.That(harness.Context.Variables.DeclarationChanges, Is.GreaterThanOrEqualTo(1), "host is told to read the declarations after the configuration is loaded");
		Assert.That(harness.Context.Variables.RefreshRequests, Is.GreaterThanOrEqualTo(1), "a fresh snapshot asks the host for an early variable read");
		var declared = integration.Variables;
		Assert.Multiple(() =>
		{
			Assert.That(declared, Has.Count.EqualTo(10), "status plus three metrics with numeric, text and reset forms");
			Assert.That(declared.All(definition => definition.Materialization == VariableMaterialization.Eager), Is.True);
			Assert.That(declared.Select(definition => definition.Name).Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(declared.Count));
			Assert.That(declared.All(definition => VariableNames.IsValid(definition.Name)), Is.True);
			Assert.That(declared.All(definition => definition.ResolvedId is { } id && MacroDeckId.IsValidLocalId(id, LocalIdKind.Declared)), Is.True);
		});

		var rolling = declared.Single(definition => definition.Name == "ai_usage_my_go_rolling");
		Assert.That(rolling.Unit, Is.EqualTo("%"));
		Assert.That(rolling.SemanticKind, Is.EqualTo(VariableSemanticKinds.Percentage));
		Assert.That(rolling.Configuration?.Key, Is.EqualTo(entryId.ToString("N")));
		Assert.That((double?)(await integration.ReadAsync(rolling.ResolvedId!)).Value, Is.EqualTo(30d));
		var text = declared.Single(definition => definition.Name == "ai_usage_my_go_rolling_text");
		Assert.That((string?)(await integration.ReadAsync(text.ResolvedId!)).Value, Is.EqualTo("30% used"));
		var status = declared.Single(definition => definition.Name == "ai_usage_my_go_status");
		Assert.That((string?)(await integration.ReadAsync(status.ResolvedId!)).Value, Is.EqualTo("OK"));
		var reset = declared.Single(definition => definition.Name == "ai_usage_my_go_rolling_reset");
		Assert.That(reset.Type, Is.EqualTo(VariableType.Text));
		Assert.That(reset.RefreshInterval, Is.EqualTo(TimeSpan.FromMinutes(1)));
		Assert.That((string?)(await integration.ReadAsync(reset.ResolvedId!)).Value, Is.Not.Null.And.Not.Empty);
		var resetCatalog = await integration.ResolveAsync($"{entryId:N}/rolling/reset");
		Assert.That(resetCatalog, Is.Not.Null);
		Assert.That(resetCatalog!.Type, Is.EqualTo(VariableType.Text));
	}

	[Test]
	public async Task Connections_with_the_same_name_still_get_unique_variable_names_and_ids()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));
		await using var harness = CreateHarness(handler);
		var first = harness.Context.Config.AddEntry("Same Name");
		var second = harness.Context.Config.AddEntry("Same Name");
		foreach (var entry in new[] { first, second })
		{
			harness.Context.Config.SeedString(entry, ConnectionKeys.Provider, OpenCodeGoProvider.ProviderId);
			harness.Context.Config.SeedSecret(entry, ConnectionKeys.ApiKey, "go-key");
		}

		await harness.InitializeIntegrationsAsync();
		var integration = harness.Services.GetServices<IPluginIntegration>().OfType<PluginIntegration>().Single();

		var declared = integration.Variables;
		Assert.Multiple(() =>
		{
			Assert.That(declared, Has.Count.EqualTo(20));
			Assert.That(declared.Select(definition => definition.Name).Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(20));
			Assert.That(declared.Select(definition => definition.ResolvedId).Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(20));
		});
	}

	[Test]
	public void Placeholder_declarations_describe_the_per_connection_variable_names()
	{
		var declared = UsageVariableProvider.DeclaredVariables;

		Assert.Multiple(() =>
		{
			Assert.That(UsageVariableProvider.VariablesDependOnConfiguration, Is.True);
			Assert.That(declared, Has.Count.EqualTo(4));
			Assert.That(declared.All(definition => definition.Materialization == VariableMaterialization.Eager), Is.True);
			Assert.That(declared.All(definition => VariableNameTemplate.IsTemplate(definition.Name)), Is.True);
			Assert.That(declared.All(definition => definition.ResolvedId is null), Is.True);
		});
	}

	[Test]
	public async Task A_hard_failure_raises_an_issue_and_retry_now_resolves_it()
	{
		var fail = true;
		var handler = new StubHandler(_ => fail
			? StubHandler.Json(HttpStatusCode.Unauthorized, """{ "error": { "message": "Invalid API key" } }""")
			: StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));
		var (harness, integration, entryId) = await StartOpenCodeAsync(handler);
		await using var _harness = harness;

		await harness.Services.GetRequiredService<UsageService>().RefreshAsync(entryId, force: true, CancellationToken.None);
		await WaitForSnapshotAsync(harness, entryId, item => item.Status == ConnectionStatus.Error);
		var issue = (await integration.GetIssuesAsync()).Single();
		Assert.That(issue.Id, Is.EqualTo("connection-" + entryId.ToString("N")));
		Assert.That(issue.Severity, Is.EqualTo(IntegrationIssueSeverity.Error));
		Assert.That(issue.ActionLabel.IsEmpty, Is.False);
		Assert.That(issue.HelpUrl, Is.Null, "a tested provider does not point at the experimental issue form");
		Assert.That((string?)(await integration.ReadAsync($"{entryId:N}/rolling")).Value, Is.Null, "a failed connection yields no variable value");
		Assert.That((string?)(await integration.ReadAsync($"{entryId:N}/status")).Value, Does.Contain("Invalid API key"));

		fail = false;
		var resolution = await integration.ResolveIssueAsync(issue.Id);

		Assert.That(resolution.Success, Is.True);
		Assert.That((await integration.GetIssuesAsync()), Is.Empty);
		Assert.That(harness.Services.GetRequiredService<SnapshotStore>().Get(entryId)!.Status, Is.EqualTo(ConnectionStatus.Ok));
		Assert.That((await integration.ResolveIssueAsync("not-ours")).Success, Is.False);
	}

	[Test]
	public async Task An_experimental_failure_links_the_issue_to_the_experimental_report_form()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.Unauthorized, "{}"));
		var harness = CreateHarness(handler);
		var entry = harness.Context.Config.AddEntry("Mistral");
		harness.Context.Config.SeedString(entry, ConnectionKeys.Provider, MistralProvider.ProviderId);
		harness.Context.Config.SeedString(entry, ConnectionKeys.RefreshSeconds, "3600");
		harness.Context.Config.SeedSecret(entry, ConnectionKeys.ApiKey, "mistral-test-key");
		await harness.InitializeIntegrationsAsync();
		await using var _harness = harness;
		var integration = harness.Services.GetServices<IPluginIntegration>().OfType<PluginIntegration>().Single();

		await harness.Services.GetRequiredService<UsageService>().RefreshAsync(entry, force: true, CancellationToken.None);
		await WaitForSnapshotAsync(harness, entry, item => item.Status == ConnectionStatus.Error);

		var issue = (await integration.GetIssuesAsync()).Single();
		var description = LocalizedTexts.Resolve(issue.Description);
		Assert.Multiple(() =>
		{
			Assert.That(issue.HelpUrl?.ToString(), Is.EqualTo(CommunityLinks.ExperimentalIssueUrl));
			Assert.That(description, Does.Contain("experimental"));
			Assert.That(description, Does.Contain("GitHub issue"));
			Assert.That(description, Does.Not.Contain("mistral-test-key"));
		});
	}

	[Test]
	public async Task Events_and_actions_are_declared_and_their_dynamic_options_are_answered()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));
		var (harness, integration, entryId) = await StartOpenCodeAsync(handler);
		await using var _harness = harness;
		await harness.Services.GetRequiredService<UsageService>().RefreshAsync(entryId, force: true, CancellationToken.None);
		await WaitForSnapshotAsync(harness, entryId, item => item.Status == ConnectionStatus.Ok);

		Assert.That(integration.Actions.Select(action => action.Id), Is.EquivalentTo(new[]
		{
			RefreshUsageAction.ActionId, ExportHistoryAction.ActionId, OpenQuickLinkAction.ActionId, OpenHubAction.ActionId
		}));
		Assert.That(integration.EventDefinitions.Select(definition => definition.Id), Does.Contain(UsageEvents.ThresholdId));

		var connections = await integration.GetEventOptionsAsync(
			new EventOptionsContext { EventId = UsageEvents.ThresholdId, ParameterName = UsageEvents.ConnectionParameter },
			CancellationToken.None);
		Assert.That(connections.Options.Select(option => option.Value), Is.EqualTo(new[] { entryId.ToString("D") }));
		Assert.That(connections.Options.Single().Label.Literal, Is.EqualTo("My Go"));

		var anyConnections = await integration.GetEventOptionsAsync(
			new EventOptionsContext { EventId = UsageEvents.AuthFailureId, ParameterName = UsageEvents.ConnectionParameter },
			CancellationToken.None);
		Assert.That(anyConnections.Options.Select(option => option.Value), Does.Contain(UsageEvents.AnyConnection));

		var metrics = await integration.GetEventOptionsAsync(
			new EventOptionsContext
			{
				EventId = UsageEvents.ThresholdId,
				ParameterName = UsageEvents.MetricParameter,
				CurrentParameters = new Dictionary<string, object?> { [UsageEvents.ConnectionParameter] = entryId.ToString("D") }
			},
			CancellationToken.None);
		Assert.That(metrics.Options.Select(option => option.Value), Is.EqualTo(new List<string> { "rolling", "weekly", "monthly" }));

		var noConnection = await integration.GetEventOptionsAsync(
			new EventOptionsContext { EventId = UsageEvents.ThresholdId, ParameterName = UsageEvents.MetricParameter },
			CancellationToken.None);
		Assert.That(noConnection.Options, Is.Empty);
		Assert.That(noConnection.Error.IsEmpty, Is.False);

		// The refresh action runs through the harness.
		var outcome = await harness.Actions.ExecuteAsync(RefreshUsageAction.ActionId, new Dictionary<string, object?>());
		Assert.That(outcome.Succeeded, Is.True, outcome.ToString());
		var bad = await harness.Actions.ExecuteAsync(
			RefreshUsageAction.ActionId,
			new Dictionary<string, object?> { [RefreshUsageAction.ConnectionParameter] = Guid.NewGuid().ToString("D") });
		Assert.That(bad.Succeeded, Is.False);
	}

	[Test]
	public async Task Widget_configurations_and_sample_previews_open_through_the_integration()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));
		var (harness, integration, _) = await StartOpenCodeAsync(handler);
		await using var _harness = harness;

		foreach (var typeId in new[] { UsageTileWidget.TypeId, UsageBoardWidget.TypeId })
		{
			var configSurface = new UiSurface
			{
				Kind = UiSurfaceKinds.Config,
				SessionMode = UiSessionModes.Exclusive,
				Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
				{
					[UiConfigSurfaceAttributes.EntryPoint] = JsonSerializer.SerializeToElement("widget-config"),
					[UiConfigSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::" + typeId),
					[UiConfigSurfaceAttributes.WidgetData] = JsonSerializer.SerializeToElement(new { })
				}
			};
			var configSession = await integration.CreateSessionAsync(new UiSessionRequest { Surface = configSurface, UiModelVersion = MacroDeck.Ui.Model.Versioning.UiModelVersions.Current }, CancellationToken.None);
			Assert.That(configSession, Is.Not.Null, typeId);
			await using (configSession)
			{
				Assert.That(UiText.All(configSession!.BuildTree().Root), Is.Not.Empty);
			}

			var previewSurface = new UiSurface
			{
				Kind = UiSurfaceKinds.Preview,
				SessionMode = UiSessionModes.Shared,
				Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
				{
					[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::" + typeId),
					[UiWidgetSurfaceAttributes.Sample] = JsonSerializer.SerializeToElement(true),
					[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(new { })
				}
			};
			var previewSession = await integration.CreateSessionAsync(new UiSessionRequest { Surface = previewSurface, UiModelVersion = MacroDeck.Ui.Model.Versioning.UiModelVersions.Current }, CancellationToken.None);
			Assert.That(previewSession, Is.Not.Null, typeId);
			await using (previewSession)
			{
				Assert.That(UiText.All(previewSession!.BuildTree().Root), Is.Not.Empty, typeId);
			}
		}
	}

	[Test]
	public async Task Secrets_never_appear_in_the_plugin_logs()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));
		var (harness, _, entryId) = await StartOpenCodeAsync(handler);
		await using var _harness = harness;
		await harness.Services.GetRequiredService<UsageService>().RefreshAsync(entryId, force: true, CancellationToken.None);
		await WaitForSnapshotAsync(harness, entryId, item => item.Status == ConnectionStatus.Ok);

		var allLogs = string.Join("\n", harness.Logs.Events.Select(entry => entry.Message + " " + string.Join(" ", entry.Properties.Values)));
		Assert.That(allLogs, Does.Not.Contain("go-super-secret-key"));
	}

	private static class UiText
	{
		public static List<string> All(MacroDeck.Ui.Model.Nodes.UiNode root)
		{
			var texts = new List<string>();
			Collect(root, texts);
			return texts;
		}

		private static void Collect(MacroDeck.Ui.Model.Nodes.UiNode node, List<string> texts)
		{
			foreach (var pair in node.Properties)
			{
				if (pair.Key is not ("text" or "label"))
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
}
