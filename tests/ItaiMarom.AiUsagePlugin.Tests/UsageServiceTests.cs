using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Plugin.Testing;
using NUnit.Framework;
using Serilog;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class UsageServiceTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

	private static (UsageService Service, ManualTimeProvider Time, SnapshotStore Snapshots, ModelCatalogueStore Models, ScriptedProvider Provider, HistoryStore History) Create(
		ScriptedProvider? provider = null,
		ProviderDescriptor? descriptor = null,
		FixedHttpClientFactory? _ = null)
	{
		var time = new ManualTimeProvider(_now);
		var snapshots = new SnapshotStore();
		var models = new ModelCatalogueStore();
		var history = new HistoryStore(new LoggerConfiguration().CreateLogger());
		var scripted = provider ?? new ScriptedProvider();
		var entry = new ProviderEntry(descriptor ?? Descriptor(), scripted);
		var service = new UsageService(
			new ProviderRegistry([entry]),
			snapshots,
			models,
			history,
			new LoggerConfiguration().CreateLogger(),
			time);
		return (service, time, snapshots, models, scripted, history);
	}

	private static ProviderDescriptor Descriptor(string id = "fake", int min = 60, int @default = 300)
	{
		return new ProviderDescriptor
		{
			Id = id,
			DisplayName = MacroDeck.Localization.LocalizedText.FromLiteral("Fake"),
			Description = MacroDeck.Localization.LocalizedText.FromLiteral("Fake provider"),
			MinimumRefreshSeconds = min,
			DefaultRefreshSeconds = @default,
			SupportsModels = true
		};
	}

	private static ProviderConnection Connection(Guid id, string providerId = "fake", int? refreshSeconds = null)
	{
		var settings = new Dictionary<string, string>();
		if (refreshSeconds is not null)
		{
			settings[ConnectionKeys.RefreshSeconds] = refreshSeconds.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
		}

		return new ProviderConnection { Id = id, Name = "Fake connection", ProviderId = providerId, Settings = settings };
	}

	private static ProviderUsageResult Ok(params MetricSnapshot[] metrics)
	{
		return ProviderUsageResult.Success(metrics.Length == 0 ? [Fixtures.PercentMetric()] : metrics);
	}

	[Test]
	public async Task A_successful_fetch_stores_an_ok_snapshot()
	{
		var (service, _, snapshots, _, provider, _) = Create();
		await using var _service = service;
		var connection = Connection(Guid.NewGuid());
		provider.Results.Enqueue(Ok(Fixtures.PercentMetric(percent: 30)));
		service.Configure([connection]);

		var result = await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);

		Assert.That(result.Refreshed, Is.EqualTo(1));
		var snapshot = snapshots.Get(connection.Id)!;
		Assert.That(snapshot.Status, Is.EqualTo(ConnectionStatus.Ok));
		Assert.That(snapshot.FetchedAt, Is.EqualTo(_now));
		Assert.That(snapshot.Metrics.Single().PercentUsed, Is.EqualTo(30m));
		Assert.That(service.Connections.Single().Id, Is.EqualTo(connection.Id));
	}

	[Test]
	public async Task A_manual_refresh_inside_the_throttle_window_is_skipped()
	{
		var (service, time, _, _, provider, _) = Create();
		await using var _service = service;
		var connection = Connection(Guid.NewGuid());
		provider.Results.Enqueue(Ok());
		provider.Results.Enqueue(Ok());
		service.Configure([connection]);

		await service.RefreshAsync(connection.Id, force: false, CancellationToken.None);
		var throttled = await service.RefreshAsync(connection.Id, force: false, CancellationToken.None);
		time.Advance(TimeSpan.FromSeconds(4));
		var stillThrottled = await service.RefreshAsync(connection.Id, force: false, CancellationToken.None);
		time.Advance(TimeSpan.FromSeconds(2));
		var allowed = await service.RefreshAsync(connection.Id, force: false, CancellationToken.None);

		Assert.That(throttled.Throttled, Is.EqualTo(1));
		Assert.That(stillThrottled.Throttled, Is.EqualTo(1));
		Assert.That(allowed.Refreshed, Is.EqualTo(1));
		Assert.That(provider.Calls, Is.EqualTo(2));
	}

	[Test]
	public async Task Concurrent_refreshes_coalesce_into_one_fetch()
	{
		var gate = new TaskCompletionSource<ProviderUsageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
		var provider = new ScriptedProvider
		{
			Handler = _ => gate.Task
		};
		var (service, _, snapshots, _, _, _) = Create(provider);
		await using var _service = service;
		var connection = Connection(Guid.NewGuid());
		service.Configure([connection]);

		var first = service.RefreshAsync(connection.Id, force: true, CancellationToken.None);
		var second = service.RefreshAsync(connection.Id, force: true, CancellationToken.None);
		gate.SetResult(Ok(Fixtures.PercentMetric(percent: 55)));
		var results = await Task.WhenAll(first, second);

		Assert.That(provider.Calls, Is.EqualTo(1));
		Assert.That(results.Sum(result => result.Refreshed), Is.EqualTo(2));
		Assert.That(snapshots.Get(connection.Id)!.Metrics.Single().PercentUsed, Is.EqualTo(55m));
	}

	[Test]
	public async Task A_transient_failure_keeps_the_last_values_marked_stale()
	{
		var (service, time, snapshots, _, provider, _) = Create();
		await using var _service = service;
		var connection = Connection(Guid.NewGuid());
		provider.Results.Enqueue(Ok(Fixtures.PercentMetric(percent: 30)));
		provider.Results.Enqueue(ProviderUsageResult.Failed(FailureCategory.Network, "timeout"));
		service.Configure([connection]);

		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);
		var firstFetchedAt = snapshots.Get(connection.Id)!.FetchedAt;
		time.Advance(TimeSpan.FromSeconds(10));
		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);

		var snapshot = snapshots.Get(connection.Id)!;
		Assert.Multiple(() =>
		{
			Assert.That(snapshot.Status, Is.EqualTo(ConnectionStatus.Stale));
			Assert.That(snapshot.Failure, Is.EqualTo(FailureCategory.Network));
			Assert.That(snapshot.FetchedAt, Is.EqualTo(firstFetchedAt));
			Assert.That(snapshot.AttemptedAt, Is.EqualTo(_now.AddSeconds(10)));
			Assert.That(snapshot.Metrics.Single().PercentUsed, Is.EqualTo(30m));
		});
	}

	[TestCase("Authentication")]
	[TestCase("Entitlement")]
	[TestCase("EndpointChanged")]
	[TestCase("InvalidResponse")]
	[TestCase("Configuration")]
	public async Task A_hard_failure_replaces_old_values_with_an_error_state(string categoryName)
	{
		var category = Enum.Parse<FailureCategory>(categoryName);
		var (service, time, snapshots, _, provider, _) = Create();
		await using var _service = service;
		var connection = Connection(Guid.NewGuid());
		provider.Results.Enqueue(Ok(Fixtures.PercentMetric(percent: 30)));
		provider.Results.Enqueue(ProviderUsageResult.Failed(category, "detail"));
		service.Configure([connection]);

		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);
		time.Advance(TimeSpan.FromSeconds(10));
		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);

		var snapshot = snapshots.Get(connection.Id)!;
		Assert.Multiple(() =>
		{
			Assert.That(snapshot.Status, Is.EqualTo(ConnectionStatus.Error));
			Assert.That(snapshot.Failure, Is.EqualTo(category));
			Assert.That(snapshot.FailureMessage, Is.EqualTo("detail"));
			Assert.That(snapshot.Metrics, Is.Empty);
			Assert.That(snapshot.FetchedAt, Is.Null);
		});
	}

	[Test]
	public async Task A_transient_failure_without_a_previous_success_is_an_error_with_no_metrics()
	{
		var (service, _, snapshots, _, provider, _) = Create();
		await using var _service = service;
		var connection = Connection(Guid.NewGuid());
		provider.Results.Enqueue(ProviderUsageResult.Failed(FailureCategory.ProviderError, "HTTP 503"));
		service.Configure([connection]);

		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);

		var snapshot = snapshots.Get(connection.Id)!;
		Assert.That(snapshot.Status, Is.EqualTo(ConnectionStatus.Error));
		Assert.That(snapshot.Metrics, Is.Empty);
	}

	[Test]
	public async Task A_metric_removed_from_a_successful_response_is_no_longer_supplied()
	{
		var (service, time, snapshots, _, provider, _) = Create();
		await using var _service = service;
		var connection = Connection(Guid.NewGuid());
		provider.Results.Enqueue(Ok(Fixtures.PercentMetric("rolling"), Fixtures.PercentMetric("weekly")));
		provider.Results.Enqueue(ProviderUsageResult.Failed(FailureCategory.Network));
		provider.Results.Enqueue(Ok(Fixtures.PercentMetric("rolling")));
		service.Configure([connection]);

		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);
		time.Advance(TimeSpan.FromSeconds(10));
		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);
		Assert.That(snapshots.Get(connection.Id)!.Metrics.Select(metric => metric.Id), Is.EqualTo(new List<string> { "rolling", "weekly" }));

		time.Advance(TimeSpan.FromSeconds(10));
		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);

		var snapshot = snapshots.Get(connection.Id)!;
		Assert.That(snapshot.Status, Is.EqualTo(ConnectionStatus.Ok));
		Assert.That(snapshot.Metrics.Select(metric => metric.Id), Is.EqualTo(new List<string> { "rolling" }));
		Assert.That(snapshot.FindMetric("weekly"), Is.Null);
	}

	[Test]
	public async Task A_provider_exception_becomes_a_transient_failure_not_a_crash()
	{
		var provider = new ScriptedProvider
		{
			Handler = _ => throw new InvalidOperationException("boom with secret-value")
		};
		var (service, _, snapshots, _, _, _) = Create(provider);
		await using var _service = service;
		var connection = Connection(Guid.NewGuid());
		service.Configure([connection]);

		var result = await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);

		var snapshot = snapshots.Get(connection.Id)!;
		Assert.That(result.Failed, Is.EqualTo(1));
		Assert.That(snapshot.Status, Is.EqualTo(ConnectionStatus.Error));
		Assert.That(snapshot.Failure, Is.EqualTo(FailureCategory.ProviderError));
		Assert.That(snapshot.FailureMessage, Does.Not.Contain("secret-value"));
	}

	[Test]
	public async Task Models_are_fetched_after_usage_and_refreshed_only_after_six_hours()
	{
		var provider = new ScriptedProvider();
		provider.Results.Enqueue(Ok());
		provider.Results.Enqueue(Ok());
		provider.Results.Enqueue(Ok());
		var (service, time, _, models, _, _) = Create(provider);
		await using var _service = service;
		var connection = Connection(Guid.NewGuid());
		service.Configure([connection]);

		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);
		Assert.That(models.Get(connection.Id), Is.Not.Null);
		Assert.That(provider.ModelCalls, Is.EqualTo(1));

		time.Advance(TimeSpan.FromHours(1));
		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);
		Assert.That(provider.ModelCalls, Is.EqualTo(1));

		time.Advance(TimeSpan.FromHours(6));
		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);
		Assert.That(provider.ModelCalls, Is.EqualTo(2));
	}

	[Test]
	public async Task Reconfiguring_keeps_unchanged_connections_and_resets_changed_or_removed_ones()
	{
		var (service, _, snapshots, _, provider, _) = Create();
		await using var _service = service;
		var kept = Connection(Guid.NewGuid());
		var changed = Connection(Guid.NewGuid());
		var removed = Connection(Guid.NewGuid());
		provider.Results.Enqueue(Ok());
		provider.Results.Enqueue(Ok());
		provider.Results.Enqueue(Ok());
		service.Configure([kept, changed, removed]);
		await service.RefreshAsync(null, force: true, CancellationToken.None);

		var fresh = Connection(Guid.NewGuid());
		var changedNext = changed with { Settings = new Dictionary<string, string> { [ConnectionKeys.RefreshSeconds] = "600" } };
		service.Configure([kept, changedNext, fresh]);

		Assert.Multiple(() =>
		{
			Assert.That(snapshots.Get(kept.Id)!.Status, Is.EqualTo(ConnectionStatus.Ok));
			Assert.That(snapshots.Get(changed.Id)!.Status, Is.EqualTo(ConnectionStatus.NeverFetched));
			Assert.That(snapshots.Get(fresh.Id)!.Status, Is.EqualTo(ConnectionStatus.NeverFetched));
			Assert.That(snapshots.Get(removed.Id), Is.Null);
		});
	}

	[TestCase(1, 60)]
	[TestCase(120, 120)]
	[TestCase(999999, 86400)]
	[TestCase(null, 300)]
	public async Task The_refresh_interval_is_clamped_to_the_provider_bounds(int? configured, int expectedSeconds)
	{
		var (service, _, _, _, _, _) = Create();
		await using var _service = service;

		Assert.That(service.IntervalOf(Connection(Guid.NewGuid(), refreshSeconds: configured)).TotalSeconds, Is.EqualTo(expectedSeconds));
	}

	[Test]
	public async Task An_unknown_provider_is_reported_as_a_configuration_error()
	{
		var (service, _, snapshots, _, _, _) = Create();
		await using var _service = service;
		var connection = Connection(Guid.NewGuid(), providerId: "mystery");

		service.Configure([connection]);

		var snapshot = snapshots.Get(connection.Id)!;
		Assert.That(snapshot.Status, Is.EqualTo(ConnectionStatus.Error));
		Assert.That(snapshot.Failure, Is.EqualTo(FailureCategory.Configuration));
	}

	[Test]
	public async Task A_retry_after_delays_the_next_automatic_poll()
	{
		var (service, time, _, _, provider, _) = Create();
		await using var _service = service;
		var connection = Connection(Guid.NewGuid());
		provider.Results.Enqueue(ProviderUsageResult.Failed(FailureCategory.RateLimited, "HTTP 429", _now.AddSeconds(90)));
		provider.Results.Enqueue(Ok());
		service.Configure([connection]);

		await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);
		Assert.That(provider.Calls, Is.EqualTo(1));

		// The poll loop wakes on the wake signal after the manual fetch and waits until the retry time.
		time.Advance(TimeSpan.FromSeconds(60));
		await Task.Delay(150);
		Assert.That(provider.Calls, Is.EqualTo(1));

		time.Advance(TimeSpan.FromSeconds(40));
		var deadline = DateTime.UtcNow.AddSeconds(5);
		while (provider.Calls < 2 && DateTime.UtcNow < deadline)
		{
			await Task.Delay(25);
		}

		Assert.That(provider.Calls, Is.EqualTo(2));
	}

	[Test]
	public async Task A_throwing_snapshot_subscriber_does_not_break_polling()
	{
		var (service, time, snapshots, _, provider, _) = Create();
		await using var _service = service;
		var seen = 0;
		snapshots.Changed += _ => throw new InvalidOperationException("ui");
		snapshots.Changed += _ => seen++;
		var connection = Connection(Guid.NewGuid(), refreshSeconds: 60);
		provider.Results.Enqueue(Ok(Fixtures.PercentMetric(percent: 11)));
		provider.Results.Enqueue(Ok(Fixtures.PercentMetric(percent: 22)));
		service.Configure([connection]);

		var first = await service.RefreshAsync(connection.Id, force: true, CancellationToken.None);
		Assert.That(first.Refreshed, Is.EqualTo(1));
		Assert.That(snapshots.Get(connection.Id)!.Metrics.Single().PercentUsed, Is.EqualTo(11m));

		time.Advance(TimeSpan.FromMinutes(2));
		var deadline = DateTime.UtcNow.AddSeconds(5);
		while (provider.Calls < 2 && DateTime.UtcNow < deadline)
		{
			await Task.Delay(25);
		}

		Assert.That(provider.Calls, Is.EqualTo(2), "the poll loop survived the throwing subscriber");
		Assert.That(snapshots.Get(connection.Id)!.Metrics.Single().PercentUsed, Is.EqualTo(22m));
		Assert.That(seen, Is.GreaterThanOrEqualTo(3), "the healthy subscriber still received every change");
	}

	[Test]
	public void Store_events_isolate_failing_subscribers()
	{
		var snapshots = new SnapshotStore();
		snapshots.Changed += _ => throw new InvalidOperationException("ui");
		var seen = 0;
		snapshots.Changed += _ => seen++;
		var id = Guid.NewGuid();
		Assert.DoesNotThrow(() => snapshots.Set(Fixtures.Snapshot(id, ConnectionStatus.Ok)));
		Assert.That(seen, Is.EqualTo(1));
	}

	private sealed class ScriptedProvider : IUsageProvider, IModelsProvider
	{
		public string Id => "fake";

		public Queue<ProviderUsageResult> Results { get; } = new();

		public Func<CancellationToken, Task<ProviderUsageResult>>? Handler { get; init; }

		public int Calls { get; private set; }

		public int ModelCalls { get; private set; }

		public async Task<ProviderUsageResult> FetchUsageAsync(ProviderConnection connection, CancellationToken cancellationToken)
		{
			Calls++;
			return Handler is not null ? await Handler(cancellationToken).ConfigureAwait(false) : Results.Dequeue();
		}

		public Task<ProviderModelsResult> FetchModelsAsync(ProviderConnection connection, CancellationToken cancellationToken)
		{
			ModelCalls++;
			return Task.FromResult(ProviderModelsResult.Success([new ModelInfo { Id = "model-1", Name = "Model One" }]));
		}
	}
}
