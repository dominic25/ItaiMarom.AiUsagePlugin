using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.Events;

namespace ItaiMarom.AiUsagePlugin.Events;

/// <summary>
/// The alert and status events this plugin publishes to Macro Deck automations. Thresholds are always
/// user-defined; nothing here derives an allowance or a limit from a plan name or price.
/// </summary>
internal static class UsageEvents
{
	internal const string ProviderName = "";

	internal const string ThresholdId = "usage-threshold";
	internal const string QuotaReachedId = "quota-reached";
	internal const string LimitResetId = "limit-reset";
	internal const string CreditExpiryId = "credit-expiry";
	internal const string AuthFailureId = "auth-failure";
	internal const string StaleDataId = "stale-data";
	internal const string ProviderStatusId = "provider-status";

	internal const string ConnectionParameter = "connection";
	internal const string MetricParameter = "metric";
	internal const string DirectionParameter = "direction";
	internal const string ThresholdParameter = "threshold";
	internal const string DwellParameter = "dwell";
	internal const string HysteresisParameter = "hysteresis";
	internal const string WithinDaysParameter = "withinDays";
	internal const string AfterMinutesParameter = "afterMinutes";
	internal const string NotifyParameter = "notify";

	internal const string DirectionAbove = "above";
	internal const string DirectionBelow = "below";

	internal const string ConnectionsSource = "connections";
	internal const string MetricsSource = "metrics";
	internal const string AnyConnection = "*";

	internal const string PayloadConnectionId = "connectionId";
	internal const string PayloadConnectionName = "connectionName";
	internal const string PayloadProviderId = "providerId";
	internal const string PayloadMetricId = "metricId";
	internal const string PayloadMetricName = "metricName";
	internal const string PayloadValue = "value";
	internal const string PayloadThreshold = "threshold";
	internal const string PayloadDirection = "direction";
	internal const string PayloadUnit = "unit";
	internal const string PayloadWindow = "window";
	internal const string PayloadLimitReached = "limitReached";
	internal const string PayloadResetsAt = "resetsAt";
	internal const string PayloadPreviousResetsAt = "previousResetsAt";
	internal const string PayloadExpiresAt = "expiresAt";
	internal const string PayloadDaysLeft = "daysLeft";
	internal const string PayloadCategory = "category";
	internal const string PayloadDetail = "detail";
	internal const string PayloadIndicator = "indicator";
	internal const string PayloadDescription = "description";
	internal const string PayloadMinutes = "minutes";
	internal const string PayloadFetchedAt = "fetchedAt";
	internal const string PayloadAt = "at";

	internal static IReadOnlyList<EventDefinition> Definitions { get; } =
	[
		Threshold(),
		QuotaReached(),
		LimitReset(),
		CreditExpiry(),
		AuthFailure(),
		StaleData(),
		ProviderStatus()
	];

	private static EventDefinition Threshold() => new()
	{
		Id = ThresholdId,
		Name = Strings.Events.Threshold.Name(),
		Description = Strings.Events.Threshold.Description(),
		Category = Strings.Events.Category(),
		DeliveryKind = EventDeliveryKind.Push,
		ConfigurationParameters =
		[
			ConnectionChoice(allowAny: false),
			MetricChoice(),
			ActionParameter.Choice(
				DirectionParameter,
				[
					new ActionParameterOption { Value = DirectionAbove, Label = Strings.Events.Threshold.Above() },
					new ActionParameterOption { Value = DirectionBelow, Label = Strings.Events.Threshold.Below() }
				],
				label: Strings.Events.Threshold.DirectionLabel(),
				description: Strings.Events.Threshold.DirectionDescription(),
				defaultValue: DirectionAbove,
				required: true),
			ActionParameter.Number(
				ThresholdParameter,
				label: Strings.Events.Threshold.ThresholdLabel(),
				description: Strings.Events.Threshold.ThresholdDescription(),
				step: 1,
				defaultValue: 80,
				required: true),
			ActionParameter.Number(
				DwellParameter,
				label: Strings.Events.DwellLabel(),
				description: Strings.Events.DwellDescription(),
				min: 0,
				max: 86400,
				step: 1,
				defaultValue: 0),
			ActionParameter.Number(
				HysteresisParameter,
				label: Strings.Events.HysteresisLabel(),
				description: Strings.Events.HysteresisDescription(),
				min: 0,
				step: 1,
				defaultValue: 0),
			NotifyToggle()
		],
		PayloadParameters =
		[
			ActionParameter.Text(ConnectionParameter, Strings.Events.Payload.Connection.Label(), Strings.Events.Payload.Connection.Description()),
			ActionParameter.Text(MetricParameter, Strings.Events.Payload.Metric.Label(), Strings.Events.Payload.Metric.Description()),
			ActionParameter.Text(PayloadConnectionId, Strings.Events.Payload.ConnectionId.Label(), Strings.Events.Payload.ConnectionId.Description()),
			ActionParameter.Text(PayloadConnectionName, Strings.Events.Payload.ConnectionName.Label(), Strings.Events.Payload.ConnectionName.Description()),
			ActionParameter.Text(PayloadProviderId, Strings.Events.Payload.ProviderId.Label(), Strings.Events.Payload.ProviderId.Description()),
			ActionParameter.Text(PayloadMetricId, Strings.Events.Payload.MetricId.Label(), Strings.Events.Payload.MetricId.Description()),
			ActionParameter.Text(PayloadMetricName, Strings.Events.Payload.MetricName.Label(), Strings.Events.Payload.MetricName.Description()),
			ActionParameter.Number(PayloadValue, Strings.Events.Payload.Value.Label(), Strings.Events.Payload.Value.Description()),
			ActionParameter.Number(ThresholdParameter, Strings.Events.Payload.Threshold.Label(), Strings.Events.Payload.Threshold.Description()),
			ActionParameter.Text(PayloadDirection, Strings.Events.Payload.Direction.Label(), Strings.Events.Payload.Direction.Description()),
			ActionParameter.Text(PayloadUnit, Strings.Events.Payload.Unit.Label(), Strings.Events.Payload.Unit.Description()),
			ActionParameter.Text(PayloadAt, Strings.Events.Payload.At.Label(), Strings.Events.Payload.At.Description())
		]
	};

	private static EventDefinition QuotaReached() => new()
	{
		Id = QuotaReachedId,
		Name = Strings.Events.QuotaReached.Name(),
		Description = Strings.Events.QuotaReached.Description(),
		Category = Strings.Events.Category(),
		DeliveryKind = EventDeliveryKind.Push,
		ConfigurationParameters =
		[
			ConnectionChoice(allowAny: false),
			MetricChoice(),
			NotifyToggle()
		],
		PayloadParameters =
		[
			.. CommonPayload(),
			ActionParameter.Toggle(PayloadLimitReached, Strings.Events.Payload.LimitReached.Label(), Strings.Events.Payload.LimitReached.Description()),
			ActionParameter.Text(PayloadResetsAt, Strings.Events.Payload.ResetsAt.Label(), Strings.Events.Payload.ResetsAt.Description())
		]
	};

	private static EventDefinition LimitReset() => new()
	{
		Id = LimitResetId,
		Name = Strings.Events.LimitReset.Name(),
		Description = Strings.Events.LimitReset.Description(),
		Category = Strings.Events.Category(),
		DeliveryKind = EventDeliveryKind.Push,
		ConfigurationParameters =
		[
			ConnectionChoice(allowAny: false),
			MetricChoice(),
			NotifyToggle()
		],
		PayloadParameters =
		[
			.. CommonPayload(),
			ActionParameter.Text(PayloadResetsAt, Strings.Events.Payload.ResetsAt.Label(), Strings.Events.Payload.ResetsAt.Description()),
			ActionParameter.Text(PayloadPreviousResetsAt, Strings.Events.Payload.PreviousResetsAt.Label(), Strings.Events.Payload.PreviousResetsAt.Description())
		]
	};

	private static EventDefinition CreditExpiry() => new()
	{
		Id = CreditExpiryId,
		Name = Strings.Events.CreditExpiry.Name(),
		Description = Strings.Events.CreditExpiry.Description(),
		Category = Strings.Events.Category(),
		DeliveryKind = EventDeliveryKind.Push,
		ConfigurationParameters =
		[
			ConnectionChoice(allowAny: false),
			MetricChoice(),
			ActionParameter.Number(
				WithinDaysParameter,
				label: Strings.Events.CreditExpiry.WithinDaysLabel(),
				description: Strings.Events.CreditExpiry.WithinDaysDescription(),
				min: 0,
				max: 365,
				step: 1,
				defaultValue: 7,
				required: true),
			NotifyToggle()
		],
		PayloadParameters =
		[
			.. CommonPayload(),
			ActionParameter.Text(PayloadExpiresAt, Strings.Events.Payload.ExpiresAt.Label(), Strings.Events.Payload.ExpiresAt.Description()),
			ActionParameter.Number(PayloadDaysLeft, Strings.Events.Payload.DaysLeft.Label(), Strings.Events.Payload.DaysLeft.Description())
		]
	};

	private static EventDefinition AuthFailure() => new()
	{
		Id = AuthFailureId,
		Name = Strings.Events.AuthFailure.Name(),
		Description = Strings.Events.AuthFailure.Description(),
		Category = Strings.Events.Category(),
		DeliveryKind = EventDeliveryKind.Push,
		ConfigurationParameters =
		[
			ConnectionChoice(allowAny: true),
			NotifyToggle()
		],
		PayloadParameters =
		[
			ActionParameter.Text(ConnectionParameter, Strings.Events.Payload.Connection.Label(), Strings.Events.Payload.Connection.Description()),
			ActionParameter.Text(PayloadConnectionId, Strings.Events.Payload.ConnectionId.Label(), Strings.Events.Payload.ConnectionId.Description()),
			ActionParameter.Text(PayloadConnectionName, Strings.Events.Payload.ConnectionName.Label(), Strings.Events.Payload.ConnectionName.Description()),
			ActionParameter.Text(PayloadProviderId, Strings.Events.Payload.ProviderId.Label(), Strings.Events.Payload.ProviderId.Description()),
			ActionParameter.Text(PayloadCategory, Strings.Events.Payload.Category.Label(), Strings.Events.Payload.Category.Description()),
			ActionParameter.Text(PayloadDetail, Strings.Events.Payload.Detail.Label(), Strings.Events.Payload.Detail.Description())
		]
	};

	private static EventDefinition StaleData() => new()
	{
		Id = StaleDataId,
		Name = Strings.Events.StaleData.Name(),
		Description = Strings.Events.StaleData.Description(),
		Category = Strings.Events.Category(),
		DeliveryKind = EventDeliveryKind.Push,
		ConfigurationParameters =
		[
			ConnectionChoice(allowAny: true),
			ActionParameter.Number(
				AfterMinutesParameter,
				label: Strings.Events.StaleData.AfterMinutesLabel(),
				description: Strings.Events.StaleData.AfterMinutesDescription(),
				min: 1,
				max: 10080,
				step: 1,
				defaultValue: 30,
				required: true),
			NotifyToggle()
		],
		PayloadParameters =
		[
			ActionParameter.Text(ConnectionParameter, Strings.Events.Payload.Connection.Label(), Strings.Events.Payload.Connection.Description()),
			ActionParameter.Text(PayloadConnectionId, Strings.Events.Payload.ConnectionId.Label(), Strings.Events.Payload.ConnectionId.Description()),
			ActionParameter.Text(PayloadConnectionName, Strings.Events.Payload.ConnectionName.Label(), Strings.Events.Payload.ConnectionName.Description()),
			ActionParameter.Text(PayloadFetchedAt, Strings.Events.Payload.FetchedAt.Label(), Strings.Events.Payload.FetchedAt.Description()),
			ActionParameter.Number(PayloadMinutes, Strings.Events.Payload.Minutes.Label(), Strings.Events.Payload.Minutes.Description())
		]
	};

	private static EventDefinition ProviderStatus() => new()
	{
		Id = ProviderStatusId,
		Name = Strings.Events.ProviderStatus.Name(),
		Description = Strings.Events.ProviderStatus.Description(),
		Category = Strings.Events.Category(),
		DeliveryKind = EventDeliveryKind.Push,
		ConfigurationParameters =
		[
			ConnectionChoice(allowAny: true),
			NotifyToggle()
		],
		PayloadParameters =
		[
			ActionParameter.Text(ConnectionParameter, Strings.Events.Payload.Connection.Label(), Strings.Events.Payload.Connection.Description()),
			ActionParameter.Text(PayloadConnectionId, Strings.Events.Payload.ConnectionId.Label(), Strings.Events.Payload.ConnectionId.Description()),
			ActionParameter.Text(PayloadConnectionName, Strings.Events.Payload.ConnectionName.Label(), Strings.Events.Payload.ConnectionName.Description()),
			ActionParameter.Text(PayloadIndicator, Strings.Events.Payload.Indicator.Label(), Strings.Events.Payload.Indicator.Description()),
			ActionParameter.Text(PayloadDescription, Strings.Events.Payload.StatusDescription.Label(), Strings.Events.Payload.StatusDescription.Description())
		]
	};

	private static IEnumerable<ActionParameter> CommonPayload()
	{
		yield return ActionParameter.Text(ConnectionParameter, Strings.Events.Payload.Connection.Label(), Strings.Events.Payload.Connection.Description());
		yield return ActionParameter.Text(MetricParameter, Strings.Events.Payload.Metric.Label(), Strings.Events.Payload.Metric.Description());
		yield return ActionParameter.Text(PayloadConnectionId, Strings.Events.Payload.ConnectionId.Label(), Strings.Events.Payload.ConnectionId.Description());
		yield return ActionParameter.Text(PayloadConnectionName, Strings.Events.Payload.ConnectionName.Label(), Strings.Events.Payload.ConnectionName.Description());
		yield return ActionParameter.Text(PayloadProviderId, Strings.Events.Payload.ProviderId.Label(), Strings.Events.Payload.ProviderId.Description());
		yield return ActionParameter.Text(PayloadMetricId, Strings.Events.Payload.MetricId.Label(), Strings.Events.Payload.MetricId.Description());
		yield return ActionParameter.Text(PayloadMetricName, Strings.Events.Payload.MetricName.Label(), Strings.Events.Payload.MetricName.Description());
		yield return ActionParameter.Number(PayloadValue, Strings.Events.Payload.Value.Label(), Strings.Events.Payload.Value.Description());
		yield return ActionParameter.Text(PayloadUnit, Strings.Events.Payload.Unit.Label(), Strings.Events.Payload.Unit.Description());
		yield return ActionParameter.Text(PayloadWindow, Strings.Events.Payload.Window.Label(), Strings.Events.Payload.Window.Description());
		yield return ActionParameter.Text(PayloadAt, Strings.Events.Payload.At.Label(), Strings.Events.Payload.At.Description());
	}

	private static ActionParameter ConnectionChoice(bool allowAny)
	{
		return ActionParameter.DynamicChoice(
				ConnectionParameter,
				label: Strings.Events.Connection.Label(),
				description: allowAny ? Strings.Events.Connection.DescriptionAny() : Strings.Events.Connection.Description(),
				optionsSourceId: ConnectionsSource,
				placeholder: Strings.Events.Connection.Placeholder(),
				required: true)
			.AsSearchable();
	}

	private static ActionParameter MetricChoice()
	{
		return ActionParameter.DynamicChoice(
				MetricParameter,
				label: Strings.Events.Metric.Label(),
				description: Strings.Events.Metric.Description(),
				optionsSourceId: MetricsSource,
				placeholder: Strings.Events.Metric.Placeholder(),
				required: true)
			.AsSearchable();
	}

	private static ActionParameter NotifyToggle()
	{
		return ActionParameter.Toggle(
			NotifyParameter,
			Strings.Events.Notify.Label(),
			Strings.Events.Notify.Description(),
			defaultValue: false);
	}
}
