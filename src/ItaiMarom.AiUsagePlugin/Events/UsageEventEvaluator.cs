using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Sdk.Events;
using MacroDeck.Sdk.Notifications;
using Serilog;

namespace ItaiMarom.AiUsagePlugin.Events;

/// <summary>
/// Evaluates the user's event bindings against the current snapshots and publishes on transitions only:
/// a threshold that has been held for its dwell, a quota that just reached its limit, a window that
/// rolled over, credit entering its expiry window, credentials failing, data going stale, and provider
/// status changing. State is kept per binding and connection so an alert does not repeat every poll.
/// </summary>
internal sealed class UsageEventEvaluator
{
	private static readonly TimeSpan _bindingRefresh = TimeSpan.FromSeconds(5);
	private static readonly HashSet<string> _ourEventIds =
	[
		UsageEvents.ThresholdId,
		UsageEvents.QuotaReachedId,
		UsageEvents.LimitResetId,
		UsageEvents.CreditExpiryId,
		UsageEvents.AuthFailureId,
		UsageEvents.StaleDataId,
		UsageEvents.ProviderStatusId
	];

	private readonly SnapshotStore _snapshots;
	private readonly ProviderStatusStore _statuses;
	private readonly ILogger _logger;
	private readonly TimeProvider _time;
	private readonly Func<Guid, TimeSpan?>? _pollIntervals;
	private readonly ConcurrentDictionary<string, BindingState> _states = new(StringComparer.Ordinal);

	private IEventPublisher? _publisher;
	private IUserNotifier? _notifier;
	private IReadOnlyList<EventBinding> _bindings = [];
	private DateTimeOffset _bindingsAt = DateTimeOffset.MinValue;
	private int _evaluating;

	public UsageEventEvaluator(
		SnapshotStore snapshots,
		ProviderStatusStore statuses,
		ILogger logger,
		TimeProvider time,
		Func<Guid, TimeSpan?>? pollIntervals = null)
	{
		_snapshots = snapshots;
		_statuses = statuses;
		_logger = logger.ForContext<UsageEventEvaluator>();
		_time = time;
		_pollIntervals = pollIntervals;
	}

	public void Attach(IEventPublisher? publisher, IUserNotifier? notifier)
	{
		if (_publisher is { } old)
		{
			old.BindingsChanged -= OnBindingsChanged;
		}

		_publisher = publisher;
		_notifier = notifier;
		_bindingsAt = DateTimeOffset.MinValue;

		if (publisher is null)
		{
			_bindings = [];
			_states.Clear();
		}
		else
		{
			publisher.BindingsChanged += OnBindingsChanged;
		}
	}

	/// <summary>Starts an evaluation without waiting for it; safe to call from snapshot and timer callbacks.</summary>
	public void Trigger()
	{
		_ = EvaluateAsync();
	}

	/// <summary>Evaluates every configured binding against the current state. Never throws to the caller.</summary>
	public async Task EvaluateAsync()
	{
		var publisher = _publisher;
		if (publisher is null || Interlocked.Exchange(ref _evaluating, 1) == 1)
		{
			return;
		}

		try
		{
			await EvaluateCoreAsync(publisher).ConfigureAwait(false);
		}
		catch (Exception exception)
		{
			_logger.Debug("Usage events could not be evaluated: {Reason}", exception.Message);
		}
		finally
		{
			Volatile.Write(ref _evaluating, 0);
		}
	}

	private void OnBindingsChanged()
	{
		_bindingsAt = DateTimeOffset.MinValue;
	}

	private async Task EvaluateCoreAsync(IEventPublisher publisher)
	{
		var now = _time.GetUtcNow();
		if (now - _bindingsAt >= _bindingRefresh)
		{
			try
			{
				_bindings = await HostCalls.RunAsync(() => Task.FromResult(publisher.GetBindings())).ConfigureAwait(false);
				_bindingsAt = now;
			}
			catch (Exception exception)
			{
				_logger.Debug("Event bindings could not be read: {Reason}", exception.Message);
				return;
			}
		}

		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var binding in _bindings)
		{
			if (!_ourEventIds.Contains(binding.EventId))
			{
				continue;
			}

			var key = KeyOf(binding);
			seen.Add(key);
			var state = _states.GetOrAdd(key, _ => new BindingState());
			switch (binding.EventId)
			{
				case UsageEvents.ThresholdId:
					EvaluateThreshold(publisher, binding, state, now);
					break;
				case UsageEvents.QuotaReachedId:
					EvaluateQuotaReached(publisher, binding, state);
					break;
				case UsageEvents.LimitResetId:
					EvaluateLimitReset(publisher, binding, state);
					break;
				case UsageEvents.CreditExpiryId:
					EvaluateCreditExpiry(publisher, binding, state, now);
					break;
				case UsageEvents.AuthFailureId:
					EvaluateAuthFailure(publisher, binding, state);
					break;
				case UsageEvents.StaleDataId:
					EvaluateStaleData(publisher, binding, state, now);
					break;
				case UsageEvents.ProviderStatusId:
					EvaluateProviderStatus(publisher, binding, state);
					break;
			}
		}

		foreach (var key in _states.Keys.Where(key => !seen.Contains(key)).ToArray())
		{
			_states.TryRemove(key, out _);
		}
	}

	private void EvaluateThreshold(IEventPublisher publisher, EventBinding binding, BindingState state, DateTimeOffset now)
	{
		if (SnapshotFor(Text(binding, UsageEvents.ConnectionParameter)) is not { Status: ConnectionStatus.Ok } snapshot ||
			MetricFor(snapshot, binding) is not { } metric ||
			metric.PrimaryNumber is not { } primary ||
			Number(binding, UsageEvents.ThresholdParameter) is not { } threshold)
		{
			return;
		}

		var connectionState = state.For(snapshot.ConnectionId);
		var value = (double)primary;
		var below = string.Equals(Text(binding, UsageEvents.DirectionParameter), UsageEvents.DirectionBelow, StringComparison.OrdinalIgnoreCase);
		var dwell = TimeSpan.FromSeconds(Math.Max(0, Number(binding, UsageEvents.DwellParameter) ?? 0));
		var hysteresis = Math.Max(0, Number(binding, UsageEvents.HysteresisParameter) ?? 0);
		var condition = below ? value <= threshold : value >= threshold;

		if (condition)
		{
			connectionState.Since ??= now;
			if (connectionState.Active || now - connectionState.Since.Value < dwell)
			{
				return;
			}

			connectionState.Active = true;
			PublishThreshold(publisher, binding, snapshot, metric, value, threshold, below ? UsageEvents.DirectionBelow : UsageEvents.DirectionAbove, now);
			return;
		}

		if (!connectionState.Active)
		{
			connectionState.Since = null;
			return;
		}

		var cleared = below ? value > threshold + hysteresis : value < threshold - hysteresis;
		if (cleared)
		{
			connectionState.Active = false;
			connectionState.Since = null;
			Dismiss(binding, snapshot.ConnectionId);
		}
	}

	private void PublishThreshold(
		IEventPublisher publisher,
		EventBinding binding,
		ConnectionSnapshot snapshot,
		MetricSnapshot metric,
		double value,
		double threshold,
		string direction,
		DateTimeOffset now)
	{
		var payload = new Dictionary<string, object?>
		{
			[UsageEvents.ConnectionParameter] = snapshot.ConnectionId.ToString("D"),
			[UsageEvents.MetricParameter] = metric.Id,
			[UsageEvents.PayloadConnectionId] = snapshot.ConnectionId.ToString("D"),
			[UsageEvents.PayloadConnectionName] = snapshot.ConnectionName,
			[UsageEvents.PayloadProviderId] = snapshot.ProviderId,
			[UsageEvents.PayloadMetricId] = metric.Id,
			[UsageEvents.PayloadMetricName] = metric.Label,
			[UsageEvents.PayloadValue] = value,
			[UsageEvents.ThresholdParameter] = threshold,
			[UsageEvents.PayloadDirection] = direction,
			[UsageEvents.PayloadUnit] = UsageText.UnitOf(metric),
			[UsageEvents.PayloadAt] = now.ToString("O", CultureInfo.InvariantCulture)
		};

		var message = LocalizedTexts.Resolve(Strings.Events.Threshold.Notification(
			Literal(snapshot.ConnectionName),
			Literal(metric.Label),
			Literal(FormatNumber(value)),
			Literal(UsageText.UnitOf(metric)),
			Literal(FormatNumber(threshold))));
		Publish(publisher, binding, snapshot.ConnectionId, payload, message, UserNotificationLevel.Warning);
	}

	private void EvaluateQuotaReached(IEventPublisher publisher, EventBinding binding, BindingState state)
	{
		if (SnapshotFor(Text(binding, UsageEvents.ConnectionParameter)) is not { Status: ConnectionStatus.Ok } snapshot ||
			MetricFor(snapshot, binding) is not { } metric)
		{
			return;
		}

		var connectionState = state.For(snapshot.ConnectionId);
		if (metric.LimitReached)
		{
			if (connectionState.Active)
			{
				return;
			}

			connectionState.Active = true;
			var payload = new Dictionary<string, object?>
			{
				[UsageEvents.ConnectionParameter] = snapshot.ConnectionId.ToString("D"),
				[UsageEvents.MetricParameter] = metric.Id,
				[UsageEvents.PayloadConnectionId] = snapshot.ConnectionId.ToString("D"),
				[UsageEvents.PayloadConnectionName] = snapshot.ConnectionName,
				[UsageEvents.PayloadProviderId] = snapshot.ProviderId,
				[UsageEvents.PayloadMetricId] = metric.Id,
				[UsageEvents.PayloadMetricName] = metric.Label,
				[UsageEvents.PayloadValue] = metric.PrimaryNumber is { } number ? (double)number : null,
				[UsageEvents.PayloadUnit] = UsageText.UnitOf(metric),
				[UsageEvents.PayloadWindow] = metric.WindowLabel ?? string.Empty,
				[UsageEvents.PayloadLimitReached] = true,
				[UsageEvents.PayloadResetsAt] = metric.ResetsAt?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
				[UsageEvents.PayloadAt] = _time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture)
			};
			var message = LocalizedTexts.Resolve(Strings.Events.QuotaReached.Notification(
				Literal(snapshot.ConnectionName),
				Literal(metric.Label)));
			Publish(publisher, binding, snapshot.ConnectionId, payload, message, UserNotificationLevel.Warning);
		}
		else if (connectionState.Active)
		{
			connectionState.Active = false;
			Dismiss(binding, snapshot.ConnectionId);
		}
	}

	private void EvaluateLimitReset(IEventPublisher publisher, EventBinding binding, BindingState state)
	{
		if (SnapshotFor(Text(binding, UsageEvents.ConnectionParameter)) is not { Status: ConnectionStatus.Ok } snapshot ||
			MetricFor(snapshot, binding) is not { } metric ||
			metric.ResetsAt is not { } resetsAt)
		{
			return;
		}

		var connectionState = state.For(snapshot.ConnectionId);
		if (connectionState.LastResetsAt is { } previous && resetsAt > previous.AddSeconds(1))
		{
			connectionState.LastResetsAt = resetsAt;
			var payload = new Dictionary<string, object?>
			{
				[UsageEvents.ConnectionParameter] = snapshot.ConnectionId.ToString("D"),
				[UsageEvents.MetricParameter] = metric.Id,
				[UsageEvents.PayloadConnectionId] = snapshot.ConnectionId.ToString("D"),
				[UsageEvents.PayloadConnectionName] = snapshot.ConnectionName,
				[UsageEvents.PayloadProviderId] = snapshot.ProviderId,
				[UsageEvents.PayloadMetricId] = metric.Id,
				[UsageEvents.PayloadMetricName] = metric.Label,
				[UsageEvents.PayloadValue] = metric.PrimaryNumber is { } number ? (double)number : null,
				[UsageEvents.PayloadUnit] = UsageText.UnitOf(metric),
				[UsageEvents.PayloadWindow] = metric.WindowLabel ?? string.Empty,
				[UsageEvents.PayloadResetsAt] = resetsAt.ToString("O", CultureInfo.InvariantCulture),
				[UsageEvents.PayloadPreviousResetsAt] = previous.ToString("O", CultureInfo.InvariantCulture),
				[UsageEvents.PayloadAt] = _time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture)
			};
			var message = LocalizedTexts.Resolve(Strings.Events.LimitReset.Notification(
				Literal(snapshot.ConnectionName),
				Literal(metric.Label)));
			Publish(publisher, binding, snapshot.ConnectionId, payload, message, UserNotificationLevel.Info);
			return;
		}

		connectionState.LastResetsAt = resetsAt;
	}

	private void EvaluateCreditExpiry(IEventPublisher publisher, EventBinding binding, BindingState state, DateTimeOffset now)
	{
		if (SnapshotFor(Text(binding, UsageEvents.ConnectionParameter)) is not { Status: ConnectionStatus.Ok } snapshot ||
			MetricFor(snapshot, binding) is not { } metric ||
			metric.ExpiresAt is not { } expiresAt)
		{
			return;
		}

		var withinDays = Math.Max(0, Number(binding, UsageEvents.WithinDaysParameter) ?? 7);
		var remaining = expiresAt - now;
		var connectionState = state.For(snapshot.ConnectionId);
		var condition = remaining <= TimeSpan.FromDays(withinDays);

		if (condition)
		{
			if (connectionState.Active)
			{
				return;
			}

			connectionState.Active = true;
			var daysLeft = Math.Max(0, remaining.TotalDays);
			var payload = new Dictionary<string, object?>
			{
				[UsageEvents.ConnectionParameter] = snapshot.ConnectionId.ToString("D"),
				[UsageEvents.MetricParameter] = metric.Id,
				[UsageEvents.PayloadConnectionId] = snapshot.ConnectionId.ToString("D"),
				[UsageEvents.PayloadConnectionName] = snapshot.ConnectionName,
				[UsageEvents.PayloadProviderId] = snapshot.ProviderId,
				[UsageEvents.PayloadMetricId] = metric.Id,
				[UsageEvents.PayloadMetricName] = metric.Label,
				[UsageEvents.PayloadValue] = metric.PrimaryNumber is { } number ? (double)number : null,
				[UsageEvents.PayloadUnit] = UsageText.UnitOf(metric),
				[UsageEvents.PayloadWindow] = metric.WindowLabel ?? string.Empty,
				[UsageEvents.PayloadExpiresAt] = expiresAt.ToString("O", CultureInfo.InvariantCulture),
				[UsageEvents.PayloadDaysLeft] = Math.Round(daysLeft, 1),
				[UsageEvents.PayloadAt] = now.ToString("O", CultureInfo.InvariantCulture)
			};
			var message = LocalizedTexts.Resolve(Strings.Events.CreditExpiry.Notification(
				Literal(snapshot.ConnectionName),
				Literal(metric.Label),
				Literal(UsageText.FormatTimestamp(expiresAt))));
			Publish(publisher, binding, snapshot.ConnectionId, payload, message, UserNotificationLevel.Warning);
		}
		else if (connectionState.Active)
		{
			connectionState.Active = false;
			Dismiss(binding, snapshot.ConnectionId);
		}
	}

	private void EvaluateAuthFailure(IEventPublisher publisher, EventBinding binding, BindingState state)
	{
		foreach (var snapshot in SnapshotsFor(binding))
		{
			var failing = snapshot.Status == ConnectionStatus.Error &&
				snapshot.Failure is FailureCategory.Authentication or FailureCategory.Entitlement;
			var connectionState = state.For(snapshot.ConnectionId);
			if (failing && !connectionState.Active)
			{
				connectionState.Active = true;
				var payload = new Dictionary<string, object?>
				{
					[UsageEvents.ConnectionParameter] = snapshot.ConnectionId.ToString("D"),
					[UsageEvents.PayloadConnectionId] = snapshot.ConnectionId.ToString("D"),
					[UsageEvents.PayloadConnectionName] = snapshot.ConnectionName,
					[UsageEvents.PayloadProviderId] = snapshot.ProviderId,
					[UsageEvents.PayloadCategory] = snapshot.Failure.Key(),
					[UsageEvents.PayloadDetail] = snapshot.FailureMessage ?? string.Empty,
					[UsageEvents.PayloadAt] = _time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture)
				};
				var message = LocalizedTexts.Resolve(Strings.Events.AuthFailure.Notification(
					Literal(snapshot.ConnectionName),
					Literal(UsageText.DescribeFailure(snapshot))));
				Publish(publisher, binding, snapshot.ConnectionId, payload, message, UserNotificationLevel.Error);
			}
			else if (!failing && connectionState.Active)
			{
				connectionState.Active = false;
				Dismiss(binding, snapshot.ConnectionId);
			}
		}
	}

	private void EvaluateStaleData(IEventPublisher publisher, EventBinding binding, BindingState state, DateTimeOffset now)
	{
		var baseAfter = TimeSpan.FromMinutes(Math.Max(1, Number(binding, UsageEvents.AfterMinutesParameter) ?? 30));
		foreach (var snapshot in SnapshotsFor(binding))
		{
			if (snapshot.FetchedAt is not { } fetchedAt)
			{
				continue;
			}

			var after = baseAfter;
			if (_pollIntervals?.Invoke(snapshot.ConnectionId) is { TotalSeconds: > 0 } poll)
			{
				// A connection polling slower than the configured threshold is healthy between polls;
				// wait for at least 2.5 poll intervals before calling its data stale.
				var pollAllowance = TimeSpan.FromTicks((long)(poll.Ticks * 2.5));
				if (pollAllowance > after)
				{
					after = pollAllowance;
				}
			}

			var connectionState = state.For(snapshot.ConnectionId);
			var age = now - fetchedAt;
			if (age >= after && !connectionState.Active)
			{
				connectionState.Active = true;
				var minutes = Math.Round(age.TotalMinutes, 1);
				var payload = new Dictionary<string, object?>
				{
					[UsageEvents.ConnectionParameter] = snapshot.ConnectionId.ToString("D"),
					[UsageEvents.PayloadConnectionId] = snapshot.ConnectionId.ToString("D"),
					[UsageEvents.PayloadConnectionName] = snapshot.ConnectionName,
					[UsageEvents.PayloadMinutes] = minutes,
					[UsageEvents.PayloadFetchedAt] = fetchedAt.ToString("O", CultureInfo.InvariantCulture),
					[UsageEvents.PayloadAt] = now.ToString("O", CultureInfo.InvariantCulture)
				};
				var message = LocalizedTexts.Resolve(Strings.Events.StaleData.Notification(
					Literal(snapshot.ConnectionName),
					Literal(FormatNumber(minutes)),
					Literal(UsageText.FormatTimestamp(fetchedAt))));
				Publish(publisher, binding, snapshot.ConnectionId, payload, message, UserNotificationLevel.Warning);
			}
			else if (age < after && connectionState.Active)
			{
				connectionState.Active = false;
				Dismiss(binding, snapshot.ConnectionId);
			}
		}
	}

	private void EvaluateProviderStatus(IEventPublisher publisher, EventBinding binding, BindingState state)
	{
		foreach (var snapshot in SnapshotsFor(binding))
		{
			if (_statuses.Get(snapshot.ConnectionId) is not { } status || status.Indicator == StatusIndicator.Unknown)
			{
				continue;
			}

			var connectionState = state.For(snapshot.ConnectionId);
			var signature = Signature(status);
			if (connectionState.StatusSignature is null)
			{
				connectionState.StatusSignature = signature;
				if (status.Indicator == StatusIndicator.None)
				{
					continue;
				}
			}
			else if (connectionState.StatusSignature == signature)
			{
				continue;
			}
			else
			{
				connectionState.StatusSignature = signature;
				if (status.Indicator == StatusIndicator.None)
				{
					Dismiss(binding, snapshot.ConnectionId);
					continue;
				}
			}

			var payload = new Dictionary<string, object?>
			{
				[UsageEvents.ConnectionParameter] = snapshot.ConnectionId.ToString("D"),
				[UsageEvents.PayloadConnectionId] = snapshot.ConnectionId.ToString("D"),
				[UsageEvents.PayloadConnectionName] = snapshot.ConnectionName,
				[UsageEvents.PayloadIndicator] = IndicatorKey(status.Indicator),
				[UsageEvents.PayloadDescription] = status.Description ?? string.Empty,
				[UsageEvents.PayloadAt] = _time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture)
			};
			var message = LocalizedTexts.Resolve(Strings.Events.ProviderStatus.Notification(
				Literal(snapshot.ConnectionName),
				Literal(status.Description ?? status.Indicator.ToString())));
			Publish(publisher, binding, snapshot.ConnectionId, payload, message, status.Indicator is StatusIndicator.Critical or StatusIndicator.Major ? UserNotificationLevel.Error : UserNotificationLevel.Warning);
		}
	}

	private void Publish(
		IEventPublisher publisher,
		EventBinding binding,
		Guid connectionId,
		Dictionary<string, object?> payload,
		string message,
		UserNotificationLevel level)
	{
		if (!ReferenceEquals(_publisher, publisher))
		{
			return;
		}

		try
		{
			publisher.Publish(binding.EventId, payload);
		}
		catch (Exception exception)
		{
			_logger.Debug("Event {EventId} could not be published: {Reason}", binding.EventId, exception.Message);
		}

		if (!Flag(binding, UsageEvents.NotifyParameter))
		{
			return;
		}

		try
		{
			_notifier?.Notify(new UserNotificationRequest
			{
				Key = NotificationKey(binding, connectionId),
				Title = EventName(binding.EventId),
				Message = message,
				Level = level
			});
		}
		catch (Exception exception)
		{
			_logger.Debug("Notification for {EventId} could not be shown: {Reason}", binding.EventId, exception.Message);
		}
	}

	private void Dismiss(EventBinding binding, Guid? connectionId = null)
	{
		if (!Flag(binding, UsageEvents.NotifyParameter))
		{
			return;
		}

		try
		{
			_notifier?.Dismiss(connectionId is { } id ? NotificationKey(binding, id) : NotificationKey(binding, null));
		}
		catch (Exception exception)
		{
			_logger.Debug("Notification for {EventId} could not be dismissed: {Reason}", binding.EventId, exception.Message);
		}
	}

	private static string NotificationKey(EventBinding binding, Guid? connectionId)
	{
		var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(KeyOf(binding) + "|" + connectionId?.ToString("N")));
		return "usage-alert-" + Convert.ToHexString(bytes, 0, 8).ToLowerInvariant();
	}

	private ConnectionSnapshot? SnapshotFor(string? connectionId)
	{
		return Guid.TryParse(connectionId, out var id) ? _snapshots.Get(id) : null;
	}

	private IReadOnlyList<ConnectionSnapshot> SnapshotsFor(EventBinding binding)
	{
		var selected = Text(binding, UsageEvents.ConnectionParameter);
		if (string.IsNullOrEmpty(selected) || selected == UsageEvents.AnyConnection)
		{
			return _snapshots.GetAll();
		}

		return SnapshotFor(selected) is { } snapshot ? [snapshot] : [];
	}

	private static MetricSnapshot? MetricFor(ConnectionSnapshot snapshot, EventBinding binding)
	{
		return Text(binding, UsageEvents.MetricParameter) is { Length: > 0 } id ? snapshot.FindMetric(id) : null;
	}

	private static string EventName(string eventId)
	{
		return eventId switch
		{
			UsageEvents.ThresholdId => LocalizedTexts.Resolve(Strings.Events.Threshold.Name()),
			UsageEvents.QuotaReachedId => LocalizedTexts.Resolve(Strings.Events.QuotaReached.Name()),
			UsageEvents.LimitResetId => LocalizedTexts.Resolve(Strings.Events.LimitReset.Name()),
			UsageEvents.CreditExpiryId => LocalizedTexts.Resolve(Strings.Events.CreditExpiry.Name()),
			UsageEvents.AuthFailureId => LocalizedTexts.Resolve(Strings.Events.AuthFailure.Name()),
			UsageEvents.StaleDataId => LocalizedTexts.Resolve(Strings.Events.StaleData.Name()),
			UsageEvents.ProviderStatusId => LocalizedTexts.Resolve(Strings.Events.ProviderStatus.Name()),
			_ => eventId
		};
	}

	private static string Signature(ProviderStatusSnapshot status)
	{
		return IndicatorKey(status.Indicator) + "|" + status.Description + "|" +
			string.Join(';', status.Incidents.Select(incident => $"{incident.Name}:{incident.Status}"));
	}

	private static string IndicatorKey(StatusIndicator indicator)
	{
		return indicator switch
		{
			StatusIndicator.None => "none",
			StatusIndicator.Minor => "minor",
			StatusIndicator.Major => "major",
			StatusIndicator.Critical => "critical",
			StatusIndicator.Maintenance => "maintenance",
			_ => "unknown"
		};
	}

	private static string KeyOf(EventBinding binding)
	{
		return binding.EventId + "|" + string.Join(
			"|",
			binding.Parameters
				.OrderBy(pair => pair.Key, StringComparer.Ordinal)
				.Select(pair => pair.Key + "=" + (pair.Value.Value is { } value ? value.ToString() : string.Empty)));
	}

	private static string? Text(EventBinding binding, string name)
	{
		return binding.Parameters.TryGetValue(name, out var value) && value.Value is { } element
			? element.ValueKind switch
			{
				JsonValueKind.String => element.GetString(),
				JsonValueKind.Number => element.GetRawText(),
				JsonValueKind.True => "true",
				JsonValueKind.False => "false",
				_ => null
			}
			: null;
	}

	private static double? Number(EventBinding binding, string name)
	{
		if (!binding.Parameters.TryGetValue(name, out var value) || value.Value is not { } element)
		{
			return null;
		}

		return element.ValueKind switch
		{
			JsonValueKind.Number when element.TryGetDouble(out var number) => number,
			JsonValueKind.String when double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
			_ => null
		};
	}

	private static bool Flag(EventBinding binding, string name)
	{
		return binding.Parameters.TryGetValue(name, out var value) && value.Value is { } element &&
			(element.ValueKind == JsonValueKind.True ||
				(element.ValueKind == JsonValueKind.String && bool.TryParse(element.GetString(), out var parsed) && parsed));
	}

	private static string FormatNumber(double value)
	{
		return value.ToString("0.##", CultureInfo.InvariantCulture);
	}

	private static MacroDeck.Localization.LocalizedText Literal(string text)
	{
		return MacroDeck.Localization.LocalizedText.FromLiteral(text);
	}

	private sealed class BindingState
	{
		private readonly Dictionary<Guid, ConnectionState> _connections = [];

		public ConnectionState For(Guid connectionId)
		{
			if (!_connections.TryGetValue(connectionId, out var state))
			{
				state = new ConnectionState();
				_connections[connectionId] = state;
			}

			return state;
		}
	}

	private sealed class ConnectionState
	{
		public bool Active { get; set; }

		public DateTimeOffset? Since { get; set; }

		public DateTimeOffset? LastResetsAt { get; set; }

		public string? StatusSignature { get; set; }
	}
}
