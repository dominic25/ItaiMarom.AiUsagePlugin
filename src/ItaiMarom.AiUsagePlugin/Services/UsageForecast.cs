using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Services;

/// <summary>
/// A clearly labelled linear end-of-period projection computed from the provider-supplied used percentage
/// and the documented window length. It is an estimate, never a provider-supplied value.
/// </summary>
internal sealed record UsageProjection(
	double ProjectedPercent,
	DateTimeOffset ResetsAt,
	double ElapsedFraction,
	bool ReachesLimit);

internal static class UsageForecast
{
	/// <summary>Start of the documented window ending at <paramref name="resetsAt" />, or null when unknown.</summary>
	public static DateTimeOffset? PeriodStart(DateTimeOffset resetsAt, MetricPeriod period)
	{
		return period switch
		{
			MetricPeriod.Hourly => resetsAt.AddHours(-1),
			MetricPeriod.RollingFiveHours => resetsAt.AddHours(-5),
			MetricPeriod.Daily => resetsAt.AddDays(-1),
			MetricPeriod.Weekly => resetsAt.AddDays(-7),
			MetricPeriod.Monthly => resetsAt.AddMonths(-1),
			_ => null
		};
	}

	/// <summary>
	/// Projects the used percentage to the period end at the current linear pace: percent * total / elapsed.
	/// Only Used-direction metrics with a supplied or derived percentage, a future reset and a documented
	/// window get a projection; remaining-direction metrics never get one.
	/// </summary>
	public static UsageProjection? Project(MetricSnapshot metric, DateTimeOffset now)
	{
		if (metric.Direction != MetricDirection.Used ||
			metric.PercentUsed is not { } percent ||
			metric.ResetsAt is not { } resetsAt ||
			resetsAt <= now ||
			PeriodStart(resetsAt, metric.Period) is not { } start)
		{
			return null;
		}

		var total = resetsAt - start;
		var elapsed = now - start;
		if (total <= TimeSpan.Zero || elapsed < TimeSpan.FromMinutes(1))
		{
			return null;
		}

		var projected = Math.Round((double)percent * (total.TotalSeconds / elapsed.TotalSeconds), 1, MidpointRounding.AwayFromZero);
		if (double.IsNaN(projected) || double.IsInfinity(projected))
		{
			return null;
		}

		return new UsageProjection(
			projected,
			resetsAt,
			Math.Clamp(elapsed.TotalSeconds / total.TotalSeconds, 0d, 1d),
			projected >= 100d);
	}
}
