using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;

namespace ItaiMarom.AiUsagePlugin.Services;

internal sealed record KnownMetric(string Id, string Label, string Unit, bool LimitReached);

/// <summary>
/// The metric ids a connection can offer before (or without) a snapshot: live snapshot metrics first,
/// then the provider's documented meters or the generic mapping's metric ids.
/// </summary>
internal static class MetricCatalogue
{
	public static IReadOnlyList<KnownMetric> Known(ProviderConnection connection, ConnectionSnapshot? snapshot)
	{
		if (snapshot is { Metrics.Count: > 0 })
		{
			return
			[
				.. snapshot.Metrics.Select(metric => new KnownMetric(metric.Id, metric.Label, UsageText.UnitOf(metric), metric.LimitReached))
			];
		}

		switch (connection.ProviderId)
		{
			case OpenCodeGoProvider.ProviderId:
				return
				[
					new KnownMetric("rolling", LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.RollingLabel()), "%", false),
					new KnownMetric("weekly", LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.WeeklyLabel()), "%", false),
					new KnownMetric("monthly", LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.MonthlyLabel()), "%", false)
				];

			case GenericJsonProvider.ProviderId:
				var mapping = GenericMapping.TryParse(connection.Setting(GenericKeys.MappingJson), out _);
				return mapping is not null
					? [.. mapping.Metrics.Select(metric => new KnownMetric(metric.Id, metric.Label, !string.IsNullOrEmpty(metric.Currency) ? metric.Currency : metric.Unit, false))]
					: [];

			default:
				return [];
		}
	}
}
