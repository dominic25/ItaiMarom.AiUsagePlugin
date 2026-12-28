using System.Globalization;
using System.Text.Json;

namespace ItaiMarom.AiUsagePlugin.ConfigFlow;

/// <summary>Reads config flow inputs in the shapes the host sends (string, number, bool or JSON element).</summary>
internal static class FlowInput
{
	public static string? Text(IReadOnlyDictionary<string, object?> input, string key)
	{
		if (!input.TryGetValue(key, out var value) || value is null)
		{
			return null;
		}

		return value switch
		{
			string text => text,
			JsonElement element when element.ValueKind == JsonValueKind.String => element.GetString(),
			JsonElement element when element.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => element.GetRawText(),
			bool flag => flag ? "true" : "false",
			IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
			_ => value.ToString()
		};
	}

	public static bool Bool(IReadOnlyDictionary<string, object?> input, string key, bool fallback = false)
	{
		if (!input.TryGetValue(key, out var value) || value is null)
		{
			return fallback;
		}

		return value switch
		{
			bool flag => flag,
			JsonElement element when element.ValueKind is JsonValueKind.True or JsonValueKind.False => element.GetBoolean(),
			JsonElement element when element.ValueKind == JsonValueKind.String => bool.TryParse(element.GetString(), out var parsed) ? parsed : fallback,
			string text => bool.TryParse(text, out var parsed) ? parsed : fallback,
			_ => fallback
		};
	}

	public static double? Number(IReadOnlyDictionary<string, object?> input, string key)
	{
		if (!input.TryGetValue(key, out var value) || value is null)
		{
			return null;
		}

		return value switch
		{
			double number => number,
			int number => number,
			long number => number,
			decimal number => (double)number,
			string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
			JsonElement element when element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var parsed) => parsed,
			JsonElement element when element.ValueKind == JsonValueKind.String &&
				double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
			_ => null
		};
	}

	public static string EncodeBool(bool value) => value ? "true" : "false";

	public static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}
