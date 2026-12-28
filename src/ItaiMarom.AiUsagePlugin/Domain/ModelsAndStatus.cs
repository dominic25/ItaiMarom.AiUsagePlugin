namespace ItaiMarom.AiUsagePlugin.Domain;

/// <summary>One model as returned by a provider's model list. Every optional field is null when not supplied.</summary>
internal sealed record ModelInfo
{
	public required string Id { get; init; }

	public string? Name { get; init; }

	public string? Type { get; init; }

	public long? ContextLimit { get; init; }

	public long? OutputLimit { get; init; }

	public decimal? InputPricePerMillion { get; init; }

	public decimal? OutputPricePerMillion { get; init; }

	public string? Currency { get; init; }

	/// <summary>Plan or tier labels with the provider's raw allowance value, for example "Go" and "100".</summary>
	public IReadOnlyList<ModelAllowance> Allowances { get; init; } = [];

	/// <summary>Additional supplied details shown verbatim, such as a provider's own pricing unit.</summary>
	public IReadOnlyList<string> Notes { get; init; } = [];
}

internal sealed record ModelAllowance(string Plan, string Value);

internal sealed record ModelCatalogue
{
	public required Guid ConnectionId { get; init; }

	public required DateTimeOffset FetchedAt { get; init; }

	public required IReadOnlyList<ModelInfo> Models { get; init; }
}

/// <summary>A read-only fact about what a credential can see: a key label, organization, workspace or budget.</summary>
internal sealed record InventoryItem(string Kind, string Label, string? Detail = null);

internal enum StatusIndicator
{
	Unknown,
	None,
	Minor,
	Major,
	Critical,
	Maintenance
}

internal sealed record IncidentInfo(string Name, string Status, string? Url, DateTimeOffset? UpdatedAt);

/// <summary>
/// A provider's published status. <see cref="Unknown" /> is the honest answer whenever the provider has
/// no status feed we can read.
/// </summary>
internal sealed record ProviderStatusSnapshot
{
	public required string Source { get; init; }

	public required DateTimeOffset FetchedAt { get; init; }

	public StatusIndicator Indicator { get; init; } = StatusIndicator.Unknown;

	public string? Description { get; init; }

	public string? PageUrl { get; init; }

	public IReadOnlyList<IncidentInfo> Incidents { get; init; } = [];

	public static ProviderStatusSnapshot Unknown(DateTimeOffset at, string source = "")
	{
		return new ProviderStatusSnapshot { Source = source, FetchedAt = at, Indicator = StatusIndicator.Unknown };
	}
}
