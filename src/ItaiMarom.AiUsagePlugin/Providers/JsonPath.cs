using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ItaiMarom.AiUsagePlugin.Providers;

internal enum JsonPathSegmentKind
{
	Property,
	Index,
	Wildcard
}

internal sealed record JsonPathSegment(JsonPathSegmentKind Kind, string? Property = null, int Index = 0);

/// <summary>
/// A deliberately small JSON path subset, implemented in-house so the plugin needs no extra package:
/// <c>$</c>, dotted properties, quoted bracket properties, numeric indexes, <c>[*]</c>, <c>.*</c> and
/// <c>[]</c> (flatten arrays). It is a selector, not a query language: no filters, no expressions.
/// </summary>
internal static class JsonPath
{
	public static bool TryParse(string? path, out IReadOnlyList<JsonPathSegment> segments)
	{
		segments = [];
		if (string.IsNullOrWhiteSpace(path))
		{
			return false;
		}

		var text = path.Trim();
		var index = 0;
		if (text[index] == '$')
		{
			index++;
		}

		var result = new List<JsonPathSegment>();
		while (index < text.Length)
		{
			var current = text[index];
			if (current == '.')
			{
				index++;
				if (index >= text.Length)
				{
					return false;
				}

				if (text[index] == '*')
				{
					result.Add(new JsonPathSegment(JsonPathSegmentKind.Wildcard));
					index++;
					continue;
				}

				var start = index;
				while (index < text.Length && text[index] != '.' && text[index] != '[')
				{
					index++;
				}

				if (index == start || !IsPlainPropertyName(text.AsSpan(start, index - start)))
				{
					return false;
				}

				result.Add(new JsonPathSegment(JsonPathSegmentKind.Property, text[start..index]));
				continue;
			}

			if (current == '[')
			{
				var close = FindBracketEnd(text, index);
				if (close < 0)
				{
					return false;
				}

				var inner = text[(index + 1)..close].Trim();
				if (inner.Length == 0)
				{
					result.Add(new JsonPathSegment(JsonPathSegmentKind.Wildcard));
				}
				else if (inner == "*")
				{
					result.Add(new JsonPathSegment(JsonPathSegmentKind.Wildcard));
				}
				else if (inner.Length >= 2 &&
					((inner[0] == '\'' && inner[^1] == '\'') || (inner[0] == '"' && inner[^1] == '"')))
				{
					result.Add(new JsonPathSegment(JsonPathSegmentKind.Property, Unescape(inner[1..^1])));
				}
				else if (int.TryParse(inner, NumberStyles.None, CultureInfo.InvariantCulture, out var arrayIndex))
				{
					result.Add(new JsonPathSegment(JsonPathSegmentKind.Index, Index: arrayIndex));
				}
				else
				{
					return false;
				}

				index = close + 1;
				continue;
			}

			// A bare leading property name without a dot: allow "data.usage" as well as "$.data.usage".
			if (result.Count == 0)
			{
				var start = index;
				while (index < text.Length && text[index] != '.' && text[index] != '[')
				{
					index++;
				}

				if (index == start || !IsPlainPropertyName(text.AsSpan(start, index - start)))
				{
					return false;
				}

				result.Add(new JsonPathSegment(JsonPathSegmentKind.Property, text[start..index]));
				continue;
			}

			return false;
		}

		segments = result;
		return result.Count > 0;
	}

	public static IReadOnlyList<JsonElement> Select(JsonElement root, string path)
	{
		return TryParse(path, out var segments) ? Select(root, segments) : [];
	}

	public static IReadOnlyList<JsonElement> Select(JsonElement root, IReadOnlyList<JsonPathSegment> segments)
	{
		var current = new List<JsonElement> { root };
		foreach (var segment in segments)
		{
			var next = new List<JsonElement>();
			foreach (var node in current)
			{
				switch (segment.Kind)
				{
					case JsonPathSegmentKind.Property:
						if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty(segment.Property!, out var child))
						{
							next.Add(child);
						}

						break;

					case JsonPathSegmentKind.Index:
						if (node.ValueKind == JsonValueKind.Array && segment.Index >= 0 && segment.Index < node.GetArrayLength())
						{
							next.Add(node[segment.Index]);
						}

						break;

					case JsonPathSegmentKind.Wildcard:
						if (node.ValueKind == JsonValueKind.Array)
						{
							foreach (var item in node.EnumerateArray())
							{
								next.Add(item);
							}
						}
						else if (node.ValueKind == JsonValueKind.Object)
						{
							foreach (var property in node.EnumerateObject())
							{
								next.Add(property.Value);
							}
						}

						break;
				}
			}

			if (next.Count == 0)
			{
				return [];
			}

			current = next;
		}

		return current;
	}

	/// <summary>Resolves a plain dotted property chain inside one object, for model mapping fields.</summary>
	public static bool TryReadProperty(JsonElement item, string? relativePath, out JsonElement value)
	{
		value = default;
		if (string.IsNullOrWhiteSpace(relativePath))
		{
			return false;
		}

		var current = item;
		foreach (var part in relativePath.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current))
			{
				return false;
			}
		}

		value = current;
		return true;
	}

	private static bool IsPlainPropertyName(ReadOnlySpan<char> name)
	{
		foreach (var c in name)
		{
			if (char.IsWhiteSpace(c) || c is '\'' or '"' or '$' or ']')
			{
				return false;
			}
		}

		return name.Length > 0;
	}

	private static int FindBracketEnd(string text, int open)
	{
		char quote = '\0';
		for (var i = open + 1; i < text.Length; i++)
		{
			var c = text[i];
			if (quote != '\0')
			{
				if (c == '\\')
				{
					i++;
				}
				else if (c == quote)
				{
					quote = '\0';
				}

				continue;
			}

			if (c is '\'' or '"')
			{
				quote = c;
			}
			else if (c == ']')
			{
				return i;
			}
		}

		return -1;
	}

	private static string Unescape(string text)
	{
		if (!text.Contains('\\', StringComparison.Ordinal))
		{
			return text;
		}

		var builder = new StringBuilder(text.Length);
		for (var i = 0; i < text.Length; i++)
		{
			if (text[i] == '\\' && i + 1 < text.Length)
			{
				i++;
			}

			builder.Append(text[i]);
		}

		return builder.ToString();
	}
}
