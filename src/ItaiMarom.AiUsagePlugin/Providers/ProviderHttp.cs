using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>Outcome of one bounded, redirect-free JSON request.</summary>
internal sealed record ProviderHttpResult : IDisposable
{
	public bool Succeeded { get; init; }

	public int StatusCode { get; init; }

	public JsonDocument? Json { get; init; }

	public FailureCategory Failure { get; init; }

	public string? Detail { get; init; }

	public DateTimeOffset? RetryAfter { get; init; }

	/// <summary>Response headers of a successful response, for adapters that read rate-limit headers.</summary>
	public IReadOnlyDictionary<string, string> Headers { get; init; } = EmptyHeaders;

	internal static readonly IReadOnlyDictionary<string, string> EmptyHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	public void Dispose()
	{
		Json?.Dispose();
	}
}

/// <summary>
/// Shared HTTP behaviour for every provider: no automatic redirects (so credentials are never forwarded
/// to another host), a per-request timeout, a response size cap and status-to-category mapping.
/// </summary>
internal static class ProviderHttp
{
	public const int MaxResponseBytes = 1024 * 1024;

	public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

	public const string UserAgent = "AI-Usage-Hub/1.13";

	public static HttpRequestMessage JsonRequest(HttpMethod method, Uri uri)
	{
		var request = new HttpRequestMessage(method, uri);
		request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
		request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
		return request;
	}

	/// <summary>
	/// Sends a request and maps the outcome. <paramref name="readProviderError" /> is true only for built-in
	/// adapters whose documented error envelope is safe to surface; the generic connector never shows a
	/// response body.
	/// </summary>
	public static async Task<ProviderHttpResult> SendJsonAsync(
		HttpClient client,
		HttpRequestMessage request,
		TimeProvider time,
		bool readProviderError,
		CancellationToken cancellationToken)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(RequestTimeout);

		HttpResponseMessage response;
		try
		{
			response = await client
				.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
				.ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return Failure(FailureCategory.Network, 0, "timeout");
		}
		catch (HttpRequestException)
		{
			return Failure(FailureCategory.Network, 0, null);
		}

		using (response)
		{
			var status = (int)response.StatusCode;
			var retryAfter = RetryAfterOf(response, time);
			var headers = CaptureHeaders(response);
			byte[] body;
			try
			{
				body = await ReadBoundedAsync(response.Content, timeout.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
			{
				return Failure(FailureCategory.Network, status, "timeout");
			}
			catch (HttpRequestException)
			{
				return Failure(FailureCategory.Network, status, null);
			}
			catch (InvalidOperationException)
			{
				return Failure(FailureCategory.InvalidResponse, status, "oversize");
			}

			if (body.Length > MaxResponseBytes)
			{
				return Failure(FailureCategory.InvalidResponse, status, "oversize");
			}

			JsonDocument? json = null;
			if (body.Length > 0)
			{
				try
				{
					json = JsonDocument.Parse(body);
				}
				catch (JsonException)
				{
					json = null;
				}
			}

			if (status is >= 200 and < 300)
			{
				if (json is null)
				{
					return new ProviderHttpResult
					{
						Succeeded = false,
						StatusCode = status,
						Failure = FailureCategory.InvalidResponse,
						Detail = "invalid-json"
					};
				}

				return new ProviderHttpResult { Succeeded = true, StatusCode = status, Json = json, Headers = headers };
			}

			var detail = json is not null && readProviderError
				? SafeProviderMessage(json.RootElement) ?? $"HTTP {status}"
				: $"HTTP {status}";
			json?.Dispose();

			var failure = status switch
			{
				401 => FailureCategory.Authentication,
				403 => FailureCategory.Entitlement,
				404 or 410 => FailureCategory.EndpointChanged,
				429 => FailureCategory.RateLimited,
				408 => FailureCategory.ProviderError,
				>= 300 and < 400 => FailureCategory.EndpointChanged,
				>= 500 => FailureCategory.ProviderError,
				_ => FailureCategory.Rejected
			};

			return new ProviderHttpResult
			{
				Succeeded = false,
				StatusCode = status,
				Failure = failure,
				Detail = detail,
				RetryAfter = failure == FailureCategory.RateLimited ? retryAfter : null
			};
		}
	}

	/// <summary>
	/// Reads a documented error envelope without ever returning the raw body: error.message, message or a
	/// plain string error, collapsed to one line and capped.
	/// </summary>
	public static string? SafeProviderMessage(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		string? message = null;
		if (root.TryGetProperty("error", out var error))
		{
			if (error.ValueKind == JsonValueKind.Object &&
				error.TryGetProperty("message", out var nested) &&
				nested.ValueKind == JsonValueKind.String)
			{
				message = nested.GetString();
			}
			else if (error.ValueKind == JsonValueKind.String)
			{
				message = error.GetString();
			}
		}
		else if (root.TryGetProperty("message", out var flat) && flat.ValueKind == JsonValueKind.String)
		{
			message = flat.GetString();
		}

		if (string.IsNullOrWhiteSpace(message))
		{
			return null;
		}

		var collapsed = string.Join(' ', message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
		return collapsed.Length <= 200 ? collapsed : collapsed[..200];
	}

	private static Dictionary<string, string> CaptureHeaders(HttpResponseMessage response)
	{
		// Only the rate-limit headers adapters actually read are kept; cookies and other response
		// headers are never copied into memory on the result object.
		var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var header in response.Headers)
		{
			if (header.Key.StartsWith("x-ratelimit-", StringComparison.OrdinalIgnoreCase))
			{
				headers[header.Key] = string.Join(", ", header.Value);
			}
		}

		return headers;
	}

	private static ProviderHttpResult Failure(FailureCategory category, int status, string? detail)
	{
		return new ProviderHttpResult
		{
			Succeeded = false,
			StatusCode = status,
			Failure = category,
			Detail = detail
		};
	}

	private static async Task<byte[]> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
	{
		if (content.Headers.ContentLength is > MaxResponseBytes)
		{
			throw new InvalidOperationException("Response exceeds the size cap.");
		}

		await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
		using var buffer = new MemoryStream();
		var chunk = new byte[16 * 1024];
		int read;
		while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
		{
			if (buffer.Length + read > MaxResponseBytes)
			{
				throw new InvalidOperationException("Response exceeds the size cap.");
			}

			buffer.Write(chunk, 0, read);
		}

		return buffer.ToArray();
	}

	private static DateTimeOffset? RetryAfterOf(HttpResponseMessage response, TimeProvider time)
	{
		var header = response.Headers.RetryAfter;
		if (header is null)
		{
			return null;
		}

		if (header.Delta is { } delta)
		{
			return delta > TimeSpan.Zero ? time.GetUtcNow() + delta : null;
		}

		if (header.Date is { } date)
		{
			var now = time.GetUtcNow();
			return date > now ? date : null;
		}

		return null;
	}

	/// <summary>Reads a decimal from a JSON number or a numeric string; returns null for anything else.</summary>
	public static decimal? ReadDecimal(JsonElement element)
	{
		return element.ValueKind switch
		{
			JsonValueKind.Number when element.TryGetDecimal(out var number) => number,
			JsonValueKind.String when decimal.TryParse(
				element.GetString(),
				System.Globalization.NumberStyles.Float,
				System.Globalization.CultureInfo.InvariantCulture,
				out var parsed) => parsed,
			_ => null
		};
	}

	public static long? ReadLong(JsonElement element)
	{
		return element.ValueKind switch
		{
			JsonValueKind.Number when element.TryGetInt64(out var number) => number,
			JsonValueKind.Number when element.TryGetDecimal(out var number) => (long)decimal.Truncate(number),
			_ => null
		};
	}

	public static DateTimeOffset? ReadTimestamp(JsonElement element)
	{
		if (element.ValueKind == JsonValueKind.String &&
			DateTimeOffset.TryParse(
				element.GetString(),
				System.Globalization.CultureInfo.InvariantCulture,
				System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
				out var parsed))
		{
			return parsed;
		}

		if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var epoch))
		{
			try
			{
				return epoch switch
				{
					>= 1_000_000_000_000 => DateTimeOffset.FromUnixTimeMilliseconds(epoch),
					>= 1_000_000_000 => DateTimeOffset.FromUnixTimeSeconds(epoch),
					_ => null
				};
			}
			catch (ArgumentOutOfRangeException)
			{
				return null;
			}
		}

		return null;
	}

	/// <summary>A compact, invariant rendering of a provider-supplied decimal for labels and notes.</summary>
	public static string Number(decimal value)
	{
		return value.ToString("0.############################", System.Globalization.CultureInfo.InvariantCulture);
	}

	public static Encoding Utf8 => Encoding.UTF8;
}
