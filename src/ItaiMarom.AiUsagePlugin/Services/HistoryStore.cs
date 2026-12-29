using System.Text.Json;
using System.Text.Json.Serialization;
using ItaiMarom.AiUsagePlugin.Domain;
using MacroDeck.Sdk.Storage;
using Serilog;

namespace ItaiMarom.AiUsagePlugin.Services;

internal sealed record HistorySample(
	DateTimeOffset FetchedAt,
	decimal? Value,
	decimal? Limit,
	decimal? PercentUsed,
	bool LimitReached);

internal sealed record MetricHistory(
	string Id,
	string Label,
	string Unit,
	IReadOnlyList<HistorySample> Samples,
	MetricDirection Direction = MetricDirection.Used,
	string? WindowLabel = null,
	string? Scope = null,
	string? Currency = null);

internal sealed record ConnectionHistory(Guid ConnectionId, IReadOnlyList<MetricHistory> Metrics);

/// <summary>
/// Bounded history of extracted provider values, persisted through integration storage. It is explicitly
/// plugin-recorded history: one sample per successful fetch that supplied the metric, gaps where none was
/// supplied or no fetch happened, and never interpolated or estimated points.
/// </summary>
internal sealed class HistoryStore : IDisposable
{
	public const int MaxSamplesPerMetric = 120;

	public const int MaxSamplesPerConnection = 600;

	public const int MaxMetricsPerConnection = 32;

	private static readonly JsonSerializerOptions _json = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		WriteIndented = false
	};

	private static readonly JsonSerializerOptions _jsonIndented = new(_json) { WriteIndented = true };

	private IIntegrationStorage? _storage;
	private readonly ILogger _logger;
	private readonly SemaphoreSlim _gate = new(1, 1);
	private readonly Dictionary<Guid, ConnectionRecord> _records = [];
	private readonly object _viewGate = new();
	private readonly Dictionary<Guid, ConnectionHistory> _view = [];
	private readonly object _forgetGate = new();
	private Task _pendingForget = Task.CompletedTask;

	public HistoryStore(ILogger logger)
	{
		_logger = logger.ForContext<HistoryStore>();
	}

	/// <summary>Raised after a fetch appended history samples, with the connection id; never inside the lock.</summary>
	public event Action<Guid>? Changed;

	/// <summary>Binds the integration's storage. Called from InitializeAsync; safe to call again on reconnect.</summary>
	public void Attach(IIntegrationStorage storage)
	{
		_storage = storage;
	}

	public static string KeyOf(Guid connectionId) => "history-" + connectionId.ToString("N");

	/// <summary>Loads any stored history for the given connections and drops records for removed ones.</summary>
	public async Task ConfigureAsync(IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken)
	{
		await WaitForPendingForgetAsync().ConfigureAwait(false);
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			var wanted = connectionIds.ToHashSet();
			foreach (var id in _records.Keys.Where(id => !wanted.Contains(id)).ToList())
			{
				_records.Remove(id);
				await SafeDeleteAsync(id, cancellationToken).ConfigureAwait(false);
			}

			foreach (var id in wanted)
			{
				if (!_records.ContainsKey(id))
				{
					_records[id] = await LoadAsync(id, cancellationToken).ConfigureAwait(false) ?? new ConnectionRecord();
				}
			}

			PublishView();
		}
		finally
		{
			_gate.Release();
		}
	}

	/// <summary>Appends one sample per metric present in a successful snapshot and persists the record.</summary>
	public async Task RecordAsync(ConnectionSnapshot snapshot, CancellationToken cancellationToken)
	{
		await WaitForPendingForgetAsync().ConfigureAwait(false);
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		var changed = false;
		try
		{
			if (!_records.TryGetValue(snapshot.ConnectionId, out var record))
			{
				record = await LoadAsync(snapshot.ConnectionId, cancellationToken).ConfigureAwait(false) ?? new ConnectionRecord();
				_records[snapshot.ConnectionId] = record;
			}

			if (snapshot.FetchedAt is not { } fetchedAt)
			{
				return;
			}

			foreach (var metric in snapshot.Metrics)
			{
				record.Add(metric.Id, metric.Label, metric.Unit, new HistorySample(
					fetchedAt,
					metric.Value,
					metric.Limit,
					metric.PercentUsed,
					metric.LimitReached), metric.Direction, metric.WindowLabel, metric.Scope, metric.Currency);
			}

			record.Trim();
			await PersistAsync(snapshot.ConnectionId, record, cancellationToken).ConfigureAwait(false);
			PublishView();
			changed = true;
		}
		finally
		{
			_gate.Release();
		}

		if (changed)
		{
			RaiseChanged(snapshot.ConnectionId);
		}
	}

	private void RaiseChanged(Guid connectionId)
	{
		if (Changed is not { } handlers)
		{
			return;
		}

		foreach (var handler in handlers.GetInvocationList())
		{
			try
			{
				((Action<Guid>)handler)(connectionId);
			}
			catch (Exception)
			{
				// A failing widget subscriber must never stop history recording or another subscriber.
			}
		}
	}

	/// <summary>
	/// Forgets a removed connection and deletes its stored history. The deletion is serialized behind
	/// earlier forgets and observed by later reads/writes, so a re-added connection cannot be deleted
	/// after it was loaded again; exceptions are caught inside the task.
	/// </summary>
	public void Forget(Guid connectionId)
	{
		lock (_forgetGate)
		{
			var previous = _pendingForget;
			_pendingForget = Task.Run(async () =>
			{
				try
				{
					await previous.ConfigureAwait(false);
				}
				catch (Exception)
				{
				}

				try
				{
					await _gate.WaitAsync().ConfigureAwait(false);
					try
					{
						_records.Remove(connectionId);
						await SafeDeleteAsync(connectionId, CancellationToken.None).ConfigureAwait(false);
						PublishView();
					}
					finally
					{
						_gate.Release();
					}
				}
				catch (Exception exception)
				{
					_logger.Debug("Stored history for {ConnectionId} was not forgotten: {Reason}.", connectionId, exception.Message);
				}
			});
		}
	}

	private async Task WaitForPendingForgetAsync()
	{
		Task pending;
		lock (_forgetGate)
		{
			pending = _pendingForget;
		}

		try
		{
			await pending.ConfigureAwait(false);
		}
		catch (Exception)
		{
		}
	}

	/// <summary>In-memory history for one connection, oldest sample first per metric.</summary>
	public ConnectionHistory? Get(Guid connectionId)
	{
		lock (_viewGate)
		{
			return _view.GetValueOrDefault(connectionId);
		}
	}

	/// <summary>
	/// Serializes recorded history as JSON for export. The note makes clear this is plugin-recorded data.
	/// </summary>
	public string ExportJson(IReadOnlyList<ProviderConnection> connections, Guid? connectionId, DateTimeOffset exportedAt)
	{
		var export = new HistoryExport
		{
			ExportedAt = exportedAt,
			Note = LocalizedTexts.Resolve(Strings.History.ExportNote())
		};

		lock (_viewGate)
		{
			foreach (var connection in connections)
			{
				if (connectionId is not null && connection.Id != connectionId.Value)
				{
					continue;
				}

				if (!_view.TryGetValue(connection.Id, out var history) || history.Metrics.Count == 0)
				{
					continue;
				}

				export.Connections.Add(new HistoryExportConnection
				{
					ConnectionId = connection.Id.ToString("D"),
					Name = connection.Name,
					Provider = connection.ProviderId,
					Metrics =
					[
						.. history.Metrics.Select(metric => new HistoryExportMetric
						{
							Id = metric.Id,
							Label = metric.Label,
							Unit = metric.Unit,
							Direction = metric.Direction == MetricDirection.Remaining ? "remaining" : "used",
							Window = metric.WindowLabel,
							Scope = metric.Scope,
							Currency = metric.Currency,
							Samples =
							[
								.. metric.Samples.Select(sample => new HistoryExportSample
								{
									FetchedAt = sample.FetchedAt,
									Value = sample.Value,
									Limit = sample.Limit,
									PercentUsed = sample.PercentUsed,
									LimitReached = sample.LimitReached
								})
							]
						})
					]
				});
			}
		}

		return JsonSerializer.Serialize(export, _jsonIndented);
	}

	public void Dispose()
	{
		_gate.Dispose();
	}

	private void PublishView()
	{
		lock (_viewGate)
		{
			_view.Clear();
			foreach (var (id, record) in _records)
			{
				_view[id] = new ConnectionHistory(id, record.Snapshot());
			}
		}
	}

	private async Task<ConnectionRecord?> LoadAsync(Guid connectionId, CancellationToken cancellationToken)
	{
		if (_storage is not { } storage)
		{
			return null;
		}

		try
		{
			var read = await storage.ReadAsync(KeyOf(connectionId), _ => true, cancellationToken).ConfigureAwait(false);
			if (read.Status != IntegrationStorageReadStatus.Found || read.Content is not { Length: > 0 } content)
			{
				return null;
			}

			var dto = JsonSerializer.Deserialize<StoredHistory>(content, _json);
			if (dto?.Metrics is null)
			{
				return null;
			}

			var record = new ConnectionRecord();
			foreach (var pair in dto.Metrics.Take(MaxMetricsPerConnection))
			{
				if (pair.Value is null)
				{
					continue;
				}

				var label = pair.Value.Label ?? pair.Key;
				var unit = pair.Value.Unit ?? string.Empty;
				var direction = Enum.TryParse<MetricDirection>(pair.Value.Direction, ignoreCase: true, out var parsedDirection)
					? parsedDirection
					: MetricDirection.Used;
				foreach (var sample in (pair.Value.Samples ?? []).TakeLast(MaxSamplesPerMetric))
				{
					if (sample?.FetchedAt is { } at)
					{
						record.Add(pair.Key, label, unit, new HistorySample(at, sample.Value, sample.Limit, sample.PercentUsed, sample.LimitReached ?? false), direction, pair.Value.Window, pair.Value.Scope, pair.Value.Currency);
					}
				}
			}

			return record;
		}
		catch (JsonException)
		{
			_logger.Debug("Stored history for {ConnectionId} was unreadable and is reset.", connectionId);
			return null;
		}
	}

	private async Task PersistAsync(Guid connectionId, ConnectionRecord record, CancellationToken cancellationToken)
	{
		if (_storage is not { } storage)
		{
			return;
		}

		var dto = new StoredHistory
		{
			Version = 1,
			ConnectionId = connectionId.ToString("D"),
			Metrics = record.Snapshot().ToDictionary(
				metric => metric.Id,
				metric => (StoredMetric?)new StoredMetric
				{
					Label = metric.Label,
					Unit = metric.Unit,
					Direction = metric.Direction == MetricDirection.Remaining ? "remaining" : "used",
					Window = metric.WindowLabel,
					Scope = metric.Scope,
					Currency = metric.Currency,
					Samples =
					[
						.. metric.Samples.Select(sample => (StoredSample?)new StoredSample
						{
							FetchedAt = sample.FetchedAt,
							Value = sample.Value,
							Limit = sample.Limit,
							PercentUsed = sample.PercentUsed,
							LimitReached = sample.LimitReached
						})
					]
				},
				StringComparer.Ordinal)
		};

		await storage.WriteAsync(KeyOf(connectionId), JsonSerializer.Serialize(dto, _json), cancellationToken).ConfigureAwait(false);
	}

	private async Task SafeDeleteAsync(Guid connectionId, CancellationToken cancellationToken)
	{
		if (_storage is not { } storage)
		{
			return;
		}

		try
		{
			await storage.DeleteAsync(KeyOf(connectionId), cancellationToken).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			_logger.Debug("Stored history for {ConnectionId} was not deleted: {Reason}.", connectionId, exception.Message);
		}
	}

	private sealed class ConnectionRecord
	{
		private readonly Dictionary<string, MetricRecord> _metrics = new(StringComparer.Ordinal);

		public void Add(string id, string label, string unit, HistorySample sample, MetricDirection direction, string? window, string? scope, string? currency)
		{
			if (!_metrics.TryGetValue(id, out var metric))
			{
				if (_metrics.Count >= MaxMetricsPerConnection)
				{
					return;
				}

				metric = new MetricRecord();
				_metrics[id] = metric;
			}

			metric.Label = label;
			metric.Unit = unit;
			metric.Direction = direction;
			metric.Window = window;
			metric.Scope = scope;
			metric.Currency = currency;
			metric.Samples.Add(sample);
		}

		public void Trim()
		{
			foreach (var metric in _metrics.Values)
			{
				while (metric.Samples.Count > MaxSamplesPerMetric)
				{
					metric.Samples.RemoveAt(0);
				}
			}

			var total = _metrics.Values.Sum(metric => metric.Samples.Count);
			while (total > MaxSamplesPerConnection)
			{
				var oldest = _metrics.Values
					.Where(metric => metric.Samples.Count > 0)
					.OrderBy(metric => metric.Samples[0].FetchedAt)
					.FirstOrDefault();
				if (oldest is null)
				{
					break;
				}

				oldest.Samples.RemoveAt(0);
				total--;
			}
		}

		public IReadOnlyList<MetricHistory> Snapshot()
		{
			return
			[
				.. _metrics
					.OrderBy(pair => pair.Key, StringComparer.Ordinal)
					.Select(pair => new MetricHistory(
						pair.Key,
						pair.Value.Label,
						pair.Value.Unit,
						[.. pair.Value.Samples],
						pair.Value.Direction,
						pair.Value.Window,
						pair.Value.Scope,
						pair.Value.Currency))
			];
		}
	}

	private sealed class MetricRecord
	{
		public string Label { get; set; } = string.Empty;

		public string Unit { get; set; } = string.Empty;

		public MetricDirection Direction { get; set; } = MetricDirection.Used;

		public string? Window { get; set; }

		public string? Scope { get; set; }

		public string? Currency { get; set; }

		public List<HistorySample> Samples { get; } = [];
	}

	private sealed class StoredHistory
	{
		public int Version { get; set; }

		public string? ConnectionId { get; set; }

		public Dictionary<string, StoredMetric?>? Metrics { get; set; }
	}

	private sealed class StoredMetric
	{
		public string? Label { get; set; }

		public string? Unit { get; set; }

		public string? Direction { get; set; }

		public string? Window { get; set; }

		public string? Scope { get; set; }

		public string? Currency { get; set; }

		public List<StoredSample?>? Samples { get; set; }
	}

	private sealed class StoredSample
	{
		public DateTimeOffset? FetchedAt { get; set; }

		public decimal? Value { get; set; }

		public decimal? Limit { get; set; }

		public decimal? PercentUsed { get; set; }

		public bool? LimitReached { get; set; }
	}

	private sealed class HistoryExport
	{
		public DateTimeOffset ExportedAt { get; set; }

		public string Note { get; set; } = string.Empty;

		public List<HistoryExportConnection> Connections { get; set; } = [];
	}

	private sealed class HistoryExportConnection
	{
		public string ConnectionId { get; set; } = string.Empty;

		public string Name { get; set; } = string.Empty;

		public string Provider { get; set; } = string.Empty;

		public List<HistoryExportMetric> Metrics { get; set; } = [];
	}

	private sealed class HistoryExportMetric
	{
		public string Id { get; set; } = string.Empty;

		public string Label { get; set; } = string.Empty;

		public string Unit { get; set; } = string.Empty;

		public string Direction { get; set; } = "used";

		public string? Window { get; set; }

		public string? Scope { get; set; }

		public string? Currency { get; set; }

		public List<HistoryExportSample> Samples { get; set; } = [];
	}

	private sealed class HistoryExportSample
	{
		public DateTimeOffset FetchedAt { get; set; }

		public decimal? Value { get; set; }

		public decimal? Limit { get; set; }

		public decimal? PercentUsed { get; set; }

		public bool LimitReached { get; set; }
	}
}
