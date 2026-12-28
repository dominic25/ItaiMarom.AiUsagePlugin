using System.Globalization;
using System.Text;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Sdk.Variables;

namespace ItaiMarom.AiUsagePlugin.Variables;

/// <summary>
/// Serves usage as Macro Deck variables through the variable catalog. Resource ids are stable
/// (<c>connectionGuid/metricId</c>, <c>.../text</c> and <c>connectionGuid/status</c>) so bindings survive
/// restarts and renames. A bound metric reads Unavailable while its snapshot is missing, stale or in error;
/// no value is invented from an old fetch.
/// </summary>
internal sealed class UsageVariableProvider
{
	public const int MaxPageSize = 200;

	private const int MaxNameLength = 60;

	private readonly UsageService _usage;
	private readonly SnapshotStore _snapshots;
	private readonly ProviderRegistry _providers;

	public UsageVariableProvider(UsageService usage, SnapshotStore snapshots, ProviderRegistry providers)
	{
		_usage = usage;
		_snapshots = snapshots;
		_providers = providers;
	}

	/// <summary>Eager variables stay empty on purpose: everything is reached through the catalog.</summary>
	public static IReadOnlyList<VariableDefinition> DeclaredVariables => [];

	public static bool VariablesDependOnConfiguration => true;

	public static bool SupportsCatalog => true;

	public static bool SupportsSearch => true;

	public static string CatalogName => LocalizedTexts.Resolve(Strings.Variables.CatalogName());

	public ValueTask<VariableReading> ReadAsync(string localId, CancellationToken cancellationToken)
	{
		if (!TryParse(localId, out var connectionId, out var suffix))
		{
			return new ValueTask<VariableReading>(VariableReading.Unavailable);
		}

		var snapshot = _snapshots.Get(connectionId);
		if (snapshot is null)
		{
			return new ValueTask<VariableReading>(VariableReading.Unavailable);
		}

		if (suffix == "status")
		{
			return new ValueTask<VariableReading>(VariableReading.Of(StatusText(snapshot)));
		}

		if (suffix.Length == 0 || snapshot.Status != ConnectionStatus.Ok)
		{
			return new ValueTask<VariableReading>(VariableReading.Unavailable);
		}

		var isText = suffix.EndsWith("/text", StringComparison.Ordinal);
		var metricId = isText ? suffix[..^"/text".Length] : suffix;
		if (snapshot.FindMetric(metricId) is not { } metric)
		{
			return new ValueTask<VariableReading>(VariableReading.Unavailable);
		}

		if (isText)
		{
			return new ValueTask<VariableReading>(VariableReading.Of(UsageText.ValueText(metric)));
		}

		return metric.PrimaryNumber is { } number
			? new ValueTask<VariableReading>(VariableReading.Of((double)number))
			: new ValueTask<VariableReading>(VariableReading.Unavailable);
	}

	public ValueTask<VariableDefinition?> ResolveAsync(string localId, CancellationToken cancellationToken)
	{
		if (!TryParse(localId, out var connectionId, out var suffix))
		{
			return ValueTask.FromResult<VariableDefinition?>(null);
		}

		var connection = _usage.Connections.FirstOrDefault(item => item.Id == connectionId);
		return ValueTask.FromResult<VariableDefinition?>(BuildDefinition(localId, connectionId, connection, suffix));
	}

	private VariableDefinition? BuildDefinition(string localId, Guid connectionId, ProviderConnection? connection, string suffix)
	{
		var snapshot = _snapshots.Get(connectionId);
		var interval = connection is null ? TimeSpan.FromMinutes(1) : _usage.IntervalOf(connection);

		if (suffix.Length == 0)
		{
			return ContainerDefinition(connectionId, connection, snapshot);
		}

		if (suffix == "status")
		{
			var name = connection is null ? $"ai_usage_{connectionId:N}_status" : UniqueName(connection, "status");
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

		var isText = suffix.EndsWith("/text", StringComparison.Ordinal);
		var metricId = isText ? suffix[..^"/text".Length] : suffix;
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
			: UniqueName(connection, metricId);
		var connectionLabel = connection?.Name ?? connectionId.ToString("N")[..8];

		var definition = VariableDefinition.OnDemand(localId, isText ? VariableType.Text : VariableType.Numeric) with
		{
			Name = isText ? baseName + "_text" : baseName,
			DisplayName = LocalizedText.FromLiteral(isText
				? $"{connectionLabel} {label} ({LocalizedTexts.Resolve(Strings.Variables.TextSuffix())})"
				: $"{connectionLabel} {label}"),
			Description = Strings.Variables.MetricDescription(),
			RefreshInterval = interval
		};

		if (!isText && !string.IsNullOrEmpty(unit))
		{
			definition = definition with
			{
				Unit = unit,
				SemanticKind = unit == "%" ? VariableSemanticKinds.Percentage : VariableSemanticKinds.None
			};
		}

		return definition;
	}

	public ValueTask<VariableCatalogPage> DiscoverAsync(VariableCatalogQuery query, CancellationToken cancellationToken)
	{
		var connectionIds = _usage.Connections.Select(connection => connection.Id).ToHashSet();
		if (!string.IsNullOrEmpty(query.ParentId) && TryParse(query.ParentId, out var parentId, out var suffix) && suffix.Length > 0)
		{
			// A metric leaf is not a container.
			_ = parentId;
			return new ValueTask<VariableCatalogPage>(VariableCatalogPage.Empty);
		}

		if (!string.IsNullOrWhiteSpace(query.Search))
		{
			var matches = new List<VariableDefinition>();
			foreach (var connection in _usage.Connections)
			{
				foreach (var item in ItemsOf(connection))
				{
					if (Matches(connection, item, query.Search))
					{
						matches.Add(Describe(connection, item.Id, item.Type));
					}
				}
			}

			return new ValueTask<VariableCatalogPage>(Page(matches, query.PageSize, ParseOffset(query.ContinuationToken)));
		}

		if (TryParse(query.ParentId ?? string.Empty, out var containerId, out var containerSuffix) && containerSuffix.Length == 0)
		{
			var connection = _usage.Connections.FirstOrDefault(item => item.Id == containerId);
			if (connection is null || !connectionIds.Contains(connection.Id))
			{
				return new ValueTask<VariableCatalogPage>(VariableCatalogPage.Empty);
			}

			var items = ItemsOf(connection).Select(item => Describe(connection, item.Id, item.Type)).ToList();
			return new ValueTask<VariableCatalogPage>(Page(items, query.PageSize, ParseOffset(query.ContinuationToken)));
		}

		var containers = _usage.Connections
			.Select(connection => ContainerDefinition(connection.Id, connection, _snapshots.Get(connection.Id)))
			.ToList();
		return new ValueTask<VariableCatalogPage>(Page(containers, query.PageSize, ParseOffset(query.ContinuationToken)));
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

	private List<(string Id, VariableType Type)> ItemsOf(ProviderConnection connection)
	{
		var snapshot = _snapshots.Get(connection.Id);
		var items = new List<(string Id, VariableType Type)>
		{
			($"{connection.Id:N}/status", VariableType.Text)
		};

		foreach (var metric in MetricCatalogue.Known(connection, snapshot))
		{
			items.Add(($"{connection.Id:N}/{metric.Id}", VariableType.Numeric));
			items.Add(($"{connection.Id:N}/{metric.Id}/text", VariableType.Text));
		}

		return items;
	}

	private VariableDefinition Describe(ProviderConnection connection, string localId, VariableType type)
	{
		// Catalog items all belong to the connection being described, so the suffix is what follows its id.
		var prefix = connection.Id.ToString("N");
		var suffix = localId.Length > prefix.Length + 1 && localId.StartsWith(prefix + "/", StringComparison.Ordinal)
			? localId[(prefix.Length + 1)..]
			: string.Empty;
		return BuildDefinition(localId, connection.Id, connection, suffix)
			?? VariableDefinition.OnDemand(localId, type);
	}

	private static bool Matches(ProviderConnection connection, (string Id, VariableType Type) item, string search)
	{
		return connection.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
			item.Id.Contains(search, StringComparison.OrdinalIgnoreCase);
	}

	private static string UniqueName(ProviderConnection connection, string metricId)
	{
		var name = $"ai_usage_{Slug(connection.Name)}_{Slug(metricId)}";
		return name.Length <= MaxNameLength ? name : name[..MaxNameLength].TrimEnd('_');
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

	private static string StatusText(ConnectionSnapshot snapshot)
	{
		return snapshot.Status switch
		{
			ConnectionStatus.Ok => LocalizedTexts.Resolve(Strings.Variables.StatusOk()),
			ConnectionStatus.Stale => LocalizedTexts.Resolve(Strings.Variables.StatusStale(LocalizedText.FromLiteral(UsageText.FormatTimestamp(snapshot.FetchedAt ?? snapshot.AttemptedAt ?? DateTimeOffset.UtcNow)))),
			ConnectionStatus.Error => LocalizedTexts.Resolve(Strings.Variables.StatusError(LocalizedText.FromLiteral(UsageText.DescribeFailure(snapshot)))),
			_ => LocalizedTexts.Resolve(Strings.Variables.StatusNotFetched())
		};
	}

	/// <summary>
	/// Parses our resource id shapes: a connection GUID in N format with an optional suffix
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

		var metricId = suffix.EndsWith("/text", StringComparison.Ordinal) ? suffix[..^"/text".Length] : suffix;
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
}
