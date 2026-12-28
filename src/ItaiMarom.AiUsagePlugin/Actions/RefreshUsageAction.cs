using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;

namespace ItaiMarom.AiUsagePlugin.Actions;

/// <summary>
/// Refreshes usage now. It is the default short-press action of every widget: all connections, or one
/// chosen connection. The central service coalesces the fetch with any in-flight poll and throttles
/// repeated presses, so a deck cannot cause a request storm.
/// </summary>
internal sealed class RefreshUsageAction(UsageService usage) : IActionDefinition, IDynamicOptionsActionDefinition
{
	public const string ActionId = "refresh-usage";
	public const string ConnectionParameter = "connection";

	private static readonly IReadOnlyList<ActionParameter> _parameters =
	[
		ActionParameter.DynamicChoice(
			ConnectionParameter,
			label: Strings.Actions.Refresh.ConnectionLabel(),
			description: Strings.Actions.Refresh.ConnectionDescription(),
			placeholder: Strings.Actions.Refresh.AllConnections(),
			required: false)
	];

	public string Id => ActionId;

	public LocalizedText Name => Strings.Actions.Refresh.Name();

	public LocalizedText Description => Strings.Actions.Refresh.Description();

	public IReadOnlyList<ActionParameter> Parameters => _parameters;

	public MacroDeckPlatform Platforms => MacroDeckPlatform.All;

	public IActionExecutor CreateExecutor() => new Executor(usage);

	public Task<DynamicOptionsResult> GetDynamicOptionsAsync(DynamicOptionsContext context, CancellationToken cancellationToken)
	{
		return Task.FromResult(OptionHelpers.ConnectionOptions(usage, context.ParameterName, ConnectionParameter, context.Filter));
	}

	private sealed class Executor(UsageService usage) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			Guid? connectionId = null;
			if (context.Parameters.TryGetValue(ConnectionParameter, out var raw) &&
				raw is string text && !string.IsNullOrWhiteSpace(text))
			{
				if (!Guid.TryParse(text, out var parsed) || usage.Connections.All(connection => connection.Id != parsed))
				{
					return ActionResult.Failed(ActionErrorCodes.NotConfigured, Strings.Actions.Refresh.ConnectionMissing());
				}

				connectionId = parsed;
			}

			var result = await usage.RefreshAsync(connectionId, force: false, context.CancellationToken).ConfigureAwait(false);
			if (result.Refreshed == 0 && result.Failed > 0)
			{
				return ActionResult.Failed(ActionErrorCodes.ProviderError, Strings.Actions.Refresh.Failed());
			}

			return ActionResult.Success();
		}
	}
}

internal static class OptionHelpers
{
	public static DynamicOptionsResult ConnectionOptions(
		UsageService usage,
		string parameterName,
		string expectedParameter,
		string? filter,
		bool includeAny = false,
		string? anyValue = null,
		LocalizedText? anyLabel = null)
	{
		if (parameterName != expectedParameter)
		{
			return new DynamicOptionsResult { Options = [] };
		}

		var options = new List<ActionParameterOption>();
		if (includeAny && anyValue is not null)
		{
			options.Add(new ActionParameterOption { Value = anyValue, Label = anyLabel ?? LocalizedText.FromLiteral(anyValue) });
		}

		options.AddRange(usage.Connections
			.OrderBy(connection => connection.Name, StringComparer.OrdinalIgnoreCase)
			.Where(connection => string.IsNullOrWhiteSpace(filter) || connection.Name.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase))
			.Select(connection => new ActionParameterOption
			{
				Value = connection.Id.ToString("D"),
				Label = LocalizedText.FromLiteral(connection.Name)
			}));

		return new DynamicOptionsResult { Options = options, CacheSeconds = 5 };
	}
}
