using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Events;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Plugin.Testing;
using MacroDeck.Plugin.Testing.Fakes;
using MacroDeck.Sdk.Events;
using NUnit.Framework;
using Serilog;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class EventEvaluatorTests
{
	private static readonly Guid _connectionId = Guid.Parse("12345678-1234-1234-1234-1234567890ab");
	private static readonly DateTimeOffset _t0 = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

	private static EventBindingValue Value(object value)
	{
		return new EventBindingValue(JsonSerializer.SerializeToElement(value), string.Empty);
	}

	private static EventBinding Binding(string eventId, params (string Key, object Value)[] parameters)
	{
		return new EventBinding
		{
			EventId = eventId,
			Parameters = parameters.ToDictionary(pair => pair.Key, pair => Value(pair.Value), StringComparer.Ordinal)
		};
	}

	private static ConnectionSnapshot Ok(params MetricSnapshot[] metrics)
	{
		return new ConnectionSnapshot
		{
			ConnectionId = _connectionId,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Ok,
			FetchedAt = _t0,
			AttemptedAt = _t0,
			Metrics = metrics
		};
	}

	private sealed class Fixture
	{
		public Fixture(Func<Guid, TimeSpan?>? pollIntervals = null)
		{
			Snapshots = new SnapshotStore();
			Statuses = new ProviderStatusStore();
			Publisher = new FakeEventPublisher();
			Notifier = new FakeUserNotifier();
			Time = new ManualTimeProvider(_t0);
			Evaluator = new UsageEventEvaluator(Snapshots, Statuses, new LoggerConfiguration().CreateLogger(), Time, pollIntervals);
			Evaluator.Attach(Publisher, Notifier);
		}

		public SnapshotStore Snapshots { get; }

		public ProviderStatusStore Statuses { get; }

		public FakeEventPublisher Publisher { get; }

		public FakeUserNotifier Notifier { get; }

		public ManualTimeProvider Time { get; }

		public UsageEventEvaluator Evaluator { get; }

		public void Bind(params EventBinding[] bindings) => Publisher.SetBindings(bindings);

		public async Task EvaluateAsync()
		{
			await Evaluator.EvaluateAsync();
		}

		public static Dictionary<string, object?> ParametersOf(PublishedEvent published)
		{
			return published.Parameters is { } parameters
				? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(parameters.GetRawText())!
					.ToDictionary(pair => pair.Key, pair => (object?)pair.Value.ToString(), StringComparer.Ordinal)
				: [];
		}
	}

	private static EventBinding ThresholdBinding(bool notify = false) => Binding(
		UsageEvents.ThresholdId,
		(UsageEvents.ConnectionParameter, _connectionId.ToString("D")),
		(UsageEvents.MetricParameter, "rolling"),
		(UsageEvents.DirectionParameter, UsageEvents.DirectionAbove),
		(UsageEvents.ThresholdParameter, 80d),
		(UsageEvents.DwellParameter, 10d),
		(UsageEvents.HysteresisParameter, 2d),
		(UsageEvents.NotifyParameter, notify));

	[Test]
	public async Task A_threshold_waits_for_its_dwell_fires_once_and_clears_hysteresis_before_rearming()
	{
		var fixture = new Fixture();
		fixture.Bind(ThresholdBinding());

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 75)));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Is.Empty);

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 90)));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Is.Empty, "the dwell time has not passed");

		fixture.Time.Advance(TimeSpan.FromSeconds(11));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1));
		var published = fixture.Publisher.Published[0];
		Assert.That(published.EventId, Is.EqualTo(UsageEvents.ThresholdId));
		var parameters = Fixture.ParametersOf(published);
		Assert.That(parameters[UsageEvents.PayloadValue], Is.EqualTo("90"));
		Assert.That(parameters[UsageEvents.PayloadConnectionName], Is.EqualTo("OpenCode Go"));
		Assert.That(parameters[UsageEvents.ConnectionParameter], Is.EqualTo(_connectionId.ToString("D")));
		Assert.That(parameters[UsageEvents.MetricParameter], Is.EqualTo("rolling"));
		Assert.That(parameters[UsageEvents.PayloadUnit], Is.EqualTo("%"));

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 95)));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1), "still above the threshold");

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 79)));
		await fixture.EvaluateAsync();
		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 85)));
		fixture.Time.Advance(TimeSpan.FromSeconds(11));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1), "79 is inside the hysteresis band and does not clear the alert");

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 77)));
		await fixture.EvaluateAsync();
		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 85)));
		await fixture.EvaluateAsync();
		fixture.Time.Advance(TimeSpan.FromSeconds(11));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(2));
	}

	[Test]
	public async Task A_below_threshold_fires_on_the_way_down()
	{
		var fixture = new Fixture();
		fixture.Bind(Binding(
			UsageEvents.ThresholdId,
			(UsageEvents.ConnectionParameter, _connectionId.ToString("D")),
			(UsageEvents.MetricParameter, "rolling"),
			(UsageEvents.DirectionParameter, UsageEvents.DirectionBelow),
			(UsageEvents.ThresholdParameter, 10d),
			(UsageEvents.DwellParameter, 0d),
			(UsageEvents.HysteresisParameter, 1d)));

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 50)));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Is.Empty);

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 8)));
		await fixture.EvaluateAsync();

		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1));
	}

	[Test]
	public async Task A_threshold_ignores_stale_and_missing_values()
	{
		var fixture = new Fixture();
		fixture.Bind(ThresholdBinding());
		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 95)) with { Status = ConnectionStatus.Stale, Failure = FailureCategory.Network });
		await fixture.EvaluateAsync();
		fixture.Time.Advance(TimeSpan.FromSeconds(20));
		await fixture.EvaluateAsync();

		Assert.That(fixture.Publisher.Published, Is.Empty);

		fixture.Snapshots.Set(Ok());
		fixture.Time.Advance(TimeSpan.FromSeconds(20));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Is.Empty, "a metric missing from the response is not evaluated");
	}

	[Test]
	public async Task A_notifying_threshold_shows_and_dismisses_a_macro_deck_notification()
	{
		var fixture = new Fixture();
		fixture.Bind(ThresholdBinding(notify: true));

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 90)));
		await fixture.EvaluateAsync();
		fixture.Time.Advance(TimeSpan.FromSeconds(11));
		await fixture.EvaluateAsync();

		Assert.That(fixture.Notifier.Current, Has.Count.EqualTo(1));
		Assert.That(fixture.Notifier.Current[0].Title, Is.EqualTo("Usage threshold crossed"));
		Assert.That(fixture.Notifier.Current[0].Message, Does.Contain("OpenCode Go"));
		Assert.That(fixture.Notifier.Current[0].Level, Is.EqualTo(MacroDeck.Sdk.Notifications.UserNotificationLevel.Warning));

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 40)));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Notifier.Current, Is.Empty);
	}

	[Test]
	public async Task Without_the_notify_toggle_no_notification_is_shown()
	{
		var fixture = new Fixture();
		fixture.Bind(ThresholdBinding(notify: false));

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 90)));
		await fixture.EvaluateAsync();
		fixture.Time.Advance(TimeSpan.FromSeconds(11));
		await fixture.EvaluateAsync();

		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1));
		Assert.That(fixture.Notifier.Current, Is.Empty);
	}

	[Test]
	public async Task Quota_reached_fires_once_per_episode_and_rearms_after_recovery()
	{
		var fixture = new Fixture();
		fixture.Bind(Binding(
			UsageEvents.QuotaReachedId,
			(UsageEvents.ConnectionParameter, _connectionId.ToString("D")),
			(UsageEvents.MetricParameter, "weekly")));

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric("weekly", "Weekly limit", percent: 100, reached: true)));
		await fixture.EvaluateAsync();
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1));
		Assert.That(Fixture.ParametersOf(fixture.Publisher.Published[0])[UsageEvents.PayloadLimitReached], Is.EqualTo("True"));

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric("weekly", "Weekly limit", percent: 0, reached: false)));
		await fixture.EvaluateAsync();
		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric("weekly", "Weekly limit", percent: 100, reached: true)));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(2));
	}

	[Test]
	public async Task A_moved_reset_time_publishes_a_window_reset_once()
	{
		var fixture = new Fixture();
		fixture.Bind(Binding(
			UsageEvents.LimitResetId,
			(UsageEvents.ConnectionParameter, _connectionId.ToString("D")),
			(UsageEvents.MetricParameter, "rolling")));
		var first = _t0.AddHours(5);
		var second = _t0.AddHours(10);

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(resetsAt: first)));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Is.Empty, "the first observation only records the window");

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(resetsAt: first)));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Is.Empty);

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(resetsAt: second)));
		await fixture.EvaluateAsync();
		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(resetsAt: second)));
		await fixture.EvaluateAsync();

		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1));
		var parameters = Fixture.ParametersOf(fixture.Publisher.Published[0]);
		Assert.That(parameters[UsageEvents.PayloadResetsAt], Does.StartWith("2026-12-28T22:00:00"));
		Assert.That(parameters[UsageEvents.PayloadPreviousResetsAt], Does.StartWith("2026-12-28T17:00:00"));
	}

	[Test]
	public async Task Credit_expiry_fires_when_the_supplied_expiry_enters_the_window()
	{
		var fixture = new Fixture();
		fixture.Bind(Binding(
			UsageEvents.CreditExpiryId,
			(UsageEvents.ConnectionParameter, _connectionId.ToString("D")),
			(UsageEvents.MetricParameter, "key"),
			(UsageEvents.WithinDaysParameter, 7d)));

		var far = Fixtures.AmountMetric("key", 10m) with { ExpiresAt = _t0.AddDays(30) };
		fixture.Snapshots.Set(Ok(far));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Is.Empty);

		var near = Fixtures.AmountMetric("key", 10m) with { ExpiresAt = _t0.AddDays(3) };
		fixture.Snapshots.Set(Ok(near));
		await fixture.EvaluateAsync();
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1));
		Assert.That(Fixture.ParametersOf(fixture.Publisher.Published[0])[UsageEvents.PayloadDaysLeft], Is.EqualTo("3"));

		fixture.Snapshots.Set(Ok(far));
		await fixture.EvaluateAsync();
		fixture.Snapshots.Set(Ok(near));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(2));
	}

	[Test]
	public async Task Auth_failure_fires_once_for_a_hard_failure_and_rearms_after_a_success()
	{
		var fixture = new Fixture();
		fixture.Bind(Binding(
			UsageEvents.AuthFailureId,
			(UsageEvents.ConnectionParameter, UsageEvents.AnyConnection),
			(UsageEvents.NotifyParameter, true)));

		fixture.Snapshots.Set(new ConnectionSnapshot
		{
			ConnectionId = _connectionId,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Error,
			Failure = FailureCategory.Authentication,
			FailureMessage = "HTTP 401"
		});
		await fixture.EvaluateAsync();
		await fixture.EvaluateAsync();

		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1));
		var parameters = Fixture.ParametersOf(fixture.Publisher.Published[0]);
		Assert.That(parameters[UsageEvents.PayloadCategory], Is.EqualTo("authentication"));
		Assert.That(fixture.Notifier.Current, Has.Count.EqualTo(1));
		Assert.That(fixture.Notifier.Current[0].Level, Is.EqualTo(MacroDeck.Sdk.Notifications.UserNotificationLevel.Error));

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric()));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Notifier.Current, Is.Empty, "recovery dismisses the notification");

		fixture.Snapshots.Set(new ConnectionSnapshot
		{
			ConnectionId = _connectionId,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Error,
			Failure = FailureCategory.Entitlement
		});
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(2));
		Assert.That(Fixture.ParametersOf(fixture.Publisher.Published[1])[UsageEvents.PayloadCategory], Is.EqualTo("entitlement"));
	}

	[Test]
	public async Task A_transient_failure_does_not_trigger_auth_failure()
	{
		var fixture = new Fixture();
		fixture.Bind(Binding(UsageEvents.AuthFailureId, (UsageEvents.ConnectionParameter, UsageEvents.AnyConnection)));

		fixture.Snapshots.Set(new ConnectionSnapshot
		{
			ConnectionId = _connectionId,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Stale,
			Failure = FailureCategory.Network,
			FetchedAt = _t0
		});
		await fixture.EvaluateAsync();

		Assert.That(fixture.Publisher.Published, Is.Empty);
	}

	[Test]
	public async Task Stale_data_fires_when_the_last_success_is_older_than_the_configured_minutes()
	{
		var fixture = new Fixture();
		fixture.Bind(Binding(
			UsageEvents.StaleDataId,
			(UsageEvents.ConnectionParameter, _connectionId.ToString("D")),
			(UsageEvents.AfterMinutesParameter, 30d)));

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric()));
		await fixture.EvaluateAsync();
		fixture.Time.Advance(TimeSpan.FromMinutes(29));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Is.Empty);

		fixture.Time.Advance(TimeSpan.FromMinutes(2));
		await fixture.EvaluateAsync();
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1));
		Assert.That(Fixture.ParametersOf(fixture.Publisher.Published[0])[UsageEvents.PayloadMinutes], Is.EqualTo("31"));

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric()) with { FetchedAt = _t0.AddMinutes(31) });
		await fixture.EvaluateAsync();
		fixture.Time.Advance(TimeSpan.FromMinutes(31));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(2));
	}

	[Test]
	public async Task Stale_data_waits_for_slow_poll_intervals_before_firing()
	{
		var fixture = new Fixture(_ => TimeSpan.FromHours(1));
		fixture.Bind(Binding(
			UsageEvents.StaleDataId,
			(UsageEvents.ConnectionParameter, _connectionId.ToString("D")),
			(UsageEvents.AfterMinutesParameter, 30d)));

		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric()));
		fixture.Time.Advance(TimeSpan.FromMinutes(35));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Is.Empty, "35 minutes is below 2.5 hours of poll interval");

		fixture.Time.Advance(TimeSpan.FromMinutes(120));
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1), "155 minutes exceeds 2.5 hours of poll interval");
	}

	[Test]
	public async Task Provider_status_changes_publish_and_recovery_does_not_publish()
	{
		var fixture = new Fixture();
		fixture.Bind(Binding(
			UsageEvents.ProviderStatusId,
			(UsageEvents.ConnectionParameter, _connectionId.ToString("D")),
			(UsageEvents.NotifyParameter, true)));
		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric()));

		fixture.Statuses.Set(ProviderStatusSnapshot.Unknown(_t0), _connectionId);
		await fixture.EvaluateAsync();
		fixture.Statuses.Set(new ProviderStatusSnapshot { Source = "feed", FetchedAt = _t0, Indicator = StatusIndicator.None, Description = "All good" }, _connectionId);
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Is.Empty, "operational is not an alert");

		fixture.Statuses.Set(new ProviderStatusSnapshot
		{
			Source = "feed",
			FetchedAt = _t0,
			Indicator = StatusIndicator.Minor,
			Description = "Elevated errors",
			Incidents = [new IncidentInfo("API errors", "investigating", null, null)]
		}, _connectionId);
		await fixture.EvaluateAsync();
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1));
		var parameters = Fixture.ParametersOf(fixture.Publisher.Published[0]);
		Assert.That(parameters[UsageEvents.PayloadIndicator], Is.EqualTo("minor"));
		Assert.That(parameters[UsageEvents.PayloadDescription], Is.EqualTo("Elevated errors"));
		Assert.That(fixture.Notifier.Current, Has.Count.EqualTo(1));

		fixture.Statuses.Set(new ProviderStatusSnapshot { Source = "feed", FetchedAt = _t0, Indicator = StatusIndicator.None, Description = "All good" }, _connectionId);
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(1), "recovery is not published again");
		Assert.That(fixture.Notifier.Current, Is.Empty);

		fixture.Statuses.Set(new ProviderStatusSnapshot { Source = "feed", FetchedAt = _t0, Indicator = StatusIndicator.Critical, Description = "Down" }, _connectionId);
		await fixture.EvaluateAsync();
		Assert.That(fixture.Publisher.Published, Has.Count.EqualTo(2));
	}

	[Test]
	public async Task Bindings_for_other_plugins_are_ignored()
	{
		var fixture = new Fixture();
		fixture.Bind(Binding("someone-elses-event"));
		fixture.Snapshots.Set(Ok(Fixtures.PercentMetric(percent: 100, reached: true)));
		fixture.Statuses.Set(new ProviderStatusSnapshot { Source = "feed", FetchedAt = _t0, Indicator = StatusIndicator.Critical }, _connectionId);

		await fixture.EvaluateAsync();

		Assert.That(fixture.Publisher.Published, Is.Empty);
	}

	[Test]
	public void Event_definitions_are_complete_and_use_unique_ids()
	{
		var definitions = UsageEvents.Definitions;
		Assert.That(definitions.Select(definition => definition.Id).Distinct().Count(), Is.EqualTo(definitions.Count));
		Assert.That(definitions.Select(definition => definition.Id), Is.EquivalentTo(new[]
		{
			UsageEvents.ThresholdId, UsageEvents.QuotaReachedId, UsageEvents.LimitResetId, UsageEvents.CreditExpiryId,
			UsageEvents.AuthFailureId, UsageEvents.StaleDataId, UsageEvents.ProviderStatusId
		}));
		foreach (var definition in definitions)
		{
			Assert.That(definition.Name.IsEmpty, Is.False, definition.Id);
			Assert.That(definition.Description.IsEmpty, Is.False, definition.Id);
			Assert.That(definition.DeliveryKind, Is.EqualTo(MacroDeck.Sdk.Events.EventDeliveryKind.Push), definition.Id);
		}
	}
}
