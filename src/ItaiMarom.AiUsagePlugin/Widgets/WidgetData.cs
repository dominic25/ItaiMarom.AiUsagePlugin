using System.Text.Json;

namespace ItaiMarom.AiUsagePlugin.Widgets;

/// <summary>Reads stored widget data keys defensively: unreadable values fall back, never throw.</summary>
internal static class WidgetData
{
	public static string? ReadString(JsonElement data, string key)
	{
		return data.ValueKind == JsonValueKind.Object &&
			data.TryGetProperty(key, out var value) &&
			value.ValueKind == JsonValueKind.String
				? value.GetString()
				: null;
	}

	public static bool ReadBool(JsonElement data, string key)
	{
		return data.ValueKind == JsonValueKind.Object &&
			data.TryGetProperty(key, out var value) &&
			value.ValueKind == JsonValueKind.True;
	}

	public static Guid? ReadGuid(JsonElement data, string key)
	{
		return Guid.TryParse(ReadString(data, key), out var id) ? id : null;
	}

	public static JsonElement Flows(JsonElement data)
	{
		return data.ValueKind == JsonValueKind.Object &&
			data.TryGetProperty("flows", out var flows) &&
			flows.ValueKind == JsonValueKind.Array
				? flows.Clone()
				: JsonSerializer.SerializeToElement(Array.Empty<object>());
	}
}
