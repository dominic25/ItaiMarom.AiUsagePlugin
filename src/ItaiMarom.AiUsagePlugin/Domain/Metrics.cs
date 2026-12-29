namespace ItaiMarom.AiUsagePlugin.Domain;

/// <summary>Which side of a provider limit a numeric value describes.</summary>
internal enum MetricDirection
{
	Used,
	Remaining
}

/// <summary>The documented reset window of a metric, used only for the labelled end-of-period projection.</summary>
internal enum MetricPeriod
{
	/// <summary>The adapter does not document a reset window; no projection is shown.</summary>
	None,
	Hourly,
	RollingFiveHours,
	Daily,
	Weekly,
	Monthly
}

/// <summary>
/// One value exactly as a provider supplied it. Nothing here is estimated: a field is null when the
/// provider did not supply it, and a metric that is missing from a response is absent from the snapshot
/// rather than zero.
/// </summary>
internal sealed record MetricSnapshot
{
	public required string Id { get; init; }

	/// <summary>Display label, either provider-supplied or localized from the adapter's own vocabulary.</summary>
	public required string Label { get; init; }

	/// <summary>The supplied amount. Null for percentage-only meters such as OpenCode Go's usage endpoint.</summary>
	public decimal? Value { get; init; }

	/// <summary>The supplied limit, when the provider supplies one alongside the value.</summary>
	public decimal? Limit { get; init; }

	/// <summary>Provider unit such as "%", "USD", "tokens" or "requests". Empty when the provider gives none.</summary>
	public string Unit { get; init; } = string.Empty;

	/// <summary>ISO currency code when the provider states one.</summary>
	public string? Currency { get; init; }

	/// <summary>
	/// Percentage of the limit used, 0-100 or above when the provider reports overage. Either supplied by
	/// the provider or derived from a supplied used value and supplied limit; never estimated.
	/// </summary>
	public decimal? PercentUsed { get; init; }

	/// <summary>True when <see cref="PercentUsed" /> came from the provider rather than from used/limit.</summary>
	public bool PercentIsSupplied { get; init; }

	public MetricDirection Direction { get; init; } = MetricDirection.Used;

	/// <summary>Window the meter covers, localized or provider-supplied, for example "Weekly limit".</summary>
	public string? WindowLabel { get; init; }

	/// <summary>Scope the meter covers, for example "API key" or "Workspace".</summary>
	public string? Scope { get; init; }

	/// <summary>When the provider says the window resets.</summary>
	public DateTimeOffset? ResetsAt { get; init; }

	/// <summary>Documented window length for this metric; <see cref="MetricPeriod.None" /> when unknown.</summary>
	public MetricPeriod Period { get; init; } = MetricPeriod.None;

	/// <summary>When the provider says a credit, key or grant expires.</summary>
	public DateTimeOffset? ExpiresAt { get; init; }

	/// <summary>Provider-supplied state text, for example OpenCode Go's "ok" or "rate-limited".</summary>
	public string? ProviderStatus { get; init; }

	/// <summary>True when the provider reports the limit exhausted.</summary>
	public bool LimitReached { get; init; }

	public bool HasPercent => PercentUsed is not null;

	public bool IsPercentOnly => Value is null && PercentUsed is not null;

	/// <summary>The number a threshold or variable reads: the amount, or the percentage for percent-only meters.</summary>
	public decimal? PrimaryNumber => Value ?? PercentUsed;

	/// <summary>
	/// The one arithmetic the truthfulness rules allow: a percentage derived from a supplied used value
	/// and a supplied limit. Returns null when either is missing or the limit is not positive.
	/// </summary>
	public static decimal? PercentFrom(decimal used, decimal limit)
	{
		return limit > 0m
			? Math.Round(used / limit * 100m, 2, MidpointRounding.AwayFromZero)
			: null;
	}

	/// <summary>
	/// Adds a derived percentage to a used-direction metric that supplied a value and a limit and no
	/// percentage of its own. Returns the metric unchanged otherwise. Remaining-direction metrics never
	/// gain a derived percentage because the rules only allow percentage from supplied used + limit.
	/// </summary>
	public MetricSnapshot WithDerivedPercent()
	{
		if (PercentUsed is not null || Direction != MetricDirection.Used || Value is not { } used || Limit is not { } limit)
		{
			return this;
		}

		return PercentFrom(used, limit) is { } percent
			? this with { PercentUsed = percent, PercentIsSupplied = false }
			: this;
	}
}
