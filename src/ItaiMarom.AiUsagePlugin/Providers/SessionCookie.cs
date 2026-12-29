namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Normalizes a browser-session cookie the user pasted (a Cookie header value or a "Copy as cURL" command
/// from the provider's own dashboard). The cookie is kept only in Macro Deck's encrypted secret field,
/// never logged, and sent only to the provider host. The raw paste is parsed in memory and discarded.
/// </summary>
internal static class SessionCookie
{
	public const int MaxLength = 16 * 1024;

	public static bool TryNormalize(string? raw, out string cookie)
	{
		cookie = string.Empty;
		var text = raw?.Trim();
		if (string.IsNullOrEmpty(text) || text.Length > MaxLength)
		{
			return false;
		}

		if (text.StartsWith("curl ", StringComparison.OrdinalIgnoreCase) ||
			text.StartsWith("curl.exe ", StringComparison.OrdinalIgnoreCase))
		{
			if (!CurlImportParser.TryExtractCookie(text, out var extracted))
			{
				return false;
			}

			text = extracted;
		}

		if (text.StartsWith("cookie:", StringComparison.OrdinalIgnoreCase))
		{
			text = text["cookie:".Length..].Trim();
		}

		if (text.Length == 0 || text.Length > MaxLength)
		{
			return false;
		}

		foreach (var c in text)
		{
			if (c < 0x20 || c == 0x7f)
			{
				return false;
			}
		}

		cookie = text;
		return true;
	}

	public static void Apply(HttpRequestMessage request, string cookie)
	{
		request.Headers.TryAddWithoutValidation("Cookie", cookie);
	}
}
