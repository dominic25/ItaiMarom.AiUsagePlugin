using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Reads a Statuspage-compatible status API: the host's own "status.json" and "incidents/unresolved.json"
/// next to it. Only what the feed states is shown; anything unreadable stays Unknown.
/// </summary>
internal static class StatuspageStatusFeed
{
	/// <summary>Derives the incidents endpoint from the status feed URL the user or adapter supplied.</summary>
	public static async Task<ProviderStatusSnapshot> FetchAsync(
		HttpClient client,
		Uri statusUrl,
		string pageUrl,
		TimeProvider time,
		CancellationToken cancellationToken)
	{
		using var statusRequest = ProviderHttp.JsonRequest(HttpMethod.Get, statusUrl);
		using var statusResponse = await ProviderHttp
			.SendJsonAsync(client, statusRequest, time, false, cancellationToken)
			.ConfigureAwait(false);
		if (!statusResponse.Succeeded)
		{
			return ProviderStatusSnapshot.Unknown(time.GetUtcNow(), pageUrl);
		}

		var root = statusResponse.Json!.RootElement;
		var indicator = StatusIndicator.Unknown;
		string? description = null;
		if (root.ValueKind == JsonValueKind.Object &&
			root.TryGetProperty("status", out var status) &&
			status.ValueKind == JsonValueKind.Object)
		{
			if (status.TryGetProperty("indicator", out var indicatorElement) && indicatorElement.ValueKind == JsonValueKind.String)
			{
				indicator = ParseIndicator(indicatorElement.GetString());
			}

			if (status.TryGetProperty("description", out var descriptionElement) && descriptionElement.ValueKind == JsonValueKind.String)
			{
				description = descriptionElement.GetString();
			}
		}

		if (indicator == StatusIndicator.Unknown)
		{
			return ProviderStatusSnapshot.Unknown(time.GetUtcNow(), pageUrl);
		}

		var incidents = new List<IncidentInfo>();
		if (TryDeriveIncidentsUrl(statusUrl, out var incidentsUrl))
		{
			using var incidentsRequest = ProviderHttp.JsonRequest(HttpMethod.Get, incidentsUrl);
			using var incidentsResponse = await ProviderHttp
				.SendJsonAsync(client, incidentsRequest, time, false, cancellationToken)
				.ConfigureAwait(false);
			if (incidentsResponse.Succeeded)
			{
				incidents.AddRange(ParseIncidents(incidentsResponse.Json!.RootElement));
			}
		}

		return new ProviderStatusSnapshot
		{
			Source = pageUrl,
			FetchedAt = time.GetUtcNow(),
			Indicator = indicator,
			Description = description,
			PageUrl = pageUrl,
			Incidents = incidents
		};
	}

	internal static StatusIndicator ParseIndicator(string? indicator)
	{
		return indicator?.ToLowerInvariant() switch
		{
			"none" => StatusIndicator.None,
			"minor" => StatusIndicator.Minor,
			"major" => StatusIndicator.Major,
			"critical" => StatusIndicator.Critical,
			"maintenance" => StatusIndicator.Maintenance,
			_ => StatusIndicator.Unknown
		};
	}

	internal static IReadOnlyList<IncidentInfo> ParseIncidents(JsonElement root)
	{
		var incidents = new List<IncidentInfo>();
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("incidents", out var list) ||
			list.ValueKind != JsonValueKind.Array)
		{
			return incidents;
		}

		foreach (var incident in list.EnumerateArray())
		{
			if (incident.ValueKind != JsonValueKind.Object)
			{
				continue;
			}

			var name = StringProperty(incident, "name") ?? StringProperty(incident, "impact") ?? string.Empty;
			var status = StringProperty(incident, "status") ?? string.Empty;
			var url = StringProperty(incident, "shortlink");
			DateTimeOffset? updated = incident.TryGetProperty("updated_at", out var updatedElement)
				? ProviderHttp.ReadTimestamp(updatedElement)
				: null;
			incidents.Add(new IncidentInfo(name, status, url, updated));
		}

		return incidents;
	}

	private static string? StringProperty(JsonElement element, string name)
	{
		return element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
			? property.GetString()
			: null;
	}

	private static bool TryDeriveIncidentsUrl(Uri statusUrl, out Uri incidentsUrl)
	{
		incidentsUrl = null!;
		if (!statusUrl.AbsolutePath.EndsWith("/status.json", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		var builder = new UriBuilder(statusUrl)
		{
			Path = statusUrl.AbsolutePath[..^"status.json".Length] + "incidents/unresolved.json"
		};
		incidentsUrl = builder.Uri;
		return true;
	}
}
