using System.Net;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Plugin.Testing;
using MacroDeck.Plugin.Testing.Fakes;
using NUnit.Framework;
using Serilog;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class HistoryStoreTests
{
	private static readonly Guid _connectionId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");

	private static HistoryStore Create(FakeIntegrationStorage storage)
	{
		var store = new HistoryStore(new LoggerConfiguration().CreateLogger());
		store.Attach(storage);
		return store;
	}

	private static ConnectionSnapshot Snapshot(DateTimeOffset at, params string[] metricIds)
	{
		return new ConnectionSnapshot
		{
			ConnectionId = _connectionId,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Ok,
			FetchedAt = at,
			AttemptedAt = at,
			Metrics = [.. metricIds.Select((id, index) => Fixtures.PercentMetric(id, id, percent: index * 10))]
		};
	}

	[Test]
	public void The_storage_key_is_accepted_by_the_host_key_rules()
	{
		Assert.That(MacroDeck.Sdk.Storage.IntegrationStorageKeys.IsValid(HistoryStore.KeyOf(Guid.NewGuid())), Is.True);
	}

	[Test]
	public async Task Samples_are_recorded_per_supplied_metric_and_exported_with_fetch_timestamps()
	{
		var storage = new FakeIntegrationStorage();
		using var store = Create(storage);
		var t0 = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
		await store.ConfigureAsync([_connectionId], CancellationToken.None);

		await store.RecordAsync(Snapshot(t0, "rolling", "weekly"), CancellationToken.None);
		await store.RecordAsync(Snapshot(t0.AddMinutes(5), "rolling"), CancellationToken.None);

		var history = store.Get(_connectionId)!;
		Assert.That(history.Metrics.Select(metric => metric.Id), Is.EquivalentTo(new List<string> { "rolling", "weekly" }));
		Assert.That(history.Metrics.Single(metric => metric.Id == "rolling").Samples.Select(sample => sample.FetchedAt), Is.EqualTo(new[] { t0, t0.AddMinutes(5) }));
		Assert.That(history.Metrics.Single(metric => metric.Id == "weekly").Samples, Has.Count.EqualTo(1), "a metric missing from a later response gets no invented sample");
		Assert.That(storage.Get(HistoryStore.KeyOf(_connectionId)), Does.Not.Contain("raw"));

		var export = store.ExportJson([Fixtures.OpenCode(_connectionId)], _connectionId, t0.AddHours(1));
		using var document = JsonDocument.Parse(export);
		Assert.That(document.RootElement.GetProperty("note").GetString(), Does.Contain("plugin-recorded history"));
		var samples = document.RootElement.GetProperty("connections")[0].GetProperty("metrics")[0].GetProperty("samples");
		Assert.That(samples.GetArrayLength(), Is.EqualTo(2));
		Assert.That(samples[0].GetProperty("fetchedAt").GetString(), Does.StartWith("2026-12-28T12:00:00"));
		Assert.That(samples[0].GetProperty("percentUsed").GetDecimal(), Is.EqualTo(0m));
	}

	[Test]
	public async Task History_export_records_direction_window_scope_and_currency()
	{
		var storage = new FakeIntegrationStorage();
		using var store = Create(storage);
		var t0 = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
		await store.ConfigureAsync([_connectionId], CancellationToken.None);
		var balance = Fixtures.AmountMetric("balance", 80m, 100m, direction: MetricDirection.Remaining, window: "Monthly", scope: "Workspace");
		var snapshot = new ConnectionSnapshot
		{
			ConnectionId = _connectionId,
			ProviderId = "anthropic",
			ConnectionName = "Anthropic Console",
			Status = ConnectionStatus.Ok,
			FetchedAt = t0,
			AttemptedAt = t0,
			Metrics = [balance]
		};
		await store.RecordAsync(snapshot, CancellationToken.None);

		using var document = JsonDocument.Parse(store.ExportJson([Fixtures.OpenCode(_connectionId)], _connectionId, t0.AddHours(1)));
		var metric = document.RootElement.GetProperty("connections")[0].GetProperty("metrics")[0];
		Assert.Multiple(() =>
		{
			Assert.That(metric.GetProperty("direction").GetString(), Is.EqualTo("remaining"));
			Assert.That(metric.GetProperty("window").GetString(), Is.EqualTo("Monthly"));
			Assert.That(metric.GetProperty("scope").GetString(), Is.EqualTo("Workspace"));
			Assert.That(metric.GetProperty("currency").GetString(), Is.EqualTo("USD"));
		});
	}

	[Test]
	public async Task History_metadata_survives_a_restart()
	{
		var storage = new FakeIntegrationStorage();
		var t0 = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
		var balance = Fixtures.AmountMetric("balance", 80m, 100m, direction: MetricDirection.Remaining, window: "Monthly", scope: "Workspace");
		var snapshot = new ConnectionSnapshot
		{
			ConnectionId = _connectionId,
			ProviderId = "anthropic",
			ConnectionName = "Anthropic Console",
			Status = ConnectionStatus.Ok,
			FetchedAt = t0,
			AttemptedAt = t0,
			Metrics = [balance]
		};

		using (var first = Create(storage))
		{
			await first.ConfigureAsync([_connectionId], CancellationToken.None);
			await first.RecordAsync(snapshot, CancellationToken.None);
		}

		using var second = Create(storage);
		await second.ConfigureAsync([_connectionId], CancellationToken.None);
		var metric = second.Get(_connectionId)!.Metrics.Single();
		Assert.Multiple(() =>
		{
			Assert.That(metric.Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metric.WindowLabel, Is.EqualTo("Monthly"));
			Assert.That(metric.Scope, Is.EqualTo("Workspace"));
			Assert.That(metric.Currency, Is.EqualTo("USD"));
		});
	}

	[Test]
	public async Task History_survives_a_restart_through_integration_storage()
	{
		var storage = new FakeIntegrationStorage();
		var t0 = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
		using (var first = Create(storage))
		{
			await first.ConfigureAsync([_connectionId], CancellationToken.None);
			await first.RecordAsync(Snapshot(t0, "rolling"), CancellationToken.None);
		}

		using var second = Create(storage);
		await second.ConfigureAsync([_connectionId], CancellationToken.None);

		var history = second.Get(_connectionId)!;
		Assert.That(history.Metrics.Single().Samples.Single().FetchedAt, Is.EqualTo(t0));
	}

	[Test]
	public async Task Samples_are_bounded_per_metric_and_the_latest_are_kept()
	{
		var storage = new FakeIntegrationStorage();
		using var store = Create(storage);
		var t0 = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
		await store.ConfigureAsync([_connectionId], CancellationToken.None);
		for (var i = 0; i < 200; i++)
		{
			await store.RecordAsync(Snapshot(t0.AddMinutes(i), "rolling"), CancellationToken.None);
		}

		var samples = store.Get(_connectionId)!.Metrics.Single().Samples;
		Assert.That(samples, Has.Count.EqualTo(HistoryStore.MaxSamplesPerMetric));
		Assert.That(samples[^1].FetchedAt, Is.EqualTo(t0.AddMinutes(199)));
		Assert.That(samples[0].FetchedAt, Is.EqualTo(t0.AddMinutes(80)));
	}

	[Test]
	public async Task Corrupt_stored_history_is_discarded_instead_of_failing()
	{
		var storage = new FakeIntegrationStorage();
		storage.Set(HistoryStore.KeyOf(_connectionId), "{ not json");
		using var store = Create(storage);

		await store.ConfigureAsync([_connectionId], CancellationToken.None);

		Assert.That(store.Get(_connectionId)!.Metrics, Is.Empty);
	}

	[Test]
	public async Task Stored_history_with_null_metrics_or_samples_is_loaded_partially_without_throwing()
	{
		var storage = new FakeIntegrationStorage();
		storage.Set(HistoryStore.KeyOf(_connectionId), """
			{
			  "version": 1,
			  "metrics": {
			    "nullMetric": null,
			    "nullSamples": { "label": "Null samples", "unit": "%", "samples": null },
			    "nullSample": {
			      "label": "Null sample",
			      "unit": "%",
			      "samples": [ null, { "fetchedAt": "2026-12-28T00:00:00Z", "percentUsed": 10 } ]
			    }
			  }
			}
			""");
		using var store = Create(storage);

		await store.ConfigureAsync([_connectionId], CancellationToken.None);

		var metrics = store.Get(_connectionId)!.Metrics;
		Assert.Multiple(() =>
		{
			Assert.That(metrics, Has.Count.EqualTo(1));
			Assert.That(metrics[0].Id, Is.EqualTo("nullSample"));
			Assert.That(metrics[0].Samples, Has.Count.EqualTo(1));
		});
	}

	[Test]
	public async Task Removing_a_connection_deletes_its_stored_history()
	{
		var storage = new FakeIntegrationStorage();
		using var store = Create(storage);
		await store.ConfigureAsync([_connectionId], CancellationToken.None);
		await store.RecordAsync(Snapshot(DateTimeOffset.UtcNow, "rolling"), CancellationToken.None);
		Assert.That(storage.Keys, Does.Contain(HistoryStore.KeyOf(_connectionId)));

		await store.ConfigureAsync([], CancellationToken.None);

		Assert.That(storage.Keys, Does.Not.Contain(HistoryStore.KeyOf(_connectionId)));
		Assert.That(store.Get(_connectionId), Is.Null);
	}
}

[TestFixture]
public sealed class ExperimentalProviderTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
	private static readonly Guid _connectionId = Guid.NewGuid();

	private static ProviderConnection Connection(string providerId)
	{
		return new ProviderConnection
		{
			Id = _connectionId,
			Name = providerId,
			ProviderId = providerId,
			Secrets = new Dictionary<string, string> { [ConnectionKeys.ApiKey] = "test-key" }
		};
	}

	[Test]
	public async Task OpenRouter_maps_the_documented_key_response_and_inventory()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.OpenRouterKeyBody));
		var provider = new OpenRouterProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchUsageAsync(Connection(OpenRouterProvider.ProviderId), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://openrouter.ai/api/v1/key"));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["usage.daily"].Value, Is.EqualTo(1.5m));
			Assert.That(metrics["usage.daily"].Unit, Is.EqualTo("USD"));
			Assert.That(metrics["usage.weekly"].Value, Is.EqualTo(8.5m));
			Assert.That(metrics["usage.monthly"].Value, Is.EqualTo(25.5m));
			Assert.That(metrics["usage.all_time"].Value, Is.EqualTo(25.5m));
			Assert.That(metrics["usage.monthly"].ExpiresAt, Is.EqualTo(new DateTimeOffset(2027, 12, 31, 23, 59, 59, TimeSpan.Zero)));
			Assert.That(metrics["key.limit"].Value, Is.EqualTo(74.5m));
			Assert.That(metrics["key.limit"].Limit, Is.EqualTo(100m));
			Assert.That(metrics["key.limit"].Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metrics["key.limit"].WindowLabel, Is.EqualTo("Monthly"));
			Assert.That(metrics["free.daily"].Value, Is.EqualTo(12m));
			Assert.That(metrics["free.daily"].Limit, Is.EqualTo(50m));
			Assert.That(metrics["free.daily"].PercentUsed, Is.EqualTo(24m));
			Assert.That(metrics["budget.remaining"].Value, Is.EqualTo(17.5m));
			Assert.That(metrics["budget.remaining"].ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 10, 12, 0, 0, 0, TimeSpan.Zero)));
		});
		Assert.That(result.Inventory.Select(item => $"{item.Kind}:{item.Label}"), Does.Contain("Organization:org-1"));
		Assert.That(result.Inventory.Select(item => $"{item.Kind}:{item.Label}"), Does.Contain("Workspace:ws-1"));
		Assert.That(result.Inventory.Any(item => item.Kind == "Budget" && item.Detail == "32.5 / 50 USD"), Is.True);
	}

	[Test]
	public async Task OpenRouter_models_report_raw_per_token_prices_without_conversion()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.OpenRouterModelsBody));
		var provider = new OpenRouterProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchModelsAsync(Connection(OpenRouterProvider.ProviderId), CancellationToken.None);

		var model = result.Models.Single();
		Assert.That(model.Id, Is.EqualTo("openai/gpt-x"));
		Assert.That(model.ContextLimit, Is.EqualTo(128000));
		Assert.That(model.InputPricePerMillion, Is.Null, "the provider gives a per-token string, so it is shown as a note");
		Assert.That(model.Notes.Single(note => note.Contains("Input price")), Does.Contain("0.000001"));
		Assert.That(model.Notes.Single(note => note.Contains("Output price")), Does.Contain("0.000002"));
	}

	[Test]
	public async Task DeepSeek_maps_each_supplied_balance_currency_as_remaining()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.DeepSeekBalanceBody));
		var provider = new DeepSeekProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchUsageAsync(Connection(DeepSeekProvider.ProviderId), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://api.deepseek.com/user/balance"));
		var metrics = result.Metrics.ToDictionary(metric => metric.Id);
		Assert.Multiple(() =>
		{
			Assert.That(metrics["balance.cny.total"].Value, Is.EqualTo(110.00m));
			Assert.That(metrics["balance.cny.total"].Currency, Is.EqualTo("CNY"));
			Assert.That(metrics["balance.cny.total"].Direction, Is.EqualTo(MetricDirection.Remaining));
			Assert.That(metrics["balance.cny.total"].LimitReached, Is.False);
			Assert.That(metrics["balance.usd.total"].Value, Is.EqualTo(15.25m));
			Assert.That(metrics["balance.usd.granted"].Value, Is.EqualTo(0.00m));
			Assert.That(metrics["balance.usd.topped_up"].Value, Is.EqualTo(15.25m));
			Assert.That(metrics.Values.All(metric => metric.PercentUsed is null), Is.True, "no percentage is invented for a balance");
		});
	}

	[Test]
	public async Task DeepSeek_marks_balances_when_the_account_reports_insufficient_funds()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, """
			{ "is_available": false, "balance_infos": [ { "currency": "USD", "total_balance": "0.00" } ] }
			"""));
		var provider = new DeepSeekProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchUsageAsync(Connection(DeepSeekProvider.ProviderId), CancellationToken.None);

		var total = result.Metrics.Single();
		Assert.That(total.Value, Is.EqualTo(0m));
		Assert.That(total.LimitReached, Is.True);
		Assert.That(total.ProviderStatus, Is.EqualTo("unavailable"));
	}

	[Test]
	public async Task DeepSeek_models_keep_only_supplied_fields()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.DeepSeekModelsBody));
		var provider = new DeepSeekProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchModelsAsync(Connection(DeepSeekProvider.ProviderId), CancellationToken.None);

		var model = result.Models.Single();
		Assert.That(model.Id, Is.EqualTo("deepseek-chat"));
		Assert.That(model.Notes.Single(), Is.EqualTo("Owner: deepseek"));
		Assert.That(model.ContextLimit, Is.Null);
	}

	[Test]
	public void Experimental_descriptors_are_labelled_experimental()
	{
		Assert.That(ProviderRegistry.OpenRouter().Experimental, Is.True);
		Assert.That(LocalizedTexts.Resolve(ProviderRegistry.OpenRouter().DisplayName), Does.Contain("experimental"));
		Assert.That(ProviderRegistry.DeepSeek().Experimental, Is.True);
		Assert.That(LocalizedTexts.Resolve(ProviderRegistry.DeepSeek().DisplayName), Does.Contain("experimental"));
		Assert.That(ProviderRegistry.OpenCodeGo().Experimental, Is.False);
		Assert.That(ProviderRegistry.Generic().Experimental, Is.False);
	}
}

[TestFixture]
public sealed class StatuspageStatusFeedTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

	[Test]
	public async Task Status_and_unresolved_incidents_are_read_from_a_statuspage_api()
	{
		var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
		{
			"/api/v2/status.json" => StubHandler.Json(HttpStatusCode.OK, """
				{ "page": { "id": "p", "name": "Example" }, "status": { "indicator": "minor", "description": "Partial outage" } }
				"""),
			"/api/v2/incidents/unresolved.json" => StubHandler.Json(HttpStatusCode.OK, """
				{ "incidents": [ { "name": "API errors", "status": "investigating", "shortlink": "https://status.example.com/incidents/1", "updated_at": "2026-12-28T11:00:00Z" } ] }
				"""),
			_ => new HttpResponseMessage(HttpStatusCode.NotFound)
		});
		var client = new FixedHttpClientFactory(handler).CreateClient("test");

		var status = await StatuspageStatusFeed.FetchAsync(client, new Uri("https://status.example.com/api/v2/status.json"), "https://status.example.com/", new ManualTimeProvider(_now), CancellationToken.None);

		Assert.That(status.Indicator, Is.EqualTo(StatusIndicator.Minor));
		Assert.That(status.Description, Is.EqualTo("Partial outage"));
		Assert.That(status.Incidents.Single().Name, Is.EqualTo("API errors"));
		Assert.That(status.Incidents.Single().Status, Is.EqualTo("investigating"));
		Assert.That(status.Incidents.Single().UpdatedAt, Is.EqualTo(new DateTimeOffset(2026, 12, 28, 11, 0, 0, TimeSpan.Zero)));
	}

	[Test]
	public async Task An_unreachable_or_malformed_feed_stays_unknown()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.ServiceUnavailable, "{}"));
		var client = new FixedHttpClientFactory(handler).CreateClient("test");

		var status = await StatuspageStatusFeed.FetchAsync(client, new Uri("https://status.example.com/api/v2/status.json"), "https://status.example.com/", new ManualTimeProvider(_now), CancellationToken.None);

		Assert.That(status.Indicator, Is.EqualTo(StatusIndicator.Unknown));
	}

	[TestCase("none", "None")]
	[TestCase("minor", "Minor")]
	[TestCase("major", "Major")]
	[TestCase("critical", "Critical")]
	[TestCase("maintenance", "Maintenance")]
	[TestCase("weird", "Unknown")]
	[TestCase(null, "Unknown")]
	public void Status_indicators_map_to_the_known_set(string? indicator, string expected)
	{
		Assert.That(StatuspageStatusFeed.ParseIndicator(indicator).ToString(), Is.EqualTo(expected));
	}

	[Test]
	public void Feed_urls_and_page_urls_are_derived_for_the_generic_connector()
	{
		var connection = Fixtures.Generic(
			Guid.NewGuid(),
			"https://api.example.com/usage",
			Fixtures.Mapping("""[ { "id": "a", "path": "$.a" } ]"""),
			extraSettings: new Dictionary<string, string> { [GenericKeys.StatusFeedUrl] = "https://status.example.com/api/v2/status.json" });
		var feed = ProviderStatusService.FeedUriOf(connection)!;

		Assert.That(feed.ToString(), Is.EqualTo("https://status.example.com/api/v2/status.json"));
		Assert.That(ProviderStatusService.PageUrlOf(feed), Is.EqualTo("https://status.example.com/"));
		Assert.That(ProviderStatusService.FeedUriOf(connection with { Settings = new Dictionary<string, string> { [GenericKeys.StatusFeedUrl] = "http://status.example.com/api/v2/status.json" } }), Is.Null);
		Assert.That(ProviderStatusService.FeedUriOf(connection with { Settings = new Dictionary<string, string> { [GenericKeys.StatusFeedUrl] = "http://127.0.0.1:9000/api/v2/status.json" } }), Is.Not.Null);
	}

	[Test]
	public void Built_in_providers_resolve_their_status_feed()
	{
		var registry = ProviderRegistry.CreateDefault(
			new FixedHttpClientFactory(new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, "{}"))),
			new ManualTimeProvider(_now));
		var openAi = Fixtures.Keyed(OpenAiProvider.ProviderId);
		var anthropic = Fixtures.Keyed(AnthropicProvider.ProviderId);
		var groq = Fixtures.Keyed(GroqProvider.ProviderId);
		var openRouter = Fixtures.Keyed(OpenRouterProvider.ProviderId);

		Assert.Multiple(() =>
		{
			var feed = ProviderStatusService.FeedUriOf(openAi, registry)!;
			Assert.That(feed.ToString(), Is.EqualTo("https://status.openai.com/api/v2/status.json"));
			Assert.That(ProviderStatusService.PageUrlOf(feed), Is.EqualTo("https://status.openai.com/"));
			Assert.That(ProviderStatusService.FeedUriOf(anthropic, registry)!.ToString(), Is.EqualTo("https://status.anthropic.com/api/v2/status.json"));
			Assert.That(ProviderStatusService.FeedUriOf(groq, registry)!.ToString(), Is.EqualTo("https://groqstatus.com/api/v2/status.json"));
			Assert.That(ProviderStatusService.FeedUriOf(openRouter, registry), Is.Null, "a provider without a verified Statuspage JSON feed stays unconfigured");
		});

		var explicitFeed = Fixtures.Generic(
			Guid.NewGuid(),
			"https://api.example.com/usage",
			Fixtures.Mapping("""[ { "id": "a", "path": "$.a" } ]"""),
			extraSettings: new Dictionary<string, string> { [GenericKeys.StatusFeedUrl] = "https://status.example.com/api/v2/status.json" });
		Assert.That(ProviderStatusService.FeedUriOf(explicitFeed, registry)!.ToString(), Is.EqualTo("https://status.example.com/api/v2/status.json"));
	}
}
