using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using MacroDeck.Localization;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// Vercel AI Gateway, experimental: reads the published GET /v1/credits endpoint and the models catalogue.
/// Only live-verified once someone runs it against a real key; until then the picker labels it experimental.
/// </summary>
internal sealed class VercelAiGatewayProvider : IUsageProvider, IModelsProvider
{
	public const string ProviderId = "vercel-ai-gateway";

	public const string ApiBase = "https://ai-gateway.vercel.sh/v1";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public VercelAiGatewayProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/credits"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseCredits(response.Json!.RootElement)
			: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
	}

	public async Task<ProviderModelsResult> FetchModelsAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/models"));
		if (connection.Secret(ConnectionKeys.ApiKey) is { } key)
		{
			// With a key the list also includes the team's virtual and private models.
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		}

		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseModels(response.Json!.RootElement)
			: ProviderModelsResult.Failed(response.Failure, response.Detail);
	}

	internal static ProviderUsageResult ParseCredits(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-credits");
		}

		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		var metrics = new List<MetricSnapshot>();

		if (root.TryGetProperty("balance", out var balanceElement) && ProviderHttp.ReadDecimal(balanceElement) is { } balance)
		{
			metrics.Add(new MetricSnapshot
			{
				Id = "credits.balance",
				Label = LocalizedTexts.Resolve(Strings.Providers.VercelAiGateway.CreditBalance()),
				Value = balance,
				Unit = "USD",
				Currency = "USD",
				Direction = MetricDirection.Remaining,
				Scope = scope
			});
		}

		if (root.TryGetProperty("total_used", out var totalElement) && ProviderHttp.ReadDecimal(totalElement) is { } totalUsed)
		{
			metrics.Add(new MetricSnapshot
			{
				Id = "credits.used",
				Label = LocalizedTexts.Resolve(Strings.Providers.VercelAiGateway.TotalUsed()),
				Value = totalUsed,
				Unit = "USD",
				Currency = "USD",
				Direction = MetricDirection.Used,
				WindowLabel = LocalizedTexts.Resolve(Strings.Providers.Common.WindowAllTime()),
				Scope = scope
			});
		}

		if (root.TryGetProperty("token_pass", out var tokenPass) && tokenPass.ValueKind == JsonValueKind.Object)
		{
			ParseTokenPass(metrics, tokenPass, scope);
		}

		return metrics.Count == 0
			? ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-credits")
			: ProviderUsageResult.Success(metrics);
	}

	private static void ParseTokenPass(List<MetricSnapshot> metrics, JsonElement tokenPass, string scope)
	{
		var resetsAt = tokenPass.TryGetProperty("resets_at", out var passReset) ? ProviderHttp.ReadTimestamp(passReset) : null;
		if (tokenPass.TryGetProperty("remaining", out var remainingElement) && ProviderHttp.ReadDecimal(remainingElement) is { } remaining)
		{
			metrics.Add(new MetricSnapshot
			{
				Id = "tokenpass.remaining",
				Label = LocalizedTexts.Resolve(Strings.Providers.VercelAiGateway.TokenPassRemaining()),
				Value = remaining,
				Unit = "USD",
				Currency = "USD",
				Direction = MetricDirection.Remaining,
				WindowLabel = LocalizedTexts.Resolve(Strings.Providers.VercelAiGateway.TokenPassWindowName()),
				ResetsAt = resetsAt,
				Scope = scope
			});
		}

		if (!tokenPass.TryGetProperty("window", out var window) || window.ValueKind != JsonValueKind.Object)
		{
			return;
		}

		if (window.TryGetProperty("used", out var usedElement) &&
			window.TryGetProperty("limit", out var limitElement) &&
			ProviderHttp.ReadDecimal(usedElement) is { } used &&
			ProviderHttp.ReadDecimal(limitElement) is { } limit)
		{
			metrics.Add(new MetricSnapshot
			{
				Id = "tokenpass.window",
				Label = LocalizedTexts.Resolve(Strings.Providers.VercelAiGateway.TokenPassWindowUsed()),
				Value = used,
				Limit = limit,
				Unit = "USD",
				Currency = "USD",
				Direction = MetricDirection.Used,
				WindowLabel = LocalizedTexts.Resolve(Strings.Providers.VercelAiGateway.TokenPassWindowName()),
				Period = MetricPeriod.RollingFiveHours,
				ResetsAt = window.TryGetProperty("resets_at", out var windowReset) ? ProviderHttp.ReadTimestamp(windowReset) : null,
				Scope = scope
			}.WithDerivedPercent());
		}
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

			var notes = new List<string>();
			if (item.TryGetProperty("pricing", out var pricing) && pricing.ValueKind == JsonValueKind.Object)
			{
				AddPriceNote(notes, pricing, "input", Strings.Providers.Common.ModelInputPrice());
				AddPriceNote(notes, pricing, "output", Strings.Providers.Common.ModelOutputPrice());
			}

			var context = item.TryGetProperty("context_window", out var contextElement) ? ProviderHttp.ReadLong(contextElement) : null;
			var output = item.TryGetProperty("max_tokens", out var maxElement) ? ProviderHttp.ReadLong(maxElement) : null;
			var name = item.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
				? nameElement.GetString()
				: null;
			var type = item.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
				? typeElement.GetString()
				: null;

			models.Add(new ModelInfo
			{
				Id = id,
				Name = string.IsNullOrWhiteSpace(name) ? null : name,
				Type = type,
				ContextLimit = context,
				OutputLimit = output,
				Currency = notes.Count > 0 ? "USD" : null,
				Notes = notes
			});
		}

		return ProviderModelsResult.Success(models);
	}

	private static void AddPriceNote(List<string> notes, JsonElement pricing, string property, LocalizedString kind)
	{
		var raw = pricing.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
			? element.GetString()
			: null;
		if (string.IsNullOrWhiteSpace(raw))
		{
			return;
		}

		notes.Add(LocalizedTexts.Resolve(Strings.Providers.Common.ModelPricePerToken(
			LocalizedText.FromLocalized(kind),
			LocalizedText.FromLiteral(raw),
			LocalizedText.FromLiteral("USD"))));
	}
}
