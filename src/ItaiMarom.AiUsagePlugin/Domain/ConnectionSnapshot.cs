namespace ItaiMarom.AiUsagePlugin.Domain;

internal enum ConnectionStatus
{
	/// <summary>No fetch has completed yet.</summary>
	NeverFetched,

	/// <summary>The last fetch succeeded; values are current as of <see cref="ConnectionSnapshot.FetchedAt" />.</summary>
	Ok,

	/// <summary>The last fetch failed transiently; values are the last successful ones and must be shown as stale.</summary>
	Stale,

	/// <summary>The connection cannot be read. No values are shown so an old number never outlives the credential or endpoint.</summary>
	Error
}

internal enum FailureCategory
{
	None,
	Authentication,
	Entitlement,
	EndpointChanged,
	Network,
	RateLimited,
	ProviderError,
	Rejected,
	InvalidResponse,
	Configuration
}

internal static class FailureCategories
{
	/// <summary>
	/// A transient failure may keep showing the last successful values, marked stale with their timestamp.
	/// Everything else is a hard error: showing an old number under a broken credential or endpoint lies.
	/// </summary>
	public static bool IsTransient(this FailureCategory category)
	{
		return category is FailureCategory.Network
			or FailureCategory.RateLimited
			or FailureCategory.ProviderError;
	}

	/// <summary>The stable suffix used in issue ids and logs; never shown raw to users.</summary>
	public static string Key(this FailureCategory category)
	{
		return category switch
		{
			FailureCategory.Authentication => "authentication",
			FailureCategory.Entitlement => "entitlement",
			FailureCategory.EndpointChanged => "endpoint",
			FailureCategory.Network => "network",
			FailureCategory.RateLimited => "rate-limited",
			FailureCategory.ProviderError => "provider",
			FailureCategory.Rejected => "rejected",
			FailureCategory.InvalidResponse => "invalid-response",
			FailureCategory.Configuration => "configuration",
			_ => "none"
		};
	}
}

/// <summary>
/// The state of one connection as every surface sees it: widgets, variables, events, issues and the hub
/// page. Metrics are present only in <see cref="ConnectionStatus.Ok" /> and <see cref="ConnectionStatus.Stale" />.
/// </summary>
internal sealed record ConnectionSnapshot
{
	public required Guid ConnectionId { get; init; }

	public required string ProviderId { get; init; }

	public required string ConnectionName { get; init; }

	public ConnectionStatus Status { get; init; } = ConnectionStatus.NeverFetched;

	public FailureCategory Failure { get; init; } = FailureCategory.None;

	/// <summary>Safe, short explanation. Never contains credentials or a raw response body.</summary>
	public string? FailureMessage { get; init; }

	/// <summary>Time of the last successful fetch (UTC). Stale values keep this timestamp.</summary>
	public DateTimeOffset? FetchedAt { get; init; }

	/// <summary>Time of the most recent attempt (UTC).</summary>
	public DateTimeOffset? AttemptedAt { get; init; }

	/// <summary>When the provider asked us to come back, from Retry-After.</summary>
	public DateTimeOffset? RetryAfter { get; init; }

	public IReadOnlyList<MetricSnapshot> Metrics { get; init; } = [];

	/// <summary>Read-only credential inventory reported alongside the last successful usage fetch.</summary>
	public IReadOnlyList<InventoryItem> Inventory { get; init; } = [];

	public MetricSnapshot? FindMetric(string metricId)
	{
		return Metrics.FirstOrDefault(metric => string.Equals(metric.Id, metricId, StringComparison.Ordinal));
	}

	public static ConnectionSnapshot NeverFetched(Guid connectionId, string providerId, string connectionName)
	{
		return new ConnectionSnapshot
		{
			ConnectionId = connectionId,
			ProviderId = providerId,
			ConnectionName = connectionName
		};
	}
}
