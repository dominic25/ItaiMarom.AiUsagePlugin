using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Pages;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.Ui;

namespace ItaiMarom.AiUsagePlugin.Actions;

/// <summary>Opens the hub as a full-screen modal from a button.</summary>
internal sealed class OpenHubAction : IActionDefinition
{
	public const string ActionId = "show-hub";

	public string Id => ActionId;

	public LocalizedText Name => Strings.Actions.ShowHub.Name();

	public LocalizedText Description => Strings.Actions.ShowHub.Description();

	public IReadOnlyList<ActionParameter> Parameters => [];

	public MacroDeckPlatform Platforms => MacroDeckPlatform.All;

	public IActionExecutor CreateExecutor() => new Executor();

	private sealed class Executor : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			if (context.Ui is null || string.IsNullOrEmpty(context.OriginClientId))
			{
				return ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Actions.ShowHub.NoClient());
			}

			var opened = await context.Ui.ShowModalAsync(
				context.OriginClientId,
				new ModalDefinition { ViewId = ModalViewIds.Hub, Title = Strings.Page.Title() },
				context.CancellationToken).ConfigureAwait(false);

			return opened
				? ActionResult.Success()
				: ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Page.OpenFailed());
		}
	}
}

/// <summary>Opens the quick links window for one connection: console, usage dashboard, API keys, status page and custom URLs.</summary>
internal sealed class OpenQuickLinkAction(UsageService usage, ProviderRegistry providers) : IActionDefinition, IDynamicOptionsActionDefinition
{
	public const string ActionId = "open-quick-link";
	public const string ConnectionParameter = "connection";
	public const string LinkParameter = "link";

	private static readonly IReadOnlyList<ActionParameter> _parameters =
	[
		ActionParameter.DynamicChoice(
			ConnectionParameter,
			label: Strings.Actions.OpenLink.ConnectionLabel(),
			description: Strings.Actions.OpenLink.ConnectionDescription(),
			optionsSourceId: "connections",
			required: true).AsSearchable(),
		ActionParameter.DynamicChoice(
			LinkParameter,
			label: Strings.Actions.OpenLink.LinkLabel(),
			description: Strings.Actions.OpenLink.LinkDescription(),
			optionsSourceId: "links",
			required: true)
	];

	public string Id => ActionId;

	public LocalizedText Name => Strings.Actions.OpenLink.Name();

	public LocalizedText Description => Strings.Actions.OpenLink.Description();

	public IReadOnlyList<ActionParameter> Parameters => _parameters;

	public MacroDeckPlatform Platforms => MacroDeckPlatform.All;

	public IActionExecutor CreateExecutor() => new Executor(usage);

	public Task<DynamicOptionsResult> GetDynamicOptionsAsync(DynamicOptionsContext context, CancellationToken cancellationToken)
	{
		if (context.ParameterName == ConnectionParameter)
		{
			return Task.FromResult(OptionHelpers.ConnectionOptions(usage, context.ParameterName, ConnectionParameter, context.Filter));
		}

		if (context.ParameterName != LinkParameter)
		{
			return Task.FromResult(new DynamicOptionsResult { Options = [] });
		}

		var connectionId = context.CurrentParameters.TryGetValue(ConnectionParameter, out var raw) ? raw as string : null;
		var connection = Guid.TryParse(connectionId, out var id) ? usage.Connections.FirstOrDefault(item => item.Id == id) : null;
		if (connection is null)
		{
			return Task.FromResult(new DynamicOptionsResult
			{
				Options = [],
				Error = Strings.Actions.OpenLink.ChooseConnectionFirst()
			});
		}

		var filter = context.Filter?.Trim();
		var options = QuickLinks.For(connection, providers.FindDescriptor(connection.ProviderId))
			.Where(link => string.IsNullOrEmpty(filter) || link.Label.Contains(filter, StringComparison.OrdinalIgnoreCase))
			.Select(link => new ActionParameterOption { Value = link.Key, Label = LocalizedText.FromLiteral(link.Label) })
			.ToList();

		return Task.FromResult(new DynamicOptionsResult
		{
			Options = options,
			Error = options.Count == 0 ? Strings.Actions.OpenLink.NoLinks() : null
		});
	}

	private sealed class Executor(UsageService usage) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			if (context.Ui is null || string.IsNullOrEmpty(context.OriginClientId))
			{
				return ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Actions.ShowHub.NoClient());
			}

			var connectionId = context.Parameters.TryGetValue(ConnectionParameter, out var raw) ? raw as string : null;
			var connection = Guid.TryParse(connectionId, out var id) ? usage.Connections.FirstOrDefault(item => item.Id == id) : null;
			if (connection is null)
			{
				return ActionResult.Failed(ActionErrorCodes.NotConfigured, Strings.Actions.OpenLink.ConnectionMissing());
			}

			var opened = await context.Ui.ShowModalAsync(
				context.OriginClientId,
				new ModalDefinition
				{
					ViewId = ModalViewIds.QuickLinks,
					Title = Strings.Page.LinksHeading(),
					Data = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
					{
						[QuickLinksView.ConnectionKey] = JsonSerializer.SerializeToElement(connection.Id.ToString("D"))
					}
				},
				context.CancellationToken).ConfigureAwait(false);

			return opened
				? ActionResult.Success()
				: ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Page.OpenFailed());
		}
	}
}

/// <summary>Opens the recorded-history export window with the JSON ready to copy.</summary>
internal sealed class ExportHistoryAction : IActionDefinition, IDynamicOptionsActionDefinition
{
	public const string ActionId = "export-history";
	public const string ConnectionParameter = "connection";

	private static readonly IReadOnlyList<ActionParameter> _parameters =
	[
		ActionParameter.DynamicChoice(
			ConnectionParameter,
			label: Strings.Actions.Refresh.ConnectionLabel(),
			description: Strings.Actions.Export.ConnectionDescription(),
			placeholder: Strings.Actions.Refresh.AllConnections(),
			required: false)
	];

	private readonly UsageService _usage;
	private readonly HistoryStore _history;
	private readonly TimeProvider _time;

	public ExportHistoryAction(UsageService usage, HistoryStore history, TimeProvider time)
	{
		_usage = usage;
		_history = history;
		_time = time;
	}

	public string Id => ActionId;

	public LocalizedText Name => Strings.Actions.Export.Name();

	public LocalizedText Description => Strings.Actions.Export.Description();

	public IReadOnlyList<ActionParameter> Parameters => _parameters;

	public MacroDeckPlatform Platforms => MacroDeckPlatform.All;

	public IActionExecutor CreateExecutor() => new Executor(this);

	public Task<DynamicOptionsResult> GetDynamicOptionsAsync(DynamicOptionsContext context, CancellationToken cancellationToken)
	{
		return Task.FromResult(OptionHelpers.ConnectionOptions(_usage, context.ParameterName, ConnectionParameter, context.Filter));
	}

	private sealed class Executor(ExportHistoryAction action) : IActionExecutor
	{
		public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
		{
			if (context.Ui is null || string.IsNullOrEmpty(context.OriginClientId))
			{
				return ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Actions.ShowHub.NoClient());
			}

			Guid? connectionId = null;
			if (context.Parameters.TryGetValue(ConnectionParameter, out var raw) &&
				raw is string text && !string.IsNullOrWhiteSpace(text))
			{
				if (!Guid.TryParse(text, out var parsed) || action._usage.Connections.All(connection => connection.Id != parsed))
				{
					return ActionResult.Failed(ActionErrorCodes.NotConfigured, Strings.Actions.Refresh.ConnectionMissing());
				}

				connectionId = parsed;
			}

			var connections = action._usage.Connections;
			var targets = connections
				.Where(connection => connectionId is null || connection.Id == connectionId)
				.ToList();
			var hasSamples = targets.Any(connection =>
				action._history.Get(connection.Id) is { } history && history.Metrics.Any(metric => metric.Samples.Count > 0));
			if (!hasSamples)
			{
				return ActionResult.Failed(ActionErrorCodes.NotFound, Strings.Actions.Export.Empty());
			}

			var json = action._history.ExportJson(connections, connectionId, action._time.GetUtcNow());
			var title = connectionId is { } id
				? connections.First(connection => connection.Id == id).Name
				: LocalizedTexts.Resolve(Strings.Actions.Refresh.AllConnections());

			var opened = await context.Ui.ShowModalAsync(
				context.OriginClientId,
				new ModalDefinition
				{
					ViewId = ModalViewIds.Export,
					Title = Strings.Page.ExportTitle(),
					Data = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
					{
						[ExportViews.JsonKey] = JsonSerializer.SerializeToElement(json),
						[ExportViews.NameKey] = JsonSerializer.SerializeToElement(title)
					}
				},
				context.CancellationToken).ConfigureAwait(false);

			return opened
				? ActionResult.Success()
				: ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Page.OpenFailed());
		}
	}
}
