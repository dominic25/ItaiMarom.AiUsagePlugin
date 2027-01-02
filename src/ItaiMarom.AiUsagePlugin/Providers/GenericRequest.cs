using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Builds the read-only request for a generic connection from its saved settings and secrets. The same
/// builder serves live fetches and the config flow preview, so both reject the same unsafe inputs.
/// </summary>
internal static class GenericRequest
{
	public const int MaxBodyLength = 64 * 1024;

	private static readonly HashSet<string> _credentialHeaderNames = new(StringComparer.OrdinalIgnoreCase)
	{
		"authorization",
		"proxy-authorization",
		"cookie",
		"x-api-key",
		"api-key",
		"apikey",
		"x-auth-token",
		"x-access-token",
		"x-session-token",
		"x-csrf-token"
	};

	private static readonly HashSet<string> _ignoredExtractedHeaders = new(StringComparer.OrdinalIgnoreCase)
	{
		"host",
		"content-length",
		"connection",
		"accept-encoding",
		"transfer-encoding",
		"upgrade"
	};

	public static bool ValidateUrl(string? url, bool allowInsecureHttp, out Uri? uri, out string? error)
	{
		uri = null;
		error = null;
		if (string.IsNullOrWhiteSpace(url))
		{
			error = "url-required";
			return false;
		}

		if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed))
		{
			error = "url-invalid";
			return false;
		}

		if (!string.IsNullOrEmpty(parsed.UserInfo))
		{
			error = "url-userinfo";
			return false;
		}

		if (parsed.Scheme == Uri.UriSchemeHttps)
		{
			uri = parsed;
			return true;
		}

		if (parsed.Scheme == Uri.UriSchemeHttp)
		{
			if (parsed.IsLoopback || allowInsecureHttp)
			{
				uri = parsed;
				return true;
			}

			error = "url-insecure";
			return false;
		}

		error = "url-scheme";
		return false;
	}

	public static bool TryBuild(
		ProviderConnection connection,
		out HttpRequestMessage? request,
		out string? error)
	{
		request = null;
		error = null;

		if (!ValidateUrl(connection.Setting(GenericKeys.Url), connection.Flag(GenericKeys.AllowInsecureHttp), out var uri, out error))
		{
			return false;
		}

		var methodText = connection.Setting(GenericKeys.Method) ?? "GET";
		HttpMethod method;
		if (string.Equals(methodText, "GET", StringComparison.OrdinalIgnoreCase))
		{
			method = HttpMethod.Get;
		}
		else if (string.Equals(methodText, "POST", StringComparison.OrdinalIgnoreCase))
		{
			method = HttpMethod.Post;
		}
		else
		{
			error = "method-invalid";
			return false;
		}

		if (!TryParsePlainHeaders(connection.Setting(GenericKeys.HeadersJson), out var headers, out error))
		{
			return false;
		}

		var auth = (connection.Setting(GenericKeys.Auth) ?? "none").ToLowerInvariant();
		var secret = connection.Secret(GenericKeys.Secret);
		if (secret is not null && HasControlCharacters(secret))
		{
			error = "auth-invalid";
			return false;
		}
		var headerName = connection.Setting(GenericKeys.HeaderName);
		var queryParam = connection.Setting(GenericKeys.QueryParam);
		var username = connection.Setting(GenericKeys.Username);
		var endpoint = uri!;
		var extraHeaders = ParseSecretMap(connection.Secret(GenericKeys.ExtraSecretHeaders));
		var extraQuery = ParseSecretMap(connection.Secret(GenericKeys.ExtraQueryParams));
		var credentialHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		switch (auth)
		{
			case "none":
				break;

			case "bearer":
				if (string.IsNullOrEmpty(secret))
				{
					error = "auth-incomplete";
					return false;
				}

				credentialHeaders["Authorization"] = "Bearer " + secret;
				break;

			case "header":
				if (string.IsNullOrWhiteSpace(headerName) || string.IsNullOrEmpty(secret))
				{
					error = "auth-incomplete";
					return false;
				}

				if (!IsHeaderName(headerName) || !IsAllowedAuthHeaderName(headerName))
				{
					error = "header-invalid";
					return false;
				}

				credentialHeaders[headerName.Trim()] = secret;
				break;

			case "custom":
				if (string.IsNullOrWhiteSpace(headerName) || string.IsNullOrEmpty(secret))
				{
					error = "auth-incomplete";
					return false;
				}

				if (!IsHeaderName(headerName) || !IsAllowedAuthHeaderName(headerName))
				{
					error = "header-invalid";
					return false;
				}

				credentialHeaders[headerName.Trim()] = secret;
				break;

			case "query":
				if (string.IsNullOrWhiteSpace(queryParam) || string.IsNullOrEmpty(secret))
				{
					error = "auth-incomplete";
					return false;
				}

				if (!IsQueryName(queryParam))
				{
					error = "query-invalid";
					return false;
				}

				endpoint = WithQueryParameter(endpoint, queryParam.Trim(), secret, replace: true);
				break;

			case "basic":
				if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(secret))
				{
					error = "auth-incomplete";
					return false;
				}

				credentialHeaders["Authorization"] = "Basic " +
					Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + secret));
				break;

			default:
				error = "auth-invalid";
				return false;
		}

		foreach (var pair in extraQuery)
		{
			if (!IsQueryName(pair.Key))
			{
				continue;
			}

			if (HasControlCharacters(pair.Value))
			{
				error = "query-invalid";
				return false;
			}

			endpoint = WithQueryParameter(endpoint, pair.Key, pair.Value, replace: true);
		}

		var body = connection.Setting(GenericKeys.Body);
		if (body is { Length: > MaxBodyLength })
		{
			error = "body-too-large";
			return false;
		}

		HttpContent? content = null;
		string? contentType = null;
		if (method == HttpMethod.Post && !string.IsNullOrEmpty(body))
		{
			contentType = headers.TryGetValue("Content-Type", out var declared) ? declared : "application/json";
			content = new StringContent(body, Encoding.UTF8, MediaTypeOrDefault(contentType));
		}

		request = new HttpRequestMessage(method, endpoint)
		{
			Content = content
		};
		request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
		request.Headers.TryAddWithoutValidation("User-Agent", ProviderHttp.UserAgent);

		foreach (var pair in headers)
		{
			if (string.Equals(pair.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			if (!request.Headers.TryAddWithoutValidation(pair.Key, pair.Value))
			{
				request.Dispose();
				request = null;
				error = "header-invalid";
				return false;
			}
		}

		foreach (var pair in extraHeaders)
		{
			// Cookie headers are never sent by the generic connector, including values left over from
			// an older cURL import. Only API-key style credentials are supported.
			if (_ignoredExtractedHeaders.Contains(pair.Key) ||
				string.Equals(pair.Key, "Cookie", StringComparison.OrdinalIgnoreCase) ||
				!IsHeaderName(pair.Key))
			{
				continue;
			}

			if (HasControlCharacters(pair.Value))
			{
				request.Dispose();
				request = null;
				error = "headers-invalid";
				return false;
			}

			request.Headers.Remove(pair.Key);
			request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
		}

		foreach (var pair in credentialHeaders)
		{
			if (HasControlCharacters(pair.Value))
			{
				request.Dispose();
				request = null;
				error = "auth-invalid";
				return false;
			}

			request.Headers.Remove(pair.Key);
			request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
		}

		return true;
	}

	/// <summary>Parses plain request headers; credential-looking headers must go through encrypted auth fields.</summary>
	public static bool TryParsePlainHeaders(
		string? json,
		out Dictionary<string, string> headers,
		out string? error)
	{
		headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		error = null;
		if (string.IsNullOrWhiteSpace(json))
		{
			return true;
		}

		try
		{
			using var document = JsonDocument.Parse(json);
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				error = "headers-invalid";
				return false;
			}

			foreach (var property in document.RootElement.EnumerateObject())
			{
				var name = property.Name.Trim();
				if (property.Value.ValueKind != JsonValueKind.String ||
					!IsHeaderName(name) ||
					_credentialHeaderNames.Contains(name))
				{
					error = "headers-invalid";
					return false;
				}

				if (_ignoredExtractedHeaders.Contains(name))
				{
					continue;
				}

				var value = property.Value.GetString() ?? string.Empty;
				if (value.Length > 4096 || HasControlCharacters(value))
				{
					error = "headers-invalid";
					return false;
				}

				headers[name] = value;
			}

			return true;
		}
		catch (JsonException)
		{
			error = "headers-invalid";
			return false;
		}
	}

	public static Dictionary<string, string> ParseSecretMap(string? json)
	{
		var result = new Dictionary<string, string>(StringComparer.Ordinal);
		if (string.IsNullOrWhiteSpace(json))
		{
			return result;
		}

		try
		{
			using var document = JsonDocument.Parse(json);
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				return result;
			}

			foreach (var property in document.RootElement.EnumerateObject())
			{
				if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 } value)
				{
					result[property.Name] = value;
				}
			}
		}
		catch (JsonException)
		{
			result.Clear();
		}

		return result;
	}

	public static IReadOnlyList<GenericLink> Links(ProviderConnection connection)
	{
		return GenericMapping.ParseLinks(connection.Setting(GenericKeys.LinksJson), out _);
	}

	/// <summary>Adds, replaces or removes a query parameter while keeping every other part of the URL intact.</summary>
	internal static Uri WithQueryParameter(Uri uri, string name, string? value, bool replace)
	{
		var builder = new StringBuilder();
		var baseUri = uri.GetLeftPart(UriPartial.Path);
		builder.Append(baseUri);

		var pairs = new List<string>();
		var query = uri.Query;
		if (query.StartsWith('?'))
		{
			query = query[1..];
		}

		if (query.Length > 0)
		{
			foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
			{
				var key = Uri.UnescapeDataString(part.Split('=', 2)[0]);
				if (replace && string.Equals(key, name, StringComparison.Ordinal))
				{
					continue;
				}

				pairs.Add(part);
			}
		}

		if (value is not null)
		{
			pairs.Add(Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(value));
		}

		if (pairs.Count > 0)
		{
			builder.Append('?').Append(string.Join('&', pairs));
		}

		if (!string.IsNullOrEmpty(uri.Fragment))
		{
			builder.Append(uri.Fragment);
		}

		return new Uri(builder.ToString());
	}

	internal static bool HasControlCharacters(string? value)
	{
		if (string.IsNullOrEmpty(value))
		{
			return false;
		}

		foreach (var c in value)
		{
			if (c < 0x20 || c == 0x7f)
			{
				return true;
			}
		}

		return false;
	}

	private static bool IsAllowedAuthHeaderName(string name)
	{
		return !string.Equals(name.Trim(), "Cookie", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsHeaderName(string name)
	{
		if (string.IsNullOrWhiteSpace(name) || name.Length > 100)
		{
			return false;
		}

		foreach (var c in name)
		{
			if (c <= 32 || c >= 127 || c is '(' or ')' or '<' or '>' or '@' or ',' or ';' or ':' or '\\' or '"' or '/' or '[' or ']' or '?' or '=' or '{' or '}')
			{
				return false;
			}
		}

		return true;
	}

	private static bool IsQueryName(string name)
	{
		return !string.IsNullOrWhiteSpace(name) && name.Length <= 64 && !name.Contains('&', StringComparison.Ordinal) && !name.Contains('=', StringComparison.Ordinal);
	}

	private static string MediaTypeOrDefault(string contentType)
	{
		var mediaType = contentType.Split(';', 2)[0].Trim();
		return mediaType.Length > 0 ? mediaType : "application/json";
	}
}
