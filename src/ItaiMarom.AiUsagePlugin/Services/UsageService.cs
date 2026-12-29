using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using Serilog;

namespace ItaiMarom.AiUsagePlugin.Services;

internal sealed record RefreshResult(int Refreshed, int Throttled, int Failed);

/// <summary>
/// The central fetch scheduler. One poll loop per connection; every widget, variable, action and UI
/// session shares the one snapshot it produces. A manual refresh coalesces with an in-flight fetch and
/// is throttled per connection; provider calls are bounded by a global concurrency cap and back off on
/// failure or Retry-After.
/// </summary>
internal sealed class UsageService : IAsyncDisposable
{
	public const int GlobalConcurrency = 4;

	public static readonly TimeSpan ManualThrottle = TimeSpan.FromSeconds(5);

	public static readonly TimeSpan ModelsRefresh = TimeSpan.FromHours(6);

	private static readonly TimeSpan _maxBackoff = TimeSpan.FromMinutes(30);

	private readonly ProviderRegistry _providers;
	private readonly SnapshotStore _snapshots;
	private readonly ModelCatalogueStore _models;
	private readonly HistoryStore? _history;
	private readonly ILogger _logger;
	private readonly TimeProvider _time;
	private readonly SemaphoreSlim _concurrency = new(GlobalConcurrency, GlobalConcurrency);
	private readonly object _gate = new();
	private readonly Dictionary<Guid, ConnectionState> _states = [];
	private readonly List<Task> _retired = [];

	public UsageService(
		ProviderRegistry providers,
		SnapshotStore snapshots,
		ModelCatalogueStore models,
		HistoryStore? history,
		ILogger logger,
		TimeProvider time)
	{
		_providers = providers;
		_snapshots = snapshots;
		_models = models;
		_history = history;
		_logger = logger.ForContext<UsageService>();
		_time = time;
	}

	/// <summary>Current connections, in configuration order.</summary>
	public IReadOnlyList<ProviderConnection> Connections
	{
		get
		{
			lock (_gate)
			{
				return [.. _states.Values.Select(state => state.Connection)];
			}
		}
	}

	/// <summary>
	/// Applies the configured connections. Unchanged connections keep their snapshot and loop; removed
	/// ones stop and lose their snapshot (history is forgotten); new or changed ones start fresh.
	/// </summary>
	public void Configure(IReadOnlyList<ProviderConnection> connections)
	{
		var toStop = new List<ConnectionState>();
		var toStart = new List<ConnectionState>();
		var removed = new List<Guid>();
		var unconfigured = new List<ConnectionSnapshot>();

		lock (_gate)
		{
			var incoming = connections.ToDictionary(connection => connection.Id);
			foreach (var (id, state) in _states.ToList())
			{
				if (!incoming.TryGetValue(id, out var next))
				{
					_states.Remove(id);
					toStop.Add(state);
					removed.Add(id);
				}
				else if (!SameConnection(state.Connection, next))
				{
					_states.Remove(id);
					toStop.Add(state);
				}
			}

			foreach (var connection in connections)
			{
				if (_states.ContainsKey(connection.Id))
				{
					continue;
				}

				var descriptor = _providers.FindDescriptor(connection.ProviderId);
				var provider = _providers.FindProvider(connection.ProviderId);
				if (descriptor is null || provider is null)
				{
					unconfigured.Add(new ConnectionSnapshot
					{
						ConnectionId = connection.Id,
						ProviderId = connection.ProviderId,
						ConnectionName = connection.Name,
						Status = ConnectionStatus.Error,
						Failure = FailureCategory.Configuration,
						FailureMessage = "unknown-provider",
						AttemptedAt = _time.GetUtcNow()
					});
					continue;
				}

				var state = new ConnectionState(connection, descriptor, provider);
				_states[connection.Id] = state;
				toStart.Add(state);
			}
		}

		foreach (var state in toStop)
		{
			state.Cancellation.Cancel();
			state.Wake.TryRelease();
			lock (_gate)
			{
				_retired.Add(CleanupStateAsync(state));
			}
		}

		foreach (var id in removed)
		{
			_snapshots.Remove(id);
			_models.Remove(id);
			_history?.Forget(id);
		}

		foreach (var state in toStart)
		{
			_snapshots.Set(ConnectionSnapshot.NeverFetched(state.Connection.Id, state.Connection.ProviderId, state.Connection.Name));
			_models.Remove(state.Connection.Id);
			state.NextDueAt = _time.GetUtcNow() + TimeSpan.FromMilliseconds(150 + Random.Shared.Next(500));
			state.Loop = Task.Run(() => RunLoopAsync(state));
		}

		foreach (var snapshot in unconfigured)
		{
			_snapshots.Set(snapshot);
		}
	}

	/// <summary>
	/// Refreshes one connection, or every connection when <paramref name="connectionId" /> is null.
	/// A manual refresh inside <see cref="ManualThrottle" /> is reported as throttled; <paramref name="force" />
	/// skips the throttle (used by an issue's Retry button).
	/// </summary>
	public async Task<RefreshResult> RefreshAsync(Guid? connectionId, bool force, CancellationToken cancellationToken)
	{
		var targets = new List<ConnectionState>();
		lock (_gate)
		{
			if (connectionId is { } id)
			{
				if (_states.TryGetValue(id, out var single))
				{
					targets.Add(single);
				}
			}
			else
			{
				targets.AddRange(_states.Values);
			}
		}

		var pending = new List<(Task<bool>? Task, bool Throttled)>(targets.Count);
		lock (_gate)
		{
			foreach (var state in targets)
			{
				if (state.InFlight is { } running)
				{
					pending.Add((running, false));
					continue;
				}

				var now = _time.GetUtcNow();
				if (!force && state.LastAttemptAt is { } last && now - last < ManualThrottle)
				{
					pending.Add((null, true));
					continue;
				}

				state.LastAttemptAt = now;
				var fetch = Task.Run(() => FetchAndApplyAsync(state, now), CancellationToken.None);
				TrackLocked(state, fetch);
				pending.Add((fetch, false));
			}
		}

		int refreshed = 0, throttled = 0, failed = 0;
		foreach (var (task, isThrottled) in pending)
		{
			if (isThrottled)
			{
				throttled++;
				continue;
			}

			try
			{
				if (await task!.WaitAsync(cancellationToken).ConfigureAwait(false))
				{
					refreshed++;
				}
				else
				{
					failed++;
				}
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception)
			{
				failed++;
			}
		}

		return new RefreshResult(refreshed, throttled, failed);
	}

	/// <summary>Effective poll interval for a connection: its setting clamped to the provider's bounds.</summary>
	public TimeSpan IntervalOf(ProviderConnection connection)
	{
		var descriptor = _providers.FindDescriptor(connection.ProviderId) ?? ProviderRegistry.OpenCodeGo();
		var seconds = Math.Clamp(
			connection.IntSetting(ConnectionKeys.RefreshSeconds, descriptor.DefaultRefreshSeconds),
			descriptor.MinimumRefreshSeconds,
			86400);
		return TimeSpan.FromSeconds(seconds);
	}

	public async Task StopAsync()
	{
		List<ConnectionState> states;
		List<Task> retired;
		lock (_gate)
		{
			states = [.. _states.Values];
			retired = [.. _retired];
			_states.Clear();
			_retired.Clear();
		}

		foreach (var state in states)
		{
			state.Cancellation.Cancel();
			state.Wake.TryRelease();
		}

		foreach (var state in states)
		{
			await WaitForStateAsync(state).ConfigureAwait(false);
			state.Cancellation.Dispose();
			state.Wake.Dispose();
		}

		foreach (var cleanup in retired)
		{
			try
			{
				await cleanup.ConfigureAwait(false);
			}
			catch (Exception)
			{
			}
		}
	}

	private static async Task WaitForStateAsync(ConnectionState state)
	{
		if (state.Loop is { } loop)
		{
			try
			{
				await loop.ConfigureAwait(false);
			}
			catch (Exception)
			{
			}
		}

		if (state.InFlight is { } inFlight)
		{
			try
			{
				await inFlight.ConfigureAwait(false);
			}
			catch (Exception)
			{
			}
		}
	}

	private static async Task CleanupStateAsync(ConnectionState state)
	{
		await WaitForStateAsync(state).ConfigureAwait(false);
		state.Cancellation.Dispose();
		state.Wake.Dispose();
	}

	public async ValueTask DisposeAsync()
	{
		await StopAsync().ConfigureAwait(false);
		_concurrency.Dispose();
	}

	private async Task RunLoopAsync(ConnectionState state)
	{
		var cancellationToken = state.Cancellation.Token;
		try
		{
			while (!cancellationToken.IsCancellationRequested)
			{
				TimeSpan wait;
				lock (_gate)
				{
					wait = state.NextDueAt - _time.GetUtcNow();
				}

				if (wait > TimeSpan.Zero)
				{
					using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
					var delay = Task.Delay(wait, _time, linked.Token);
					var wake = state.Wake.WaitAsync(linked.Token);
					var finished = await Task.WhenAny(delay, wake).ConfigureAwait(false);
					linked.Cancel();
					try
					{
						await finished.ConfigureAwait(false);
					}
					catch (OperationCanceledException)
					{
						if (cancellationToken.IsCancellationRequested)
						{
							break;
						}
					}

					if (cancellationToken.IsCancellationRequested)
					{
						break;
					}

					// A wake only means the due time may have moved (a manual fetch ran); go back and
					// recompute. The timer is also rechecked because it can fire a moment early.
					lock (_gate)
					{
						wait = state.NextDueAt - _time.GetUtcNow();
					}

					if (finished != delay || wait > TimeSpan.Zero)
					{
						continue;
					}
				}

				cancellationToken.ThrowIfCancellationRequested();

				Task<bool>? fetch = null;
				Task<bool>? existing = null;
				lock (_gate)
				{
					if (state.InFlight is { } running)
					{
						existing = running;
					}
					else
					{
						var now = _time.GetUtcNow();
						state.LastAttemptAt = now;
						fetch = Task.Run(() => FetchAndApplyAsync(state, now), CancellationToken.None);
						TrackLocked(state, fetch);
					}
				}

				var awaited = fetch ?? existing;
				if (awaited is not null)
				{
					try
					{
						await awaited.ConfigureAwait(false);
					}
					catch (OperationCanceledException)
					{
						if (cancellationToken.IsCancellationRequested)
						{
							break;
						}
					}
					catch (Exception)
					{
						// A failed fetch is recorded by FetchAndApplyAsync; keep the loop alive.
					}
				}
			}
		}
		catch (OperationCanceledException)
		{
			// Stopped or reconfigured.
		}
		catch (Exception exception)
		{
			_logger.Error(exception, "The poll loop for {Connection} stopped unexpectedly.", state.Connection.Name);
		}
	}

	private void TrackLocked(ConnectionState state, Task<bool> fetch)
	{
		state.InFlight = fetch;
		_ = fetch.ContinueWith(
			completed =>
			{
				lock (_gate)
				{
					if (ReferenceEquals(state.InFlight, completed))
					{
						state.InFlight = null;
					}
				}

				state.Wake.TryRelease();
				_ = completed.Exception;
			},
			CancellationToken.None,
			TaskContinuationOptions.ExecuteSynchronously,
			TaskScheduler.Default);
	}

	private async Task<bool> FetchAndApplyAsync(ConnectionState state, DateTimeOffset attemptedAt)
	{
		var connection = state.Connection;
		var cancellationToken = state.Cancellation.Token;
		ProviderUsageResult result;

		await _concurrency.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			result = await state.Provider.FetchUsageAsync(connection, cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception exception)
		{
			_logger.Debug("Usage fetch for {Connection} threw {ExceptionType}.", connection.Name, exception.GetType().Name);
			result = ProviderUsageResult.Failed(FailureCategory.ProviderError, "exception");
		}
		finally
		{
			_concurrency.Release();
		}

		if (cancellationToken.IsCancellationRequested)
		{
			return false;
		}

		var now = _time.GetUtcNow();
		ConnectionSnapshot snapshot;
		if (result.Succeeded)
		{
			snapshot = new ConnectionSnapshot
			{
				ConnectionId = connection.Id,
				ProviderId = connection.ProviderId,
				ConnectionName = connection.Name,
				Status = ConnectionStatus.Ok,
				FetchedAt = now,
				AttemptedAt = attemptedAt,
				Metrics = result.Metrics,
				Inventory = result.Inventory
			};

			int recoveredFrom;
			lock (_gate)
			{
				recoveredFrom = state.ConsecutiveFailures;
				state.ConsecutiveFailures = 0;
				state.LastLoggedFailure = FailureCategory.None;
				state.NextDueAt = now + WithJitter(IntervalOfLocked(state), 0.05);
			}

			if (recoveredFrom > 0)
			{
				_logger.Information(
					"Usage fetch recovered for connection {ConnectionId} ({Connection}) provider {ProviderId} (experimental={Experimental}) after {Failures} failure(s).",
					connection.Id,
					connection.Name,
					connection.ProviderId,
					state.Descriptor.Experimental,
					recoveredFrom);
			}

			_logger.Debug(
				"{Connection} refreshed with {MetricCount} metric(s).",
				connection.Name,
				result.Metrics.Count);
		}
		else
		{
			var previous = _snapshots.Get(connection.Id);
			int failures;
			var logFailure = false;
			lock (_gate)
			{
				state.ConsecutiveFailures++;
				failures = state.ConsecutiveFailures;
				if (failures == 1 || state.LastLoggedFailure != result.Failure)
				{
					state.LastLoggedFailure = result.Failure;
					logFailure = true;
				}

				state.NextDueAt = now + Backoff(IntervalOfLocked(state), failures, now, result.RetryAfter);
			}

			if (logFailure)
			{
				_logger.Warning(
					"Usage fetch failed for connection {ConnectionId} ({Connection}) provider {ProviderId} (experimental={Experimental}): {Category} ({Detail}), consecutive failures {Failures}.",
					connection.Id,
					connection.Name,
					connection.ProviderId,
					state.Descriptor.Experimental,
					result.Failure,
					result.FailureDetail ?? "no detail",
					failures);
			}

			if (result.Failure.IsTransient() &&
				previous is { FetchedAt: not null, Status: ConnectionStatus.Ok or ConnectionStatus.Stale })
			{
				snapshot = previous with
				{
					Status = ConnectionStatus.Stale,
					Failure = result.Failure,
					FailureMessage = result.FailureDetail,
					AttemptedAt = attemptedAt,
					RetryAfter = result.RetryAfter
				};
			}
			else
			{
				snapshot = new ConnectionSnapshot
				{
					ConnectionId = connection.Id,
					ProviderId = connection.ProviderId,
					ConnectionName = connection.Name,
					Status = ConnectionStatus.Error,
					Failure = result.Failure,
					FailureMessage = result.FailureDetail,
					AttemptedAt = attemptedAt,
					RetryAfter = result.RetryAfter
				};
			}

			_logger.Debug(
				"{Connection} fetch failed: {Category} ({Detail}).",
				connection.Name,
				result.Failure,
				result.FailureDetail ?? "no detail");
		}

		_snapshots.Set(snapshot);

		if (result.Succeeded)
		{
			if (_history is not null)
			{
				try
				{
					await _history.RecordAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
				}
				catch (Exception exception)
				{
					_logger.Debug("History for {Connection} was not recorded: {Reason}.", connection.Name, exception.Message);
				}
			}

			await RefreshModelsIfDueAsync(state, now).ConfigureAwait(false);
		}

		return result.Succeeded;
	}

	private async Task RefreshModelsIfDueAsync(ConnectionState state, DateTimeOffset now)
	{
		var connection = state.Connection;
		if (!state.Descriptor.SupportsModels || _providers.FindModelsProvider(connection.ProviderId) is not { } modelsProvider)
		{
			return;
		}

		var existing = _models.Get(connection.Id);
		if (existing is not null && now - existing.FetchedAt < ModelsRefresh)
		{
			return;
		}

		var cancellationToken = state.Cancellation.Token;
		ProviderModelsResult result;
		await _concurrency.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			result = await modelsProvider.FetchModelsAsync(connection, cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception exception)
		{
			_logger.Debug("Model list for {Connection} threw {ExceptionType}.", connection.Name, exception.GetType().Name);
			result = ProviderModelsResult.Failed(FailureCategory.ProviderError, "exception");
		}
		finally
		{
			_concurrency.Release();
		}

		if (cancellationToken.IsCancellationRequested)
		{
			return;
		}

		if (result.Succeeded)
		{
			_models.Set(new ModelCatalogue
			{
				ConnectionId = connection.Id,
				FetchedAt = _time.GetUtcNow(),
				Models = result.Models
			});
		}
		else
		{
			_models.SetError(connection.Id, result.FailureDetail ?? result.Failure.Key());
			_logger.Debug(
				"Model list for {Connection} failed: {Category} ({Detail}).",
				connection.Name,
				result.Failure,
				result.FailureDetail ?? "no detail");
		}
	}

	private TimeSpan IntervalOfLocked(ConnectionState state)
	{
		return IntervalOf(state.Connection);
	}

	private static TimeSpan WithJitter(TimeSpan interval, double fraction)
	{
		var factor = 1d + ((Random.Shared.NextDouble() * 2d) - 1d) * fraction;
		return TimeSpan.FromSeconds(Math.Max(1d, interval.TotalSeconds * factor));
	}

	private static TimeSpan Backoff(TimeSpan interval, int failures, DateTimeOffset now, DateTimeOffset? retryAfter)
	{
		if (retryAfter is { } retry && retry > now + TimeSpan.FromSeconds(1))
		{
			return retry - now;
		}

		var exponent = Math.Min(Math.Max(failures - 1, 0), 5);
		var seconds = Math.Min(interval.TotalSeconds * Math.Pow(2, exponent), _maxBackoff.TotalSeconds);
		return WithJitter(TimeSpan.FromSeconds(seconds), 0.1);
	}

	private static bool SameConnection(ProviderConnection left, ProviderConnection right)
	{
		return string.Equals(left.ProviderId, right.ProviderId, StringComparison.Ordinal) &&
			string.Equals(left.Name, right.Name, StringComparison.Ordinal) &&
			SameMap(left.Settings, right.Settings) &&
			SameMap(left.Secrets, right.Secrets);
	}

	private static bool SameMap(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right)
	{
		if (left.Count != right.Count)
		{
			return false;
		}

		foreach (var pair in left)
		{
			if (!right.TryGetValue(pair.Key, out var value) ||
				!string.Equals(pair.Value, value, StringComparison.Ordinal))
			{
				return false;
			}
		}

		return true;
	}

	private sealed class ConnectionState(ProviderConnection connection, ProviderDescriptor descriptor, IUsageProvider provider)
	{
		public ProviderConnection Connection { get; } = connection;

		public ProviderDescriptor Descriptor { get; } = descriptor;

		public IUsageProvider Provider { get; } = provider;

		public CancellationTokenSource Cancellation { get; } = new();

		public SemaphoreSlim Wake { get; } = new(0, 1);

		public Task? Loop { get; set; }

		public Task<bool>? InFlight { get; set; }

		public DateTimeOffset NextDueAt { get; set; }

		public DateTimeOffset? LastAttemptAt { get; set; }

		public int ConsecutiveFailures { get; set; }

		public FailureCategory LastLoggedFailure { get; set; } = FailureCategory.None;
	}
}

internal static class SemaphoreSlimExtensions
{
	public static void TryRelease(this SemaphoreSlim semaphore)
	{
		try
		{
			semaphore.Release();
		}
		catch (SemaphoreFullException)
		{
		}
		catch (ObjectDisposedException)
		{
		}
	}
}
