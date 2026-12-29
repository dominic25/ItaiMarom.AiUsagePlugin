using System.Globalization;
using System.Text;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Sdk.Variables;

namespace ItaiMarom.AiUsagePlugin.Variables;

/// <summary>
/// Serves usage as Macro Deck variables. Every configured connection exposes eager variables for its
/// documented metrics (a number, a text form and a connection status variable), so they can be picked
/// directly in any Macro Deck widget; the catalog additionally reaches metrics that only appear in a live
/// response. Catalog resource ids stay stable (<c>connectionGuid/metricId</c>, <c>.../text</c> and
/// <c>connectionGuid/status</c>) so bindings survive restarts and renames, while eager variables use
/// kebab-case declared ids and canonical names. A bound metric reads Unavailable while its snapshot is
/// missing, stale or in error; no value is invented from an old fetch.
/// </summary>
internal sealed class UsageVariableProvider
{
	public const int MaxPageSize = 200;

	private const int MaxNameLength = 60;

	private const int MaxEagerIdLength = 64;

	private const string EagerPrefix = "ai-usage-";

	private readonly UsageService _usage;
	private readonly SnapshotStore _snapshots;
	private readonly ProviderRegistry _providers;
	private readonly TimeProvider _time;
	private readonly object _planGate = new();
	private IReadOnlyList<ProviderConnection> _planConnections = [];
	private Plan? _plan;

	public UsageVariableProvider(UsageService usage, SnapshotStore snapshots, ProviderRegistry providers, TimeProvider? time = null)
	{
		_usage = usage;
		_snapshots = snapshots;
		_providers = providers;
		_time = time ?? TimeProvider.System;
	}

	/// <summary>
	/// Eager variables registered for the current configuration, bounded by
	/// <see cref="VariableLimits.MaxEagerVariablesPerProvider" />. Metrics beyond the cap stay reachable
	/// through the catalog.
	/// </summary>
	public IReadOnlyList<VariableDefinition> Variables => GetPlan().Eager;

	/// <summary>
	/// Template declarations shown for an integration that has no connection yet. Real declarations are
	/// per connection and replace these placeholders once the configuration is loaded.
	/// </summary>
	public static IReadOnlyList<VariableDefinition> DeclaredVariables =>
	[
		VariableDefinition.Eager(
			$"ai_usage_{VariableNameTemplate.Placeholder("connection")}_{VariableNameTemplate.Placeholder("metric")}",
			VariableType.Numeric) with
		{
			DisplayName = LocalizedTexts.Resolve(Strings.Variables.Placeholder.Metric(
				LocalizedText.FromLiteral(VariableNameTemplate.Placeholder("connection")),
				LocalizedText.FromLiteral(VariableNameTemplate.Placeholder("metric")))),
			Description = Strings.Variables.MetricDescription()
		},
		VariableDefinition.Eager(
			$"ai_usage_{VariableNameTemplate.Placeholder("connection")}_{VariableNameTemplate.Placeholder("metric")}_text",
			VariableType.Text) with
		{
			DisplayName = LocalizedTexts.Resolve(Strings.Variables.Placeholder.MetricText(
				LocalizedText.FromLiteral(VariableNameTemplate.Placeholder("connection")),
				LocalizedText.FromLiteral(VariableNameTemplate.Placeholder("metric")))),
			Description = Strings.Variables.MetricTextDescription()
		},
		VariableDefinition.Eager(
			$"ai_usage_{VariableNameTemplate.Placeholder("connection")}_{VariableNameTemplate.Placeholder("metric")}_reset",
			VariableType.Text) with
		{
			DisplayName = LocalizedTexts.Resolve(Strings.Variables.Placeholder.MetricReset(
				LocalizedText.FromLiteral(VariableNameTemplate.Placeholder("connection")),
				LocalizedText.FromLiteral(VariableNameTemplate.Placeholder("metric")))),
			Description = Strings.Variables.ResetDescription()
		},
		VariableDefinition.Eager(
			$"ai_usage_{VariableNameTemplate.Placeholder("connection")}_status",
			VariableType.Text) with
		{
			DisplayName = LocalizedTexts.Resolve(Strings.Variables.Placeholder.Status(
				LocalizedText.FromLiteral(VariableNameTemplate.Placeholder("connection")))),
			Description = Strings.Variables.StatusDescription()
		}
	];

	public static bool VariablesDependOnConfiguration => true;

	public static bool SupportsCatalog => true;

	public static bool SupportsSearch => true;

	public static string CatalogName => LocalizedTexts.Resolve(Strings.Variables.CatalogName());

	public ValueTask<VariableReading> ReadAsync(string localId, CancellationToken cancellationToken)
	{
		var plan = GetPlan();
		if ((plan.ByEagerId.TryGetValue(localId, out var descriptor) || plan.ByResourceId.TryGetValue(localId, out descriptor)) &&
			descriptor is not null)
		{
			return new ValueTask<VariableReading>(ReadCore(descriptor.ConnectionId, descriptor.Suffix));
		}

		if (!TryParse(localId, out var connectionId, out var suffix))
		{
			return new ValueTask<VariableReading>(VariableReading.Unavailable);
		}

		return new ValueTask<VariableReading>(ReadCore(connectionId, suffix));
	}

	public ValueTask<VariableDefinition?> ResolveAsync(string localId, CancellationToken cancellationToken)
	{
		var plan = GetPlan();
		if (plan.ByResourceId.TryGetValue(localId, out var descriptor))
		{
			return ValueTask.FromResult<VariableDefinition?>(descriptor.CatalogDefinition);
		}

		if (plan.ByEagerId.TryGetValue(localId, out var eager))
		{
			return ValueTask.FromResult<VariableDefinition?>(eager.EagerDefinition);
		}

		if (!TryParse(localId, out var connectionId, out var suffix))
		{
			return ValueTask.FromResult<VariableDefinition?>(null);
		}

		var connection = _usage.Connections.FirstOrDefault(item => item.Id == connectionId);
		return ValueTask.FromResult<VariableDefinition?>(BuildFallbackDefinition(localId, connectionId, connection, suffix, plan));
	}

	public ValueTask<VariableCatalogPage> DiscoverAsync(VariableCatalogQuery query, CancellationToken cancellationToken)
	{
		var plan = GetPlan();
		var connectionIds = _usage.Connections.Select(connection => connection.Id).ToHashSet();
		if (!string.IsNullOrEmpty(query.ParentId) && TryParse(query.ParentId, out _, out var parentSuffix) && parentSuffix.Length > 0)
		{
			// A metric leaf is not a container.
			return new ValueTask<VariableCatalogPage>(VariableCatalogPage.Empty);
		}

		if (!string.IsNullOrWhiteSpace(query.Search))
		{
			var matches = new List<VariableDescriptor>();
			foreach (var connection in _usage.Connections)
			{
				foreach (var item in ItemsOf(connection, plan))
				{
					if (Matches(connection, item, query.Search))
					{
						matches.Add(item);
					}
				}
			}

			return new ValueTask<VariableCatalogPage>(Page([.. matches.Select(item => item.CatalogDefinition)], query.PageSize, ParseOffset(query.ContinuationToken)));
		}

		if (TryParse(query.ParentId ?? string.Empty, out var containerId, out var containerSuffix) && containerSuffix.Length == 0)
		{
			var connection = _usage.Connections.FirstOrDefault(item => item.Id == containerId);
			if (connection is null || !connectionIds.Contains(connection.Id))
			{
				return new ValueTask<VariableCatalogPage>(VariableCatalogPage.Empty);
			}

			var items = ItemsOf(connection, plan).Select(item => item.CatalogDefinition).ToList();
			return new ValueTask<VariableCatalogPage>(Page(items, query.PageSize, ParseOffset(query.ContinuationToken)));
		}

		var containers = _usage.Connections
			.Select(connection => ContainerDefinition(connection.Id, connection, _snapshots.Get(connection.Id)))
			.ToList();
		return new ValueTask<VariableCatalogPage>(Page(containers, query.PageSize, ParseOffset(query.ContinuationToken)));
	}

	private VariableReading ReadCore(Guid connectionId, string suffix)
	{
		var snapshot = _snapshots.Get(connectionId);
		if (snapshot is null)
		{
			return VariableReading.Unavailable;
		}

		if (suffix == "status")
		{
			return VariableReading.Of(StatusText(snapshot));
		}

		if (suffix.Length == 0 || snapshot.Status != ConnectionStatus.Ok)
		{
			return VariableReading.Unavailable;
		}

		var isReset = suffix.EndsWith("/reset", StringComparison.Ordinal);
		var isText = !isReset && suffix.EndsWith("/text", StringComparison.Ordinal);
		var metricId = isReset ? suffix[..^"/reset".Length] : isText ? suffix[..^"/text".Length] : suffix;
		if (snapshot.FindMetric(metricId) is not { } metric)
		{
			return VariableReading.Unavailable;
		}

		if (isReset)
		{
			return metric.ResetsAt is { } resetsAt
				? VariableReading.Of(UsageText.Countdown(resetsAt, _time.GetUtcNow()))
				: VariableReading.Unavailable;
		}

		if (isText)
		{
			return VariableReading.Of(UsageText.ValueText(metric));
		}

		return metric.PrimaryNumber is { } number
			? VariableReading.Of((double)number)
			: VariableReading.Unavailable;
	}

	private Plan GetPlan()
	{
		var connections = _usage.Connections;
		lock (_planGate)
		{
			if (_plan is not null && SameConnections(_planConnections, connections))
			{
				return _plan;
			}

			var plan = BuildPlan(connections);
			_plan = plan;
			_planConnections = connections;
			return plan;
		}
	}

	private static bool SameConnections(IReadOnlyList<ProviderConnection> previous, IReadOnlyList<ProviderConnection> current)
	{
		if (previous.Count != current.Count)
		{
			return false;
		}

		for (var index = 0; index < previous.Count; index++)
		{
			if (!ReferenceEquals(previous[index], current[index]))
			{
				return false;
			}
		}

		return true;
	}

	private Plan BuildPlan(IReadOnlyList<ProviderConnection> connections)
	{
		var names = new NameAllocator();
		var usedEagerIds = new HashSet<string>(StringComparer.Ordinal);
		var byResource = new Dictionary<string, VariableDescriptor>(StringComparer.Ordinal);
		var byEager = new Dictionary<string, VariableDescriptor>(StringComparer.Ordinal);
		var byConnection = new Dictionary<Guid, IReadOnlyList<VariableDescriptor>>();
		var eager = new List<VariableDefinition>();

		foreach (var connection in connections)
		{
			var interval = _usage.IntervalOf(connection);
			var guid = connection.Id.ToString("N");
			var perConnection = new List<VariableDescriptor>();
			var metrics = MetricCatalogue.Known(connection, null);
			var seenMetricIds = new HashSet<string>(StringComparer.Ordinal);

			// Status first: it is the cheapest, most useful variable to keep when the eager cap truncates.
			var statusName = names.Allocate($"ai_usage_{Slug(connection.Name)}_status");
			var statusResourceId = $"{guid}/status";
			var status = new VariableDescriptor(
				connection.Id,
				connection.Name,
				statusResourceId,
				EagerId(guid, "status", string.Empty, usedEagerIds, allowSuffix: false),
				"status",
				string.Empty,
				IsText: false,
				IsStatus: true,
				IsReset: false,
				statusName,
				$"{connection.Name} {LocalizedTexts.Resolve(Strings.Variables.StatusSuffix())}",
				Strings.Variables.StatusDescription(),
				VariableType.Text,
				string.Empty,
				null,
				interval);
			perConnection.Add(status);
			byResource[statusResourceId] = status;

			foreach (var metric in metrics)
			{
				if (!seenMetricIds.Add(metric.Id))
				{
					continue;
				}

				var metricSlug = Slug(metric.Id);
				var numericResourceId = $"{guid}/{metric.Id}";
				var textResourceId = numericResourceId + "/text";
				var unit = !string.IsNullOrEmpty(metric.Unit) ? metric.Unit : string.Empty;
				var semantic = unit == "%" ? VariableSemanticKinds.Percentage : VariableSemanticKinds.None;
				var resetResourceId = numericResourceId + "/reset";
				var numericName = names.Allocate($"ai_usage_{Slug(connection.Name)}_{metricSlug}");
				var textName = names.Allocate($"ai_usage_{Slug(connection.Name)}_{metricSlug}_text");
				var resetName = names.Allocate($"ai_usage_{Slug(connection.Name)}_{metricSlug}_reset");
				var numericEagerId = EagerId(guid, Kebab(metric.Id), string.Empty, usedEagerIds, allowSuffix: true);
				var textEagerId = EagerId(guid, Kebab(metric.Id), "-text", usedEagerIds, allowSuffix: true);
				var resetEagerId = EagerId(guid, Kebab(metric.Id), "-reset", usedEagerIds, allowSuffix: true);
				var textSuffix = LocalizedTexts.Resolve(Strings.Variables.TextSuffix());
				var resetSuffix = LocalizedTexts.Resolve(Strings.Variables.ResetSuffix());

				var numeric = new VariableDescriptor(
					connection.Id,
					connection.Name,
					numericResourceId,
					numericEagerId,
					metric.Id,
					metric.Id,
					IsText: false,
					IsStatus: false,
					IsReset: false,
					numericName,
					$"{connection.Name} {metric.Label}",
					Strings.Variables.MetricDescription(),
					VariableType.Numeric,
					unit,
					semantic,
					interval);
				var text = new VariableDescriptor(
					connection.Id,
					connection.Name,
					textResourceId,
					textEagerId,
					metric.Id + "/text",
					metric.Id,
					IsText: true,
					IsStatus: false,
					IsReset: false,
					textName,
					$"{connection.Name} {metric.Label} ({textSuffix})",
					Strings.Variables.MetricTextDescription(),
					VariableType.Text,
					string.Empty,
					null,
					interval);
				var reset = new VariableDescriptor(
					connection.Id,
					connection.Name,
					resetResourceId,
					resetEagerId,
					metric.Id + "/reset",
					metric.Id,
					IsText: false,
					IsStatus: false,
					IsReset: true,
					resetName,
					$"{connection.Name} {metric.Label} ({resetSuffix})",
					Strings.Variables.ResetDescription(),
					VariableType.Text,
					string.Empty,
					null,
					ResetInterval(interval));

				perConnection.Add(numeric);
				perConnection.Add(text);
				perConnection.Add(reset);
				byResource[numericResourceId] = numeric;
				byResource[textResourceId] = text;
				byResource[resetResourceId] = reset;
			}

			foreach (var descriptor in perConnection)
			{
				if (descriptor.EagerId is not { } eagerId)
				{
					continue;
				}

				if (byEager.TryAdd(eagerId, descriptor))
				{
					if (eager.Count < VariableLimits.MaxEagerVariablesPerProvider)
					{
						eager.Add(descriptor.EagerDefinition);
					}
				}
			}

			byConnection[connection.Id] = perConnection;
		}

		return new Plan(eager, byEager, byResource, byConnection, names);
	}

	/// <summary>
	/// Builds a kebab-case eager id: <c>ai-usage-&lt;guidN&gt;-&lt;slug&gt;[suffix]</c>, always within the
	/// 64-character declared local id bound and unique within the provider.
	/// </summary>
	private static string EagerId(
		string guid,
		string slug,
		string suffix,
		HashSet<string> used,
		bool allowSuffix)
	{
		var prefix = EagerPrefix + guid + "-";
		var baseSlug = slug;
		if (baseSlug.Length == 0)
		{
			baseSlug = "metric";
		}

		var candidate = Compose(prefix, baseSlug, suffix, counter: null);
		if (used.Add(candidate))
		{
			return candidate;
		}

		if (!allowSuffix)
		{
			return candidate;
		}

		for (var counter = 2; ; counter++)
		{
			candidate = Compose(prefix, baseSlug, suffix, counter);
			if (used.Add(candidate))
			{
				return candidate;
			}
		}
	}

	private static string Compose(string prefix, string slug, string suffix, int? counter)
	{
		var tail = (counter is null ? string.Empty : "-" + counter.Value.ToString(CultureInfo.InvariantCulture)) + suffix;
		var room = Math.Max(1, MaxEagerIdLength - prefix.Length - tail.Length);
		var trimmed = slug.Length > room ? slug[..room].TrimEnd('-') : slug;
		if (trimmed.Length == 0)
		{
			trimmed = "m";
		}

		return prefix + trimmed + tail;
	}

	private List<VariableDescriptor> ItemsOf(ProviderConnection connection, Plan plan)
	{
		var snapshot = _snapshots.Get(connection.Id);
		var items = new List<VariableDescriptor>();
		var usedResourceIds = new HashSet<string>(StringComparer.Ordinal);
		if (plan.ByConnection.TryGetValue(connection.Id, out var planned))
		{
			foreach (var descriptor in planned)
			{
				items.Add(descriptor);
				usedResourceIds.Add(descriptor.ResourceId);
			}
		}

		if (snapshot is not { Metrics.Count: > 0 })
		{
			return items;
		}

		// Metrics that only exist in a live response stay reachable through the catalog.
		var interval = _usage.IntervalOf(connection);
		var names = plan.Names.Clone();
		foreach (var metric in snapshot.Metrics)
		{
			var numericId = $"{connection.Id:N}/{metric.Id}";
			if (!usedResourceIds.Add(numericId))
			{
				continue;
			}

			var textId = numericId + "/text";
			usedResourceIds.Add(textId);
			var resetId = numericId + "/reset";
			usedResourceIds.Add(resetId);
			var metricSlug = Slug(metric.Id);
			var unit = !string.IsNullOrEmpty(metric.Unit) ? metric.Unit : string.Empty;
			var semantic = unit == "%" ? VariableSemanticKinds.Percentage : VariableSemanticKinds.None;
			var numericName = names.Allocate($"ai_usage_{Slug(connection.Name)}_{metricSlug}");
			var textName = names.Allocate($"ai_usage_{Slug(connection.Name)}_{metricSlug}_text");
			var resetName = names.Allocate($"ai_usage_{Slug(connection.Name)}_{metricSlug}_reset");
			var textSuffix = LocalizedTexts.Resolve(Strings.Variables.TextSuffix());
			var resetSuffix = LocalizedTexts.Resolve(Strings.Variables.ResetSuffix());
			items.Add(new VariableDescriptor(
				connection.Id,
				connection.Name,
				numericId,
				null,
				metric.Id,
				metric.Id,
				IsText: false,
				IsStatus: false,
				IsReset: false,
				numericName,
				$"{connection.Name} {metric.Label}",
				Strings.Variables.MetricDescription(),
				VariableType.Numeric,
				unit,
				semantic,
				interval));
			items.Add(new VariableDescriptor(
				connection.Id,
				connection.Name,
				textId,
				null,
				metric.Id + "/text",
				metric.Id,
				IsText: true,
				IsStatus: false,
				IsReset: false,
				textName,
				$"{connection.Name} {metric.Label} ({textSuffix})",
				Strings.Variables.MetricTextDescription(),
				VariableType.Text,
				string.Empty,
				null,
				interval));
			items.Add(new VariableDescriptor(
				connection.Id,
				connection.Name,
				resetId,
				null,
				metric.Id + "/reset",
				metric.Id,
				IsText: false,
				IsStatus: false,
				IsReset: true,
				resetName,
				$"{connection.Name} {metric.Label} ({resetSuffix})",
				Strings.Variables.ResetDescription(),
				VariableType.Text,
				string.Empty,
				null,
				ResetInterval(interval)));
		}

		return items;
	}

	private VariableDefinition? BuildFallbackDefinition(
		string localId,
		Guid connectionId,
		ProviderConnection? connection,
		string suffix,
		Plan plan)
	{
		var snapshot = _snapshots.Get(connectionId);
		var interval = connection is null ? TimeSpan.FromMinutes(1) : _usage.IntervalOf(connection);
		var names = plan.Names.Clone();

		if (suffix.Length == 0)
		{
			return ContainerDefinition(connectionId, connection, snapshot);
		}

		if (suffix == "status")
		{
			var name = connection is null
				? $"ai_usage_{connectionId:N}_status"
				: names.Allocate($"ai_usage_{Slug(connection.Name)}_status");
			return VariableDefinition.OnDemand(localId, VariableType.Text) with
			{
				Name = name,
				DisplayName = LocalizedText.FromLiteral(connection is null
					? localId
					: $"{connection.Name} {LocalizedTexts.Resolve(Strings.Variables.StatusSuffix())}"),
				Description = Strings.Variables.StatusDescription(),
				RefreshInterval = interval
			};
		}

		var isReset = suffix.EndsWith("/reset", StringComparison.Ordinal);
		var isText = !isReset && suffix.EndsWith("/text", StringComparison.Ordinal);
		var metricId = isReset ? suffix[..^"/reset".Length] : isText ? suffix[..^"/text".Length] : suffix;
		if (metricId.Length == 0)
		{
			return null;
		}

		var known = connection is not null
			? MetricCatalogue.Known(connection, snapshot).FirstOrDefault(metric => string.Equals(metric.Id, metricId, StringComparison.Ordinal))
			: null;
		var label = known?.Label ?? metricId;
		var unit = known?.Unit ?? string.Empty;
		var baseName = connection is null
			? $"ai_usage_{Slug(metricId)}"
			: names.Allocate($"ai_usage_{Slug(connection.Name)}_{Slug(metricId)}");
		var connectionLabel = connection?.Name ?? connectionId.ToString("N")[..8];

		var definition = VariableDefinition.OnDemand(localId, isText || isReset ? VariableType.Text : VariableType.Numeric) with
		{
			Name = isText
				? names.Allocate(baseName + "_text")
				: isReset ? names.Allocate(baseName + "_reset") : baseName,
			DisplayName = LocalizedText.FromLiteral(isText
				? $"{connectionLabel} {label} ({LocalizedTexts.Resolve(Strings.Variables.TextSuffix())})"
				: isReset
					? $"{connectionLabel} {label} ({LocalizedTexts.Resolve(Strings.Variables.ResetSuffix())})"
					: $"{connectionLabel} {label}"),
			Description = isText
				? Strings.Variables.MetricTextDescription()
				: isReset ? Strings.Variables.ResetDescription() : Strings.Variables.MetricDescription(),
			RefreshInterval = isReset ? ResetInterval(interval) : interval
		};

		if (!isText && !isReset && !string.IsNullOrEmpty(unit))
		{
			definition = definition with
			{
				Unit = unit,
				SemanticKind = unit == "%" ? VariableSemanticKinds.Percentage : VariableSemanticKinds.None
			};
		}

		return definition;
	}

	private VariableDefinition ContainerDefinition(Guid connectionId, ProviderConnection? connection, ConnectionSnapshot? snapshot)
	{
		var name = connection is null ? $"ai_usage_{connectionId:N}" : "ai_usage_" + Slug(connection.Name);
		var providerName = connection is null
			? string.Empty
			: LocalizedTexts.Resolve(_providers.FindDescriptor(connection.ProviderId)?.DisplayName ?? LocalizedText.FromLiteral(connection.ProviderId));
		return VariableDefinition.OnDemand(connectionId.ToString("N"), VariableType.Text) with
		{
			Name = name,
			DisplayName = LocalizedText.FromLiteral((connection?.Name ?? connectionId.ToString("N")[..8]) + " · " + (snapshot is null ? connectionId.ToString("N")[..8] : providerName)),
			Description = Strings.Variables.ConnectionDescription(),
			IsContainer = true,
			IsBindable = false
		};
	}

	private static bool Matches(ProviderConnection connection, VariableDescriptor item, string search)
	{
		return connection.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
			item.ResourceId.Contains(search, StringComparison.OrdinalIgnoreCase) ||
			item.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
			item.MetricId.Contains(search, StringComparison.OrdinalIgnoreCase) ||
			item.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase);
	}

	private static string Slug(string text)
	{
		var builder = new StringBuilder(text.Length);
		foreach (var c in text.ToLowerInvariant())
		{
			if (char.IsLetterOrDigit(c) && c < 128)
			{
				builder.Append(c);
			}
			else if (builder.Length > 0 && builder[^1] != '_')
			{
				builder.Append('_');
			}
		}

		var result = builder.ToString().Trim('_');
		return result.Length == 0 ? "connection" : result;
	}

	private static TimeSpan ResetInterval(TimeSpan interval)
	{
		var minute = TimeSpan.FromMinutes(1);
		return interval < minute ? interval : minute;
	}

	private static string Kebab(string text)
	{
		var builder = new StringBuilder(text.Length);
		foreach (var c in text.ToLowerInvariant())
		{
			if (char.IsLetterOrDigit(c) && c < 128)
			{
				builder.Append(c);
			}
			else if (builder.Length > 0 && builder[^1] != '-')
			{
				builder.Append('-');
			}
		}

		return builder.ToString().Trim('-');
	}

	private string StatusText(ConnectionSnapshot snapshot)
	{
		return snapshot.Status switch
		{
			ConnectionStatus.Ok => LocalizedTexts.Resolve(Strings.Variables.StatusOk()),
			ConnectionStatus.Stale => LocalizedTexts.Resolve(Strings.Variables.StatusStale(LocalizedText.FromLiteral(UsageText.FormatTimestamp(snapshot.FetchedAt ?? snapshot.AttemptedAt ?? _time.GetUtcNow())))),
			ConnectionStatus.Error => LocalizedTexts.Resolve(Strings.Variables.StatusError(LocalizedText.FromLiteral(UsageText.DescribeFailure(snapshot)))),
			_ => LocalizedTexts.Resolve(Strings.Variables.StatusNotFetched())
		};
	}

	/// <summary>
	/// Parses our catalog resource id shapes: a connection GUID in N format with an optional suffix
	/// (<c>/status</c>, <c>/metric</c>, <c>/metric/text</c>). Anything else is not ours.
	/// </summary>
	internal static bool TryParse(string? localId, out Guid connectionId, out string suffix)
	{
		connectionId = Guid.Empty;
		suffix = string.Empty;
		if (string.IsNullOrEmpty(localId))
		{
			return false;
		}

		var slash = localId.IndexOf('/', StringComparison.Ordinal);
		var head = slash < 0 ? localId : localId[..slash];
		suffix = slash < 0 ? string.Empty : localId[(slash + 1)..];
		if (head.Length != 32 || !Guid.TryParseExact(head, "N", out connectionId))
		{
			return false;
		}

		if (suffix.Length == 0)
		{
			return true;
		}

		if (suffix == "status")
		{
			return true;
		}

		var metricId = suffix.EndsWith("/text", StringComparison.Ordinal)
			? suffix[..^"/text".Length]
			: suffix.EndsWith("/reset", StringComparison.Ordinal)
				? suffix[..^"/reset".Length]
				: suffix;
		return metricId.Length is > 0 and <= 80 && !metricId.Contains('/', StringComparison.Ordinal);
	}

	private static VariableCatalogPage Page(List<VariableDefinition> items, int requestedPageSize, int offset)
	{
		var size = requestedPageSize > 0 ? Math.Min(requestedPageSize, MaxPageSize) : MaxPageSize;
		var start = Math.Clamp(offset, 0, items.Count);
		var count = Math.Min(size, items.Count - start);
		var page = new List<VariableDefinition>(count);
		for (var index = start; index < start + count; index++)
		{
			page.Add(items[index]);
		}

		var next = start + count;
		return new VariableCatalogPage
		{
			Items = page,
			ContinuationToken = next < items.Count ? next.ToString(CultureInfo.InvariantCulture) : null
		};
	}

	private static int ParseOffset(string? token)
	{
		return int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset) && offset > 0 ? offset : 0;
	}

	private sealed record Plan(
		IReadOnlyList<VariableDefinition> Eager,
		IReadOnlyDictionary<string, VariableDescriptor> ByEagerId,
		IReadOnlyDictionary<string, VariableDescriptor> ByResourceId,
		IReadOnlyDictionary<Guid, IReadOnlyList<VariableDescriptor>> ByConnection,
		NameAllocator Names);

	private sealed record VariableDescriptor(
		Guid ConnectionId,
		string ConnectionName,
		string ResourceId,
		string? EagerId,
		string Suffix,
		string MetricId,
		bool IsText,
		bool IsStatus,
		bool IsReset,
		string Name,
		string DisplayName,
		MacroDeck.Localization.LocalizedString Description,
		VariableType Type,
		string Unit,
		string? SemanticKind,
		TimeSpan RefreshInterval)
	{
		public string ResolvedId => EagerId ?? ResourceId;

		public VariableDefinition CatalogDefinition
		{
			get
			{
				var definition = VariableDefinition.OnDemand(ResourceId, Type) with
				{
					Name = Name,
					DisplayName = LocalizedText.FromLiteral(DisplayName),
					Description = Description,
					RefreshInterval = RefreshInterval
				};
				if (!IsText && !IsStatus && !IsReset && !string.IsNullOrEmpty(Unit))
				{
					definition = definition with
					{
						Unit = Unit,
						SemanticKind = SemanticKind ?? VariableSemanticKinds.None
					};
				}

				return definition;
			}
		}

		public VariableDefinition EagerDefinition
		{
			get
			{
				var definition = VariableDefinition.Eager(Name, Type, refreshInterval: RefreshInterval) with
				{
					Id = EagerId!,
					DisplayName = LocalizedText.FromLiteral(DisplayName),
					Description = Description,
					RefreshInterval = RefreshInterval,
					Configuration = new VariableConfiguration(ConnectionId.ToString("N"), LocalizedText.FromLiteral(ConnectionName))
				};
				if (!IsText && !IsStatus && !IsReset && !string.IsNullOrEmpty(Unit))
				{
					definition = definition with
					{
						Unit = Unit,
						SemanticKind = SemanticKind ?? VariableSemanticKinds.None
					};
				}

				return definition;
			}
		}
	}

	private sealed class NameAllocator
	{
		private readonly HashSet<string> _used = new(StringComparer.Ordinal);

		public NameAllocator()
		{
		}

		private NameAllocator(HashSet<string> used)
		{
			_used = used;
		}

		public IReadOnlySet<string> UsedNames => _used;

		public NameAllocator Clone()
		{
			return new NameAllocator(new HashSet<string>(_used, StringComparer.Ordinal));
		}

		public string Allocate(string baseName)
		{
			var normalized = Normalize(baseName);
			var candidate = normalized;
			var counter = 2;
			while (!_used.Add(candidate))
			{
				var suffix = "_" + counter.ToString(CultureInfo.InvariantCulture);
				var room = Math.Max(1, MaxNameLength - suffix.Length);
				var trimmed = normalized.Length > room ? normalized[..room].TrimEnd('_') : normalized;
				candidate = trimmed + suffix;
				counter++;
			}

			return candidate;
		}

		private static string Normalize(string name)
		{
			var builder = new StringBuilder(name.Length);
			foreach (var c in name.ToLowerInvariant())
			{
				if (char.IsLetterOrDigit(c) && c < 128)
				{
					builder.Append(c);
				}
				else if (builder.Length > 0 && builder[^1] != '_')
				{
					builder.Append('_');
				}
			}

			var result = builder.ToString().Trim('_');
			if (result.Length == 0)
			{
				result = "ai_usage";
			}
			else if (!char.IsLetter(result[0]))
			{
				result = "ai_usage_" + result;
			}

			return result.Length <= MaxNameLength ? result : result[..MaxNameLength].TrimEnd('_');
		}
	}
}
