using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

internal enum MetricAggregate
{
	First,
	Sum,
	Count,
	Min,
	Max
}

internal sealed record MetricMapping
{
	public required string Id { get; init; }

	public required string Label { get; init; }

	public required string Path { get; init; }

	public MetricAggregate Aggregate { get; init; } = MetricAggregate.First;

	public string Unit { get; init; } = string.Empty;

	public string? Currency { get; init; }

	public MetricDirection Direction { get; init; } = MetricDirection.Used;

	public string? LimitPath { get; init; }

	public decimal? Limit { get; init; }

	public string? PercentPath { get; init; }

	public string? Window { get; init; }

	public string? Scope { get; init; }

	public string? ResetsAtPath { get; init; }

	public string? ExpiresAtPath { get; init; }

	public string? StatusPath { get; init; }

	public string? LimitReachedPath { get; init; }
}

internal sealed record ModelsMapping
{
	public required string Path { get; init; }

	public string Id { get; init; } = "id";

	public string? Name { get; init; }

	public string? Type { get; init; }

	public string? ContextLimit { get; init; }

	public string? OutputLimit { get; init; }

	public string? InputPrice { get; init; }

	public string? OutputPrice { get; init; }

	public string? Currency { get; init; }
}

/// <summary>
/// The generic connector's mapping document: which JSON paths become metrics and models. Parsing is
/// strict about structure and ids so a saved mapping cannot silently extract the wrong value.
/// </summary>
internal sealed partial class GenericMapping
{
	public const int MaxMetrics = 32;

	public const int MaxModels = 500;

	public required IReadOnlyList<MetricMapping> Metrics { get; init; }

	public ModelsMapping? Models { get; init; }

	[GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,47}$", RegexOptions.CultureInvariant)]
	private static partial Regex IdPattern();

	public static GenericMapping? TryParse(string? json, out string? error)
	{
		error = null;
		if (string.IsNullOrWhiteSpace(json))
		{
			error = "mapping-missing";
			return null;
		}

		JsonDocument document;
		try
		{
			document = JsonDocument.Parse(json);
		}
		catch (JsonException)
		{
			error = "mapping-invalid-json";
			return null;
		}

		using (document)
		{
			return TryParse(document.RootElement, out error);
		}
	}

	public static GenericMapping? TryParse(JsonElement root, out string? error)
	{
		error = null;
		if (root.ValueKind != JsonValueKind.Object)
		{
			error = "mapping-invalid";
			return null;
		}

		if (!root.TryGetProperty("metrics", out var metricsElement) || metricsElement.ValueKind != JsonValueKind.Array)
		{
			error = "mapping-metrics-missing";
			return null;
		}

		var metrics = new List<MetricMapping>();
		var ids = new HashSet<string>(StringComparer.Ordinal);
		foreach (var item in metricsElement.EnumerateArray())
		{
			if (metrics.Count >= MaxMetrics)
			{
				error = "mapping-too-many-metrics";
				return null;
			}

			if (item.ValueKind != JsonValueKind.Object)
			{
				error = "mapping-invalid";
				return null;
			}

			var id = ReadString(item, "id");
			if (string.IsNullOrWhiteSpace(id) || !IdPattern().IsMatch(id))
			{
				error = "mapping-id-invalid";
				return null;
			}

			if (!ids.Add(id))
			{
				error = "mapping-id-duplicate";
				return null;
			}

			var path = ReadString(item, "path");
			if (!JsonPath.TryParse(path, out _))
			{
				error = "mapping-path-invalid";
				return null;
			}

			var aggregateText = ReadString(item, "aggregate");
			var aggregate = MetricAggregate.First;
			if (!string.IsNullOrEmpty(aggregateText) &&
				(!TryParseAggregate(aggregateText, out aggregate)))
			{
				error = "mapping-aggregate-invalid";
				return null;
			}

			var direction = MetricDirection.Used;
			var directionText = ReadString(item, "direction");
			if (!string.IsNullOrEmpty(directionText) &&
				!string.Equals(directionText, "used", StringComparison.OrdinalIgnoreCase) &&
				!string.Equals(directionText, "remaining", StringComparison.OrdinalIgnoreCase))
			{
				error = "mapping-direction-invalid";
				return null;
			}

			if (string.Equals(directionText, "remaining", StringComparison.OrdinalIgnoreCase))
			{
				direction = MetricDirection.Remaining;
			}

			var limitPath = NullIfEmpty(ReadString(item, "limitPath"));
			if (limitPath is not null && !JsonPath.TryParse(limitPath, out _))
			{
				error = "mapping-path-invalid";
				return null;
			}

			var percentPath = NullIfEmpty(ReadString(item, "percentPath"));
			if (percentPath is not null && !JsonPath.TryParse(percentPath, out _))
			{
				error = "mapping-path-invalid";
				return null;
			}

			var resetsAtPath = NullIfEmpty(ReadString(item, "resetsAtPath"));
			if (resetsAtPath is not null && !JsonPath.TryParse(resetsAtPath, out _))
			{
				error = "mapping-path-invalid";
				return null;
			}

			var expiresAtPath = NullIfEmpty(ReadString(item, "expiresAtPath"));
			if (expiresAtPath is not null && !JsonPath.TryParse(expiresAtPath, out _))
			{
				error = "mapping-path-invalid";
				return null;
			}

			var statusPath = NullIfEmpty(ReadString(item, "statusPath"));
			if (statusPath is not null && !JsonPath.TryParse(statusPath, out _))
			{
				error = "mapping-path-invalid";
				return null;
			}

			var limitReachedPath = NullIfEmpty(ReadString(item, "limitReachedPath"));
			if (limitReachedPath is not null && !JsonPath.TryParse(limitReachedPath, out _))
			{
				error = "mapping-path-invalid";
				return null;
			}

			decimal? limit = null;
			if (item.TryGetProperty("limit", out var limitElement) && limitElement.ValueKind != JsonValueKind.Null)
			{
				limit = ProviderHttp.ReadDecimal(limitElement);
				if (limit is null or < 0m)
				{
					error = "mapping-limit-invalid";
					return null;
				}
			}

			var label = ReadString(item, "label");
			var currency = NullIfEmpty(ReadString(item, "currency"));

			metrics.Add(new MetricMapping
			{
				Id = id,
				Label = string.IsNullOrWhiteSpace(label) ? id : label.Trim(),
				Path = path!,
				Aggregate = aggregate,
				Unit = ReadString(item, "unit")?.Trim() ?? string.Empty,
				Currency = currency?.ToUpperInvariant(),
				Direction = direction,
				LimitPath = limitPath,
				Limit = limit,
				PercentPath = percentPath,
				Window = NullIfEmpty(ReadString(item, "window")),
				Scope = NullIfEmpty(ReadString(item, "scope")),
				ResetsAtPath = resetsAtPath,
				ExpiresAtPath = expiresAtPath,
				StatusPath = statusPath,
				LimitReachedPath = limitReachedPath
			});
		}

		if (metrics.Count == 0)
		{
			error = "mapping-metrics-empty";
			return null;
		}

		ModelsMapping? models = null;
		if (root.TryGetProperty("models", out var modelsElement) && modelsElement.ValueKind != JsonValueKind.Null)
		{
			if (modelsElement.ValueKind != JsonValueKind.Object)
			{
				error = "mapping-models-invalid";
				return null;
			}

			var modelsPath = ReadString(modelsElement, "path");
			if (!JsonPath.TryParse(modelsPath, out _))
			{
				error = "mapping-models-path-invalid";
				return null;
			}

			models = new ModelsMapping
			{
				Path = modelsPath!,
				Id = NullIfEmpty(ReadString(modelsElement, "id")) ?? "id",
				Name = NullIfEmpty(ReadString(modelsElement, "name")),
				Type = NullIfEmpty(ReadString(modelsElement, "type")),
				ContextLimit = NullIfEmpty(ReadString(modelsElement, "contextLimit")),
				OutputLimit = NullIfEmpty(ReadString(modelsElement, "outputLimit")),
				InputPrice = NullIfEmpty(ReadString(modelsElement, "inputPrice")),
				OutputPrice = NullIfEmpty(ReadString(modelsElement, "outputPrice")),
				Currency = NullIfEmpty(ReadString(modelsElement, "currency"))?.ToUpperInvariant()
			};
		}

		return new GenericMapping { Metrics = metrics, Models = models };
	}

	public static bool TryParseAggregate(string text, out MetricAggregate aggregate)
	{
		switch (text.ToLowerInvariant())
		{
			case "first":
				aggregate = MetricAggregate.First;
				return true;
			case "sum":
				aggregate = MetricAggregate.Sum;
				return true;
			case "count":
				aggregate = MetricAggregate.Count;
				return true;
			case "min":
				aggregate = MetricAggregate.Min;
				return true;
			case "max":
				aggregate = MetricAggregate.Max;
				return true;
			default:
				aggregate = MetricAggregate.First;
				return false;
		}
	}

	/// <summary>
	/// Turns a response into metrics. A metric whose path does not resolve to a usable supplied value is
	/// omitted, never reported as zero. The caller must dispose the document that owns <paramref name="root" />.
	/// </summary>
	public IReadOnlyList<MetricSnapshot> Apply(JsonElement root)
	{
		var metrics = new List<MetricSnapshot>(Metrics.Count);
		foreach (var mapping in Metrics)
		{
			if (Map(mapping, root) is { } metric)
			{
				metrics.Add(metric);
			}
		}

		return metrics;
	}

	public IReadOnlyList<ModelInfo> ApplyModels(JsonElement root)
	{
		if (Models is not { } mapping)
		{
			return [];
		}

		var selected = JsonPath.Select(root, mapping.Path);
		var items = new List<JsonElement>();
		foreach (var node in selected)
		{
			if (node.ValueKind == JsonValueKind.Array)
			{
				items.AddRange(node.EnumerateArray());
			}
			else
			{
				items.Add(node);
			}
		}

		var models = new List<ModelInfo>();
		foreach (var item in items)
		{
			if (models.Count >= MaxModels)
			{
				break;
			}

			if (item.ValueKind != JsonValueKind.Object ||
				!JsonPath.TryReadProperty(item, mapping.Id, out var idElement) ||
				idElement.ValueKind != JsonValueKind.String ||
				idElement.GetString() is not { Length: > 0 } id)
			{
				continue;
			}

			var name = ReadRelativeString(item, mapping.Name);
			var type = ReadRelativeString(item, mapping.Type);
			long? context = null;
			if (JsonPath.TryReadProperty(item, mapping.ContextLimit, out var contextElement))
			{
				context = ProviderHttp.ReadLong(contextElement);
			}

			long? output = null;
			if (JsonPath.TryReadProperty(item, mapping.OutputLimit, out var outputElement))
			{
				output = ProviderHttp.ReadLong(outputElement);
			}

			decimal? inputPrice = null;
			if (JsonPath.TryReadProperty(item, mapping.InputPrice, out var inputElement))
			{
				inputPrice = ProviderHttp.ReadDecimal(inputElement);
			}

			decimal? outputPrice = null;
			if (JsonPath.TryReadProperty(item, mapping.OutputPrice, out var outputCostElement))
			{
				outputPrice = ProviderHttp.ReadDecimal(outputCostElement);
			}

			models.Add(new ModelInfo
			{
				Id = id,
				Name = name,
				Type = type,
				ContextLimit = context,
				OutputLimit = output,
				InputPricePerMillion = inputPrice,
				OutputPricePerMillion = outputPrice,
				Currency = inputPrice is not null || outputPrice is not null ? mapping.Currency : null
			});
		}

		return models;
	}

	private static MetricSnapshot? Map(MetricMapping mapping, JsonElement root)
	{
		var selected = JsonPath.Select(root, mapping.Path);
		var flattened = Flatten(selected);

		decimal? value;
		switch (mapping.Aggregate)
		{
			case MetricAggregate.Count:
				value = flattened.Count;
				break;

			case MetricAggregate.Sum:
				var sum = 0m;
				var counted = 0;
				foreach (var node in flattened)
				{
					if (ProviderHttp.ReadDecimal(node) is { } number)
					{
						sum += number;
						counted++;
					}
				}

				value = counted > 0 ? sum : null;
				break;

			case MetricAggregate.Min:
			case MetricAggregate.Max:
				decimal? extreme = null;
				foreach (var node in flattened)
				{
					if (ProviderHttp.ReadDecimal(node) is not { } number)
					{
						continue;
					}

					extreme = extreme is null
						? number
						: mapping.Aggregate == MetricAggregate.Min ? Math.Min(extreme.Value, number) : Math.Max(extreme.Value, number);
				}

				value = extreme;
				break;

			default:
				value = flattened.Count > 0 ? ProviderHttp.ReadDecimal(flattened[0]) : null;
				break;
		}

		if (value is null)
		{
			return null;
		}

		decimal? limit = mapping.Limit;
		if (mapping.LimitPath is not null)
		{
			var limitNodes = Flatten(JsonPath.Select(root, mapping.LimitPath));
			if (limitNodes.Count > 0)
			{
				limit = ProviderHttp.ReadDecimal(limitNodes[0]);
			}
		}

		decimal? percent = null;
		var percentSupplied = false;
		if (mapping.PercentPath is not null)
		{
			var percentNodes = Flatten(JsonPath.Select(root, mapping.PercentPath));
			if (percentNodes.Count > 0 && ProviderHttp.ReadDecimal(percentNodes[0]) is { } suppliedPercent)
			{
				percent = suppliedPercent;
				percentSupplied = true;
			}
		}
		else if (mapping.Unit == "%" && mapping.Direction == MetricDirection.Used)
		{
			percent = value;
			percentSupplied = true;
		}

		DateTimeOffset? resetsAt = mapping.ResetsAtPath is null ? null : FirstTimestamp(root, mapping.ResetsAtPath);
		DateTimeOffset? expiresAt = mapping.ExpiresAtPath is null ? null : FirstTimestamp(root, mapping.ExpiresAtPath);
		var status = mapping.StatusPath is null ? null : FirstString(root, mapping.StatusPath);

		var metric = new MetricSnapshot
		{
			Id = mapping.Id,
			Label = mapping.Label,
			Value = value,
			Limit = limit,
			Unit = mapping.Unit,
			Currency = mapping.Currency,
			PercentUsed = percent,
			PercentIsSupplied = percentSupplied,
			Direction = mapping.Direction,
			WindowLabel = mapping.Window,
			Scope = mapping.Scope,
			ResetsAt = resetsAt,
			ExpiresAt = expiresAt,
			ProviderStatus = status
		};

		if (metric.PercentUsed is null)
		{
			metric = metric.WithDerivedPercent();
		}

		var explicitReached = false;
		if (mapping.LimitReachedPath is not null)
		{
			var flagNodes = JsonPath.Select(root, mapping.LimitReachedPath);
			if (flagNodes.Count > 0)
			{
				var flag = flagNodes[0];
				explicitReached = flag.ValueKind == JsonValueKind.True ||
					(flag.ValueKind == JsonValueKind.Number && ProviderHttp.ReadDecimal(flag) is not null and not 0m) ||
					(flag.ValueKind == JsonValueKind.String && bool.TryParse(flag.GetString(), out var parsedFlag) && parsedFlag);
			}
		}

		if (explicitReached || (metric.PercentUsed is >= 100m))
		{
			metric = metric with { LimitReached = true };
		}

		return metric;
	}

	private static List<JsonElement> Flatten(IReadOnlyList<JsonElement> nodes)
	{
		var result = new List<JsonElement>();
		foreach (var node in nodes)
		{
			if (node.ValueKind == JsonValueKind.Array)
			{
				foreach (var item in node.EnumerateArray())
				{
					result.Add(item);
				}
			}
			else
			{
				result.Add(node);
			}
		}

		return result;
	}

	private static DateTimeOffset? FirstTimestamp(JsonElement root, string path)
	{
		var nodes = Flatten(JsonPath.Select(root, path));
		return nodes.Count > 0 ? ProviderHttp.ReadTimestamp(nodes[0]) : null;
	}

	private static string? FirstString(JsonElement root, string path)
	{
		var nodes = JsonPath.Select(root, path);
		return nodes.Count > 0 && nodes[0].ValueKind == JsonValueKind.String ? nodes[0].GetString() : null;
	}

	private static string? ReadRelativeString(JsonElement item, string? relativePath)
	{
		return JsonPath.TryReadProperty(item, relativePath, out var element) && element.ValueKind == JsonValueKind.String &&
			element.GetString() is { Length: > 0 } text
				? text
				: null;
	}

	private static string? ReadString(JsonElement element, string name)
	{
		return element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
			? property.GetString()
			: null;
	}

	private static string? NullIfEmpty(string? value)
	{
		return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
	}

	/// <summary>
	/// Builds the mapping document from the guided primary metric fields, any additional metric objects
	/// and the optional models mapping. Returns null with an error key when the JSON fragments are invalid.
	/// </summary>
	public static string? BuildDocument(
		IReadOnlyDictionary<string, string?> fields,
		out string? error)
	{
		error = null;
		var metrics = new List<Dictionary<string, object?>>();

		var primaryId = fields.GetValueOrDefault(GenericKeys.MetricId)?.Trim();
		var primaryPath = fields.GetValueOrDefault(GenericKeys.MetricPath)?.Trim();
		if (!string.IsNullOrEmpty(primaryId) || !string.IsNullOrEmpty(primaryPath))
		{
			var primary = new Dictionary<string, object?>(StringComparer.Ordinal)
			{
				["id"] = primaryId,
				["label"] = fields.GetValueOrDefault(GenericKeys.MetricLabel)?.Trim(),
				["path"] = primaryPath,
				["aggregate"] = string.IsNullOrWhiteSpace(fields.GetValueOrDefault(GenericKeys.MetricAggregate))
					? "first"
					: fields.GetValueOrDefault(GenericKeys.MetricAggregate)!.Trim().ToLowerInvariant(),
				["unit"] = fields.GetValueOrDefault(GenericKeys.MetricUnit)?.Trim(),
				["direction"] = string.Equals(fields.GetValueOrDefault(GenericKeys.MetricDirection), "remaining", StringComparison.OrdinalIgnoreCase)
					? "remaining"
					: "used"
			};

			AddIfPresent(primary, "limitPath", fields.GetValueOrDefault(GenericKeys.MetricLimitPath));
			AddIfPresent(primary, "percentPath", fields.GetValueOrDefault(GenericKeys.MetricPercentPath));
			AddIfPresent(primary, "window", fields.GetValueOrDefault(GenericKeys.MetricWindow));
			AddIfPresent(primary, "scope", fields.GetValueOrDefault(GenericKeys.MetricScope));
			AddIfPresent(primary, "resetsAtPath", fields.GetValueOrDefault(GenericKeys.MetricResetsAtPath));
			AddIfPresent(primary, "expiresAtPath", fields.GetValueOrDefault(GenericKeys.MetricExpiresAtPath));
			AddIfPresent(primary, "statusPath", fields.GetValueOrDefault(GenericKeys.MetricStatusPath));
			AddIfPresent(primary, "limitReachedPath", fields.GetValueOrDefault(GenericKeys.MetricLimitReachedPath));
			metrics.Add(primary);
		}

		var more = fields.GetValueOrDefault(GenericKeys.MoreMetricsJson);
		if (!string.IsNullOrWhiteSpace(more))
		{
			try
			{
				using var moreDocument = JsonDocument.Parse(more);
				if (moreDocument.RootElement.ValueKind != JsonValueKind.Array)
				{
					error = "more-metrics-not-array";
					return null;
				}

				foreach (var item in moreDocument.RootElement.EnumerateArray())
				{
					if (item.ValueKind != JsonValueKind.Object)
					{
						error = "more-metrics-not-array";
						return null;
					}

					metrics.Add(JsonSerializer.Deserialize<Dictionary<string, object?>>(item.GetRawText())!);
				}
			}
			catch (JsonException)
			{
				error = "more-metrics-invalid-json";
				return null;
			}
		}

		if (metrics.Count == 0)
		{
			error = "mapping-metrics-empty";
			return null;
		}

		var document = new Dictionary<string, object?>(StringComparer.Ordinal) { ["version"] = 1, ["metrics"] = metrics };

		var models = fields.GetValueOrDefault(GenericKeys.ModelsJson);
		if (!string.IsNullOrWhiteSpace(models))
		{
			try
			{
				using var modelsDocument = JsonDocument.Parse(models);
				if (modelsDocument.RootElement.ValueKind != JsonValueKind.Object)
				{
					error = "models-mapping-invalid";
					return null;
				}

				document["models"] = JsonSerializer.Deserialize<Dictionary<string, object?>>(modelsDocument.RootElement.GetRawText());
			}
			catch (JsonException)
			{
				error = "models-mapping-invalid";
				return null;
			}
		}

		return JsonSerializer.Serialize(document);
	}

	private static void AddIfPresent(Dictionary<string, object?> target, string key, string? value)
	{
		if (!string.IsNullOrWhiteSpace(value))
		{
			target[key] = value.Trim();
		}
	}

	/// <summary>Validates the optional custom quick links document: a JSON object of label to https URL.</summary>
	public static IReadOnlyList<GenericLink> ParseLinks(string? json, out bool valid)
	{
		valid = true;
		if (string.IsNullOrWhiteSpace(json))
		{
			return [];
		}

		try
		{
			using var document = JsonDocument.Parse(json);
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				valid = false;
				return [];
			}

			var links = new List<GenericLink>();
			foreach (var property in document.RootElement.EnumerateObject())
			{
				var label = property.Name.Trim();
				if (label.Length is 0 or > 60 ||
					property.Value.ValueKind != JsonValueKind.String ||
					!Uri.TryCreate(property.Value.GetString(), UriKind.Absolute, out var uri) ||
					uri.Scheme is not ("https" or "http") ||
					!string.IsNullOrEmpty(uri.UserInfo))
				{
					valid = false;
					return [];
				}

				links.Add(new GenericLink(label, uri));
			}

			return links;
		}
		catch (JsonException)
		{
			valid = false;
			return [];
		}
	}

	/// <summary>Invariant string of a primary-metric field value kept for diagnostics and tests.</summary>
	internal static string Invariant(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
