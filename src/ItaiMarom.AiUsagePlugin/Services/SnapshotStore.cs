using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Services;

/// <summary>The latest snapshot of every connection, shared by widgets, variables, events and the hub page.</summary>
internal sealed class SnapshotStore
{
	private readonly object _gate = new();
	private readonly Dictionary<Guid, ConnectionSnapshot> _snapshots = [];

	/// <summary>Raised after a snapshot changed, with the connection id. Never raised inside the lock.</summary>
	public event Action<Guid>? Changed;

	public ConnectionSnapshot? Get(Guid connectionId)
	{
		lock (_gate)
		{
			return _snapshots.GetValueOrDefault(connectionId);
		}
	}

	public IReadOnlyList<ConnectionSnapshot> GetAll()
	{
		lock (_gate)
		{
			return [.. _snapshots.Values.OrderBy(snapshot => snapshot.ConnectionName, StringComparer.OrdinalIgnoreCase)];
		}
	}

	public void Set(ConnectionSnapshot snapshot)
	{
		lock (_gate)
		{
			_snapshots[snapshot.ConnectionId] = snapshot;
		}

		RaiseChanged(snapshot.ConnectionId);
	}

	public void Remove(Guid connectionId)
	{
		bool removed;
		lock (_gate)
		{
			removed = _snapshots.Remove(connectionId);
		}

		if (removed)
		{
			RaiseChanged(connectionId);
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
				// A failing UI/variable subscriber must never stop polling or another subscriber.
			}
		}
	}
}

/// <summary>The latest model catalogue per connection, fetched separately from usage values.</summary>
internal sealed class ModelCatalogueStore
{
	private readonly object _gate = new();
	private readonly Dictionary<Guid, ModelCatalogue> _catalogues = [];
	private readonly Dictionary<Guid, string> _errors = [];

	public event Action<Guid>? Changed;

	public ModelCatalogue? Get(Guid connectionId)
	{
		lock (_gate)
		{
			return _catalogues.GetValueOrDefault(connectionId);
		}
	}

	/// <summary>The last models fetch failure detail, cleared by the next successful fetch.</summary>
	public string? ErrorOf(Guid connectionId)
	{
		lock (_gate)
		{
			return _errors.GetValueOrDefault(connectionId);
		}
	}

	public void Set(ModelCatalogue catalogue)
	{
		lock (_gate)
		{
			_catalogues[catalogue.ConnectionId] = catalogue;
			_errors.Remove(catalogue.ConnectionId);
		}

		RaiseChanged(catalogue.ConnectionId);
	}

	public void SetError(Guid connectionId, string? detail)
	{
		lock (_gate)
		{
			if (detail is null)
			{
				_errors.Remove(connectionId);
			}
			else
			{
				_errors[connectionId] = detail;
			}
		}

		RaiseChanged(connectionId);
	}

	public void Remove(Guid connectionId)
	{
		bool changed;
		lock (_gate)
		{
			changed = _catalogues.Remove(connectionId) | _errors.Remove(connectionId);
		}

		if (changed)
		{
			RaiseChanged(connectionId);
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
				// A failing subscriber must never stop polling or another subscriber.
			}
		}
	}
}

/// <summary>Provider status per connection, from official status feeds where one is configured.</summary>
internal sealed class ProviderStatusStore
{
	private readonly object _gate = new();
	private readonly Dictionary<Guid, ProviderStatusSnapshot> _statuses = [];

	public event Action<Guid>? Changed;

	public ProviderStatusSnapshot? Get(Guid connectionId)
	{
		lock (_gate)
		{
			return _statuses.GetValueOrDefault(connectionId);
		}
	}

	public IReadOnlyDictionary<Guid, ProviderStatusSnapshot> GetAll()
	{
		lock (_gate)
		{
			return new Dictionary<Guid, ProviderStatusSnapshot>(_statuses);
		}
	}

	public void Set(ProviderStatusSnapshot status, Guid connectionId)
	{
		lock (_gate)
		{
			_statuses[connectionId] = status;
		}

		RaiseChanged(connectionId);
	}

	public void Remove(Guid connectionId)
	{
		bool removed;
		lock (_gate)
		{
			removed = _statuses.Remove(connectionId);
		}

		if (removed)
		{
			RaiseChanged(connectionId);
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
				// A failing subscriber must never stop the status loop or another subscriber.
			}
		}
	}
}
