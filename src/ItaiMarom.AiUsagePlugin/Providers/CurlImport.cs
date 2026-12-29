using System.Text;
using System.Text.Json;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>Connection values extracted from a pasted cURL command. Held in memory only; never persisted or logged.</summary>
internal sealed record CurlImport
{
	public required string Url { get; init; }

	public string Method { get; init; } = "GET";

	public string? Body { get; init; }

	public string Auth { get; init; } = "none";

	public string? HeaderName { get; init; }

	public string? QueryParam { get; init; }

	public string? Username { get; init; }

	public string? Secret { get; init; }

	public string? HeadersJson { get; init; }

	public string? ExtraSecretHeadersJson { get; init; }

	public string? ExtraQueryParamsJson { get; init; }
}

/// <summary>
/// Best-effort reader for a browser's "Copy as cURL" (bash, cmd or PowerShell flavours). It extracts the
/// URL, method, headers, cookies and body, then moves credentials into the generic connector's auth
/// fields. The raw paste is never stored, logged or returned in errors.
/// </summary>
internal static class CurlImportParser
{
	private static readonly string[] _credentialQueryNames =
	[
		"key", "api_key", "apikey", "api-key", "token", "access_token", "api_token", "auth", "authorization"
	];

	private static readonly HashSet<string> _noiseHeaders = new(StringComparer.OrdinalIgnoreCase)
	{
		"host", "content-length", "connection", "accept-encoding", "accept-language", "priority",
		"pragma", "cache-control", "te", "upgrade", "transfer-encoding"
	};

	public static bool TryParse(string? paste, out CurlImport? import, out string? error)
	{
		import = null;
		error = null;

		if (string.IsNullOrWhiteSpace(paste))
		{
			error = "curl-empty";
			return false;
		}

		var tokens = Tokenize(paste);
		if (tokens.Count == 0)
		{
			error = "curl-invalid";
			return false;
		}

		var index = 0;
		if (IsCurlProgram(tokens[0]))
		{
			index = 1;
		}

		string? urlText = null;
		string? method = null;
		string? userAgent = null;
		string? referer = null;
		string? cookieOption = null;
		string? userOption = null;
		var headerLines = new List<string>();
		var dataParts = new List<string>();
		var forceGet = false;

		while (index < tokens.Count)
		{
			var token = tokens[index++];
			string? attached = null;
			if (token.StartsWith("--", StringComparison.Ordinal))
			{
				var equals = token.IndexOf('=', StringComparison.Ordinal);
				if (equals > 0)
				{
					attached = token[(equals + 1)..];
					token = token[..equals];
				}
			}

			switch (token)
			{
				case "-H" or "--header":
					if (Next(tokens, ref index, attached) is { } header)
					{
						headerLines.Add(header);
					}

					break;

				case "-b" or "--cookie":
					if (Next(tokens, ref index, attached) is { } cookieValue)
					{
						cookieOption = cookieOption is null ? cookieValue : cookieOption + "; " + cookieValue;
					}

					break;

				case "-X" or "--request":
					if (Next(tokens, ref index, attached) is { } request)
					{
						method = request.Trim().ToUpperInvariant();
					}

					break;

				case "-d" or "--data" or "--data-raw" or "--data-ascii" or "--data-binary" or "--data-urlencode":
					if (Next(tokens, ref index, attached) is { } data)
					{
						dataParts.Add(data);
					}

					break;

				case "--json":
					if (Next(tokens, ref index, attached) is { } json)
					{
						dataParts.Add(json);
						headerLines.Add("Content-Type: application/json");
						headerLines.Add("Accept: application/json");
					}

					break;

				case "-u" or "--user":
					if (Next(tokens, ref index, attached) is { } user)
					{
						userOption = user;
					}

					break;

				case "--url":
					if (Next(tokens, ref index, attached) is { } explicitUrl)
					{
						urlText = explicitUrl;
					}

					break;

				case "-A" or "--user-agent":
					if (Next(tokens, ref index, attached) is { } agent)
					{
						userAgent = agent;
					}

					break;

				case "-e" or "--referer":
					if (Next(tokens, ref index, attached) is { } refererValue)
					{
						referer = refererValue;
					}

					break;

				case "-G" or "--get":
					forceGet = true;
					break;

				case "-o" or "--output" or "-m" or "--max-time" or "--connect-timeout" or "--retry"
					or "--resolve" or "--cacert" or "--cert" or "--key" or "-x" or "--proxy" or "--proxy-user"
					or "--write-out" or "-w" or "-T" or "--upload-file":
					// These flags take a value that is not part of the request's identity here.
					_ = Next(tokens, ref index, attached);
					break;

				default:
					if (token.StartsWith('-'))
					{
						break;
					}

					if (urlText is null && LooksLikeUrl(token))
					{
						urlText = token;
					}

					break;
			}
		}

		if (string.IsNullOrWhiteSpace(urlText) ||
			!Uri.TryCreate(urlText.Trim(), UriKind.Absolute, out var uri) ||
			uri.Scheme is not ("http" or "https"))
		{
			error = string.IsNullOrWhiteSpace(urlText) ? "curl-no-url" : "curl-url-invalid";
			return false;
		}

		string? embeddedUser = null;
		string? embeddedPassword = null;
		if (!string.IsNullOrEmpty(uri.UserInfo))
		{
			var parts = uri.UserInfo.Split(':', 2);
			embeddedUser = Uri.UnescapeDataString(parts[0]);
			embeddedPassword = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
			var builder = new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty };
			uri = builder.Uri;
		}

		var headers = new List<(string Name, string Value)>();
		foreach (var line in headerLines)
		{
			var separator = line.IndexOf(':', StringComparison.Ordinal);
			if (separator <= 0)
			{
				continue;
			}

			var name = line[..separator].Trim();
			var value = line[(separator + 1)..].Trim();
			if (name.Length > 0)
			{
				headers.Add((name, value));
			}
		}

		if (userAgent is not null)
		{
			headers.Add(("User-Agent", userAgent));
		}

		if (referer is not null)
		{
			headers.Add(("Referer", referer));
		}

		var cookieParts = new List<string>();
		if (!string.IsNullOrWhiteSpace(cookieOption))
		{
			cookieParts.Add(cookieOption.Trim());
		}

		var remainingHeaders = new List<(string Name, string Value)>();
		foreach (var header in headers)
		{
			if (string.Equals(header.Name, "Cookie", StringComparison.OrdinalIgnoreCase))
			{
				if (!string.IsNullOrWhiteSpace(header.Value))
				{
					cookieParts.Add(header.Value.Trim());
				}
			}
			else
			{
				remainingHeaders.Add(header);
			}
		}

		var cookie = cookieParts.Count > 0 ? string.Join("; ", cookieParts) : null;

		// Classify auth: Authorization header first, then an API-key style header, then cookies,
		// then URL-embedded or -u credentials, then a credential-looking query parameter.
		string auth = "none";
		string? authHeaderName = null;
		string? authQueryParam = null;
		string? authUser = null;
		string? authSecret = null;
		var extraHeaders = new Dictionary<string, string>(StringComparer.Ordinal);
		var plainHeaders = new Dictionary<string, string>(StringComparer.Ordinal);

		foreach (var header in remainingHeaders)
		{
			if (IsNoiseHeader(header.Name))
			{
				continue;
			}

			if (string.Equals(header.Name, "Authorization", StringComparison.OrdinalIgnoreCase))
			{
				if (header.Value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
				{
					auth = "bearer";
					authSecret = header.Value["Bearer ".Length..].Trim();
				}
				else if (header.Value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
				{
					if (TryDecodeBasic(header.Value["Basic ".Length..].Trim(), out var user, out var password))
					{
						auth = "basic";
						authUser = user;
						authSecret = password;
					}
					else
					{
						auth = "custom";
						authHeaderName = "Authorization";
						authSecret = header.Value;
					}
				}
				else
				{
					auth = "custom";
					authHeaderName = "Authorization";
					authSecret = header.Value;
				}

				continue;
			}

			if (IsCredentialHeaderName(header.Name))
			{
				extraHeaders[header.Name] = header.Value;
				continue;
			}

			plainHeaders[header.Name] = header.Value;
		}

		if (auth == "none" && extraHeaders.Count > 0)
		{
			var preferred = extraHeaders.Keys.FirstOrDefault(name =>
				name.Equals("x-api-key", StringComparison.OrdinalIgnoreCase) ||
				name.Equals("api-key", StringComparison.OrdinalIgnoreCase) ||
				name.Equals("apikey", StringComparison.OrdinalIgnoreCase) ||
				name.Equals("x-goog-api-key", StringComparison.OrdinalIgnoreCase));
			var chosen = preferred ?? extraHeaders.Keys.First();
			auth = "header";
			authHeaderName = chosen;
			authSecret = extraHeaders[chosen];
			extraHeaders.Remove(chosen);
		}

		if (auth == "none" && cookie is not null)
		{
			auth = "cookie";
			authSecret = cookie;
			cookie = null;
		}
		else if (cookie is not null)
		{
			extraHeaders["Cookie"] = cookie;
		}

		if (auth == "none" && embeddedUser is not null)
		{
			auth = "basic";
			authUser = embeddedUser;
			authSecret = embeddedPassword ?? string.Empty;
		}

		var extraQuery = new Dictionary<string, string>(StringComparer.Ordinal);
		var finalUri = uri;
		foreach (var pair in ReadQuery(uri))
		{
			if (!IsCredentialQueryName(pair.Key))
			{
				continue;
			}

			if (auth == "none")
			{
				auth = "query";
				authQueryParam = pair.Key;
				authSecret = pair.Value;
			}
			else
			{
				extraQuery[pair.Key] = pair.Value;
			}

			finalUri = GenericRequest.WithQueryParameter(finalUri, pair.Key, null, replace: true);
		}

		if (auth == "none" && userOption is not null)
		{
			var parts = userOption.Split(':', 2);
			auth = "basic";
			authUser = parts[0];
			authSecret = parts.Length > 1 ? parts[1] : string.Empty;
		}

		var body = dataParts.Count > 0 ? string.Join('&', dataParts) : null;
		string resolvedMethod;
		if (forceGet)
		{
			resolvedMethod = "GET";
		}
		else if (!string.IsNullOrEmpty(method))
		{
			resolvedMethod = method;
		}
		else
		{
			resolvedMethod = body is not null ? "POST" : "GET";
		}

		import = new CurlImport
		{
			Url = StripFragment(finalUri).ToString(),
			Method = resolvedMethod is "POST" ? "POST" : "GET",
			Body = resolvedMethod is "POST" ? body : null,
			Auth = auth,
			HeaderName = authHeaderName,
			QueryParam = authQueryParam,
			Username = authUser,
			Secret = authSecret,
			HeadersJson = plainHeaders.Count > 0 ? JsonSerializer.Serialize(plainHeaders) : null,
			ExtraSecretHeadersJson = extraHeaders.Count > 0 ? JsonSerializer.Serialize(extraHeaders) : null,
			ExtraQueryParamsJson = extraQuery.Count > 0 ? JsonSerializer.Serialize(extraQuery) : null
		};
		return true;
	}

	/// <summary>
	/// Extracts only the Cookie header value from a pasted cURL command for the browser-session providers.
	/// Everything else in the paste (URL, bearer tokens, other headers) is discarded.
	/// </summary>
	public static bool TryExtractCookie(string? paste, out string cookie)
	{
		cookie = string.Empty;
		if (!TryParse(paste, out var import, out _) || import is null)
		{
			return false;
		}

		string? candidate = null;
		if (import.Auth == "cookie" && !string.IsNullOrWhiteSpace(import.Secret))
		{
			candidate = import.Secret;
		}
		else if (!string.IsNullOrWhiteSpace(import.ExtraSecretHeadersJson))
		{
			try
			{
				using var headers = JsonDocument.Parse(import.ExtraSecretHeadersJson);
				if (headers.RootElement.ValueKind == JsonValueKind.Object)
				{
					foreach (var property in headers.RootElement.EnumerateObject())
					{
						if (property.Name.Equals("Cookie", StringComparison.OrdinalIgnoreCase) &&
							property.Value.ValueKind == JsonValueKind.String)
						{
							candidate = property.Value.GetString();
							break;
						}
					}
				}
			}
			catch (JsonException)
			{
				return false;
			}
		}

		if (string.IsNullOrWhiteSpace(candidate))
		{
			return false;
		}

		cookie = candidate.Trim();
		return true;
	}

	private static bool IsCredentialQueryName(string name)
	{
		return _credentialQueryNames.Contains(name, StringComparer.OrdinalIgnoreCase);
	}

	private static bool IsCredentialHeaderName(string name)
	{
		return name.Contains("key", StringComparison.OrdinalIgnoreCase) ||
			name.Contains("token", StringComparison.OrdinalIgnoreCase) ||
			name.Contains("auth", StringComparison.OrdinalIgnoreCase) ||
			name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
			name.Contains("session", StringComparison.OrdinalIgnoreCase) ||
			name.Contains("cookie", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsNoiseHeader(string name)
	{
		return _noiseHeaders.Contains(name) ||
			name.StartsWith("sec-ch-ua", StringComparison.OrdinalIgnoreCase) ||
			name.StartsWith("sec-fetch-", StringComparison.OrdinalIgnoreCase);
	}

	private static bool TryDecodeBasic(string encoded, out string user, out string password)
	{
		user = string.Empty;
		password = string.Empty;
		try
		{
			var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
			var separator = decoded.IndexOf(':', StringComparison.Ordinal);
			if (separator < 0)
			{
				return false;
			}

			user = decoded[..separator];
			password = decoded[(separator + 1)..];
			return true;
		}
		catch (FormatException)
		{
			return false;
		}
	}

	private static IEnumerable<KeyValuePair<string, string>> ReadQuery(Uri uri)
	{
		var query = uri.Query;
		if (query.StartsWith('?'))
		{
			query = query[1..];
		}

		foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
		{
			var pair = part.Split('=', 2);
			var key = Uri.UnescapeDataString(pair[0]);
			var value = pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : string.Empty;
			yield return new KeyValuePair<string, string>(key, value);
		}
	}

	private static Uri StripFragment(Uri uri)
	{
		if (string.IsNullOrEmpty(uri.Fragment))
		{
			return uri;
		}

		var builder = new UriBuilder(uri) { Fragment = string.Empty };
		return builder.Uri;
	}

	private static string? Next(List<string> tokens, ref int index, string? attached)
	{
		if (attached is not null)
		{
			return attached;
		}

		if (index >= tokens.Count)
		{
			return null;
		}

		return tokens[index++];
	}

	private static bool LooksLikeUrl(string token)
	{
		return token.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
			token.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsCurlProgram(string token)
	{
		var lower = token.ToLowerInvariant();
		return lower is "curl" or "curl.exe" ||
			lower.EndsWith("/curl", StringComparison.Ordinal) ||
			lower.EndsWith("\\curl.exe", StringComparison.Ordinal) ||
			lower.EndsWith("/curl.exe", StringComparison.Ordinal);
	}

	private static List<string> Tokenize(string text)
	{
		var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
		var joined = RemoveLineContinuations(normalized);
		var tokens = new List<string>();
		var current = new StringBuilder();
		var hasToken = false;
		var i = 0;

		while (i < joined.Length)
		{
			var c = joined[i];
			if (char.IsWhiteSpace(c))
			{
				if (hasToken)
				{
					tokens.Add(current.ToString());
					current.Clear();
					hasToken = false;
				}

				i++;
				continue;
			}

			hasToken = true;
			if (c == '\'')
			{
				i++;
				while (i < joined.Length && joined[i] != '\'')
				{
					current.Append(joined[i++]);
				}

				i++;
				continue;
			}

			if (c == '$' && i + 1 < joined.Length && joined[i + 1] == '\'')
			{
				i += 2;
				while (i < joined.Length && joined[i] != '\'')
				{
					if (joined[i] == '\\' && i + 1 < joined.Length)
					{
						i = AppendAnsiEscape(joined, i + 1, current);
					}
					else
					{
						current.Append(joined[i++]);
					}
				}

				i++;
				continue;
			}

			if (c == '"')
			{
				i++;
				while (i < joined.Length && joined[i] != '"')
				{
					if (joined[i] == '\\' && i + 1 < joined.Length)
					{
						var next = joined[i + 1];
						if (next is '"' or '\\' or '$' or '`')
						{
							current.Append(next);
							i += 2;
						}
						else
						{
							current.Append(joined[i]);
							i++;
						}
					}
					else
					{
						current.Append(joined[i++]);
					}
				}

				i++;
				continue;
			}

			if (c == '\\' && i + 1 < joined.Length)
			{
				current.Append(joined[i + 1]);
				i += 2;
				continue;
			}

			current.Append(c);
			i++;
		}

		if (hasToken)
		{
			tokens.Add(current.ToString());
		}

		return tokens;
	}

	private static int AppendAnsiEscape(string text, int i, StringBuilder current)
	{
		var escape = text[i];
		switch (escape)
		{
			case 'n': current.Append('\n'); return i + 1;
			case 'r': current.Append('\r'); return i + 1;
			case 't': current.Append('\t'); return i + 1;
			case 'a': current.Append('\a'); return i + 1;
			case 'b': current.Append('\b'); return i + 1;
			case 'f': current.Append('\f'); return i + 1;
			case 'v': current.Append('\v'); return i + 1;
			case 'e': current.Append('\u001b'); return i + 1;
			case 'x' when i + 2 < text.Length &&
				int.TryParse(text.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var hex):
				current.Append((char)hex);
				return i + 3;
			case 'u' when i + 4 < text.Length &&
				int.TryParse(text.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out var unicode):
				current.Append((char)unicode);
				return i + 5;
			default:
				current.Append(escape);
				return i + 1;
		}
	}

	private static string RemoveLineContinuations(string text)
	{
		var builder = new StringBuilder(text.Length);
		var i = 0;
		while (i < text.Length)
		{
			var c = text[i];
			if (c is '\\' or '^' or '`')
			{
				var j = i + 1;
				while (j < text.Length && text[j] == ' ')
				{
					j++;
				}

				if (j < text.Length && text[j] == '\n')
				{
					i = j + 1;
					continue;
				}
			}

			builder.Append(c);
			i++;
		}

		return builder.ToString();
	}
}
