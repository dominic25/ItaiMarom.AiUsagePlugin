using System.Globalization;
using ItaiMarom.AiUsagePlugin.Domain;
using MacroDeck.Localization;

namespace ItaiMarom.AiUsagePlugin.Services;

/// <summary>
/// Turns snapshots into the strings widgets, variables and pages show. Every sentence lives in Strings;
/// this class only formats provider-supplied numbers and timestamps.
/// </summary>
internal static class UsageText
{
	public static string Number(decimal value)
	{
		return value.ToString("0.########", CultureInfo.InvariantCulture);
	}

	public static string Percent(decimal value)
	{
		return value.ToString("0.##", CultureInfo.InvariantCulture);
	}

	/// <summary>The bar fill as a 0-100 fraction, clamped; null when no percentage is known.</summary>
	public static double? BarFraction(MetricSnapshot? metric)
	{
		if (metric?.PercentUsed is not { } percent)
		{
			return null;
		}

		return (double)Math.Clamp(percent, 0m, 100m) / 100d;
	}

	/// <summary>The value line for a metric, for example "30% used" or "25.5 of 100 USD used".</summary>
	public static string ValueText(MetricSnapshot metric)
	{
		if (metric.IsPercentOnly)
		{
			return Resolve(Strings.Widgets.Usage.PercentUsed(Literal(Percent(metric.PercentUsed!.Value))));
		}

		if (metric.Value is not { } value)
		{
			return Resolve(Strings.Widgets.Usage.NotSupplied());
		}

		var unit = UnitOf(metric);
		if (metric.Limit is { } limit)
		{
			var key = metric.Direction == MetricDirection.Remaining
				? Strings.Widgets.Usage.RemainingOfLimit(Literal(Number(value)), Literal(Number(limit)), Literal(unit))
				: Strings.Widgets.Usage.UsedOfLimit(Literal(Number(value)), Literal(Number(limit)), Literal(unit));
			return Resolve(key);
		}

		var plain = metric.Direction == MetricDirection.Remaining
			? Strings.Widgets.Usage.Remaining(Literal(Number(value)), Literal(unit))
			: Strings.Widgets.Usage.Used(Literal(Number(value)), Literal(unit));
		return Resolve(plain);
	}

	/// <summary>Window and scope, for example "Weekly limit · API key". Empty when the provider supplied neither.</summary>
	public static string ContextLine(MetricSnapshot metric)
	{
		var parts = new List<string>(2);
		if (!string.IsNullOrWhiteSpace(metric.WindowLabel))
		{
			parts.Add(metric.WindowLabel);
		}

		if (!string.IsNullOrWhiteSpace(metric.Scope))
		{
			parts.Add(metric.Scope);
		}

		if (parts.Count > 0 && metric.ProviderStatus is { Length: > 0 } status && !IsBoilerplateStatus(status))
		{
			parts.Add(status);
		}

		return string.Join(" · ", parts);
	}

	public static string UnitOf(MetricSnapshot metric)
	{
		return !string.IsNullOrEmpty(metric.Currency) ? metric.Currency : metric.Unit;
	}

	public static string ResetsLine(MetricSnapshot metric)
	{
		return metric.ResetsAt is { } resetsAt
			? Resolve(Strings.Widgets.Usage.ResetsAt(Literal(FormatTimestamp(resetsAt))))
			: string.Empty;
	}

	/// <summary>
	/// Countdown to a provider-supplied reset time, for example "Resets in 2h 15m". The target is always the
	/// supplier's timestamp; only the clock difference is formatted here.
	/// </summary>
	public static string ResetsInLine(MetricSnapshot metric, DateTimeOffset now)
	{
		if (metric.ResetsAt is not { } resetsAt)
		{
			return string.Empty;
		}

		return resetsAt <= now
			? Resolve(Strings.Widgets.Usage.ResetsNow())
			: Resolve(Strings.Widgets.Usage.ResetsIn(Literal(Countdown(resetsAt, now))));
	}

	/// <summary>Compact countdown text such as "3d 4h", "2h 15m", "45m" or "&lt;1m" for a supplied reset time.</summary>
	public static string Countdown(DateTimeOffset resetsAt, DateTimeOffset now)
	{
		var remaining = resetsAt - now;
		if (remaining <= TimeSpan.Zero)
		{
			return Resolve(Strings.Widgets.Usage.ResetsNow());
		}

		if (remaining.TotalDays >= 1)
		{
			return Resolve(Strings.Widgets.Usage.CountdownDays(
				Literal(((int)remaining.TotalDays).ToString(CultureInfo.InvariantCulture)),
				Literal(remaining.Hours.ToString(CultureInfo.InvariantCulture))));
		}

		if (remaining.TotalHours >= 1)
		{
			return Resolve(Strings.Widgets.Usage.CountdownHours(
				Literal(((int)remaining.TotalHours).ToString(CultureInfo.InvariantCulture)),
				Literal(remaining.Minutes.ToString(CultureInfo.InvariantCulture))));
		}

		var minutes = (int)remaining.TotalMinutes;
		return minutes >= 1
			? Resolve(Strings.Widgets.Usage.CountdownMinutes(Literal(minutes.ToString(CultureInfo.InvariantCulture))))
			: Resolve(Strings.Widgets.Usage.CountdownUnderMinute());
	}

	public static string ExpiresLine(MetricSnapshot metric)
	{
		return metric.ExpiresAt is { } expiresAt
			? Resolve(Strings.Widgets.Usage.ExpiresAt(Literal(FormatTimestamp(expiresAt))))
			: string.Empty;
	}

	public static string FormatTimestamp(DateTimeOffset at)
	{
		return at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
	}

	/// <summary>
	/// Compact local timestamp for the Graph x-axis: clock time for spans under a day, month and day
	/// for multi-day spans, and the short date for spans of a year or more.
	/// </summary>
	public static string FormatGraphAxis(DateTimeOffset at, TimeSpan span)
	{
		var local = at.ToLocalTime();
		var culture = CultureInfo.CurrentCulture;
		if (span < TimeSpan.FromDays(1))
		{
			return local.ToString("t", culture);
		}

		if (span >= TimeSpan.FromDays(365))
		{
			return local.ToString("d", culture);
		}

		return local.ToString("MMM d", culture);
	}

	/// <summary>Short localized title for a failure category.</summary>
	public static string FailureTitle(FailureCategory category)
	{
		return category switch
		{
			FailureCategory.Authentication => Resolve(Strings.Errors.Authentication()),
			FailureCategory.Entitlement => Resolve(Strings.Errors.Entitlement()),
			FailureCategory.EndpointChanged => Resolve(Strings.Errors.EndpointChanged()),
			FailureCategory.Network => Resolve(Strings.Errors.Network()),
			FailureCategory.RateLimited => Resolve(Strings.Errors.RateLimited()),
			FailureCategory.ProviderError => Resolve(Strings.Errors.ProviderError()),
			FailureCategory.Rejected => Resolve(Strings.Errors.Rejected()),
			FailureCategory.InvalidResponse => Resolve(Strings.Errors.InvalidResponse()),
			FailureCategory.Configuration => Resolve(Strings.Errors.Configuration()),
			_ => Resolve(Strings.Errors.Unknown())
		};
	}

	/// <summary>Localized title plus the safe technical detail, when there is one.</summary>
	public static string DescribeFailure(ConnectionSnapshot snapshot)
	{
		var title = FailureTitle(snapshot.Failure);
		return string.IsNullOrWhiteSpace(snapshot.FailureMessage)
			? title
			: Resolve(Strings.Errors.WithDetail(Literal(title), Literal(snapshot.FailureMessage)));
	}

	public static string FormatAge(TimeSpan age)
	{
		if (age < TimeSpan.Zero)
		{
			age = TimeSpan.Zero;
		}

		if (age < TimeSpan.FromMinutes(1))
		{
			return Resolve(Strings.Common.AgeSeconds(Literal(((int)age.TotalSeconds).ToString(CultureInfo.InvariantCulture))));
		}

		if (age < TimeSpan.FromHours(1))
		{
			return Resolve(Strings.Common.AgeMinutes(Literal(((int)age.TotalMinutes).ToString(CultureInfo.InvariantCulture))));
		}

		if (age < TimeSpan.FromDays(1))
		{
			return Resolve(Strings.Common.AgeHours(Literal(((int)age.TotalHours).ToString(CultureInfo.InvariantCulture))));
		}

		return Resolve(Strings.Common.AgeDays(Literal(((int)age.TotalDays).ToString(CultureInfo.InvariantCulture))));
	}

	private static bool IsBoilerplateStatus(string status)
	{
		return status.Equals("ok", StringComparison.OrdinalIgnoreCase) ||
			status.Equals("available", StringComparison.OrdinalIgnoreCase);
	}

	private static LocalizedText Literal(string text) => LocalizedText.FromLiteral(text);

	private static string Resolve(LocalizedString text) => LocalizedTexts.Resolve(text);
}
