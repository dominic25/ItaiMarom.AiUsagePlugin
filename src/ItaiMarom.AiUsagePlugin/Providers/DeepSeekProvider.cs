using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// DeepSeek, experimental: reads the published GET /user/balance endpoint. Only live-verified once someone
/// runs it against a real key; until then the picker labels it experimental.
/// </summary>
internal sealed class DeepSeekProvider : IUsageProvider, IModelsProvider
{
	public const string ProviderId = "deepseek";

	public const string ApiBase = "https://api.deepseek.com";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public DeepSeekProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/user/balance"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseBalance(response.Json!.RootElement)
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

	internal static ProviderUsageResult ParseBalance(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("balance_infos", out var infos) ||
			infos.ValueKind != JsonValueKind.Array)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-balance");
		}

		var available = !root.TryGetProperty("is_available", out var availableElement) ||
			availableElement.ValueKind != JsonValueKind.False;
		var scope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		var metrics = new List<MetricSnapshot>();

		foreach (var info in infos.EnumerateArray())
		{
			if (info.ValueKind != JsonValueKind.Object ||
				!info.TryGetProperty("currency", out var currencyElement) ||
				currencyElement.ValueKind != JsonValueKind.String ||
				currencyElement.GetString() is not { Length: > 0 } currency)
			{
				continue;
			}

			var idPart = currency.ToLowerInvariant();
			AddBalance(metrics, info, "total_balance", $"balance.{idPart}.total", Strings.Providers.DeepSeek.TotalBalance(), currency, scope, available);
			AddBalance(metrics, info, "granted_balance", $"balance.{idPart}.granted", Strings.Providers.DeepSeek.GrantedBalance(), currency, scope, available: null);
			AddBalance(metrics, info, "topped_up_balance", $"balance.{idPart}.topped_up", Strings.Providers.DeepSeek.ToppedUpBalance(), currency, scope, available: null);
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

			var notes = new List<string>();
			if (item.TryGetProperty("owned_by", out var owner) && owner.ValueKind == JsonValueKind.String &&
				owner.GetString() is { Length: > 0 } ownerText)
			{
				notes.Add(LocalizedTexts.Resolve(Strings.Providers.DeepSeek.OwnedBy(MacroDeck.Localization.LocalizedText.FromLiteral(ownerText))));
			}

			models.Add(new ModelInfo { Id = id, Notes = notes });
		}

		return ProviderModelsResult.Success(models);
	}

	private static void AddBalance(
		List<MetricSnapshot> metrics,
		JsonElement info,
		string property,
		string id,
		MacroDeck.Localization.LocalizedString label,
		string currency,
		string scope,
		bool? available)
	{
		if (!info.TryGetProperty(property, out var element) || ProviderHttp.ReadDecimal(element) is not { } value)
		{
			return;
		}

		metrics.Add(new MetricSnapshot
		{
			Id = id,
			Label = $"{LocalizedTexts.Resolve(label)} ({currency})",
			Value = value,
			Unit = currency,
			Currency = currency,
			Direction = MetricDirection.Remaining,
			Scope = scope,
			ProviderStatus = available is null ? null : available.Value ? "available" : "unavailable",
			LimitReached = available == false
		});
	}
}
