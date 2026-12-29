using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Groq, experimental: reads the rate-limit response headers Groq documents on API responses by calling the
/// read-only models endpoint, and lists the models from the same response. Groq API keys do not expose spend
/// or balance, so none is shown. Only live-verified once someone runs it against a real key.
/// </summary>
internal sealed class GroqProvider : IUsageProvider, IModelsProvider
{
	public const string ProviderId = "groq";

	public const string ApiBase = "https://api.groq.com/openai/v1";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public GroqProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
	{
		_httpClientFactory = httpClientFactory;
		_time = time;
	}

	public string Id => ProviderId;

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		if (connection.Secret(ConnectionKeys.ApiKey) is not { } key)
		{
			return ProviderUsageResult.Failed(FailureCategory.Configuration, "missing-api-key");
		}

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/models"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseRateLimits(response.Headers, _time.GetUtcNow())
			: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
	}

	public async Task<ProviderModelsResult> FetchModelsAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		if (connection.Secret(ConnectionKeys.ApiKey) is not { } key)
		{
			return ProviderModelsResult.Failed(FailureCategory.Configuration, "missing-api-key");
		}

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/models"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseModels(response.Json!.RootElement)
			: ProviderModelsResult.Failed(response.Failure, response.Detail);
	}

	/// <summary>
	/// Groq documents the headers as requests per day and tokens per minute:
	/// x-ratelimit-limit/remaining/reset-requests and x-ratelimit-limit/remaining/reset-tokens. A header that
	/// is absent omits its metric instead of inventing zero.
	/// </summary>
	internal static ProviderUsageResult ParseRateLimits(IReadOnlyDictionary<string, string> headers, DateTimeOffset now)
	{
		var metrics = new List<MetricSnapshot>();
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());

		if (TryReadLong(headers, "x-ratelimit-limit-requests", out var requestLimit) &&
			TryReadLong(headers, "x-ratelimit-remaining-requests", out var requestRemaining))
		{
			var reset = ParseDuration(Header(headers, "x-ratelimit-reset-requests"));
			metrics.Add(new MetricSnapshot
			{
				Id = "requests.daily",
				Label = LocalizedTexts.Resolve(Strings.Providers.Groq.RequestsRemaining()),
				Value = requestRemaining,
				Limit = requestLimit,
				Unit = "requests",
				Direction = MetricDirection.Remaining,
				WindowLabel = LocalizedTexts.Resolve(Strings.Providers.Common.WindowPerDay()),
				ResetsAt = reset is { } requestReset ? now + requestReset : null,
				Scope = scope,
				LimitReached = requestRemaining <= 0
			});
		}

		if (TryReadLong(headers, "x-ratelimit-limit-tokens", out var tokenLimit) &&
			TryReadLong(headers, "x-ratelimit-remaining-tokens", out var tokenRemaining))
		{
			var reset = ParseDuration(Header(headers, "x-ratelimit-reset-tokens"));
			metrics.Add(new MetricSnapshot
			{
				Id = "tokens.minute",
				Label = LocalizedTexts.Resolve(Strings.Providers.Groq.TokensRemaining()),
				Value = tokenRemaining,
				Limit = tokenLimit,
				Unit = "tokens",
				Direction = MetricDirection.Remaining,
				WindowLabel = LocalizedTexts.Resolve(Strings.Providers.Common.WindowPerMinute()),
				ResetsAt = reset is { } tokenReset ? now + tokenReset : null,
				Scope = scope,
				LimitReached = tokenRemaining <= 0
			});
		}

		return ProviderUsageResult.Success(metrics);
	}

	internal static ProviderModelsResult ParseModels(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("data", out var data) ||
			data.ValueKind != JsonValueKind.Array)
		{
			return ProviderModelsResult.Failed(FailureCategory.InvalidResponse, "missing-models");
		}

		var models = new List<ModelInfo>();
		foreach (var item in data.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Object ||
				!item.TryGetProperty("id", out var idElement) ||
				idElement.ValueKind != JsonValueKind.String ||
				idElement.GetString() is not { Length: > 0 } id)
			{
				continue;
			}

			var context = item.TryGetProperty("context_window", out var contextElement) ? ProviderHttp.ReadLong(contextElement) : null;
			var output = item.TryGetProperty("max_completion_tokens", out var outputElement) ? ProviderHttp.ReadLong(outputElement) : null;
			models.Add(new ModelInfo { Id = id, ContextLimit = context, OutputLimit = output });
		}

		return ProviderModelsResult.Success(models);
	}

	/// <summary>Parses Go-style duration text such as "7.66s", "2m59.56s" or "1h2m3s".</summary>
	internal static TimeSpan? ParseDuration(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}

		var input = text.Trim();
		var index = 0;
		var total = TimeSpan.Zero;
		var matched = false;
		while (index < input.Length)
		{
			var numberStart = index;
			while (index < input.Length && (char.IsDigit(input[index]) || input[index] == '.'))
			{
				index++;
			}

			if (numberStart == index ||
				!double.TryParse(input[numberStart..index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
				double.IsNaN(value) || double.IsInfinity(value) || value < 0)
			{
				return null;
			}

			var unitStart = index;
			while (index < input.Length && char.IsLetter(input[index]))
			{
				index++;
			}

			var unit = input[unitStart..index];
			TimeSpan? part = unit switch
			{
				"h" => TimeSpan.FromHours(value),
				"m" => TimeSpan.FromMinutes(value),
				"s" => TimeSpan.FromSeconds(value),
				"ms" => TimeSpan.FromMilliseconds(value),
				"us" or "µs" => TimeSpan.FromMicroseconds(value),
				"ns" => TimeSpan.FromTicks((long)(value / 100d)),
				_ => null
			};
			if (part is null)
			{
				return null;
			}

			total += part.Value;
			matched = true;
		}

		return matched ? total : null;
	}

	private static string? Header(IReadOnlyDictionary<string, string> headers, string name)
	{
		return headers.TryGetValue(name, out var value) ? value : null;
	}

	private static bool TryReadLong(IReadOnlyDictionary<string, string> headers, string name, out long value)
	{
		value = 0;
		return headers.TryGetValue(name, out var text) &&
			long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
	}
}
