using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// OpenRouter, experimental: built from the published "Get current API key" response. Only live-verified
/// once someone runs it against a real key; until then the picker labels it experimental.
/// </summary>
internal sealed class OpenRouterProvider : IUsageProvider, IModelsProvider
{
	public const string ProviderId = "openrouter";

	public const string ApiBase = "https://openrouter.ai/api/v1";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public OpenRouterProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/key"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseKey(response.Json!.RootElement)
			: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
	}

	public async Task<ProviderModelsResult> FetchModelsAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(ApiBase + "/models"));
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseModels(response.Json!.RootElement)
			: ProviderModelsResult.Failed(response.Failure, response.Detail);
	}

	internal static ProviderUsageResult ParseKey(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("data", out var data) ||
			data.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-key-data");
		}

		DateTimeOffset? expiresAt = data.TryGetProperty("expires_at", out var expiresElement)
			? ProviderHttp.ReadTimestamp(expiresElement)
			: null;
		var apiKeyScope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeApiKey());
		var accountScope = LocalizedTexts.Resolve(Strings.Providers.Common.ScopeAccount());
		var metrics = new List<MetricSnapshot>();

		AddUsage(metrics, data, "usage_daily", "usage.daily", Strings.Providers.OpenRouter.UsageDaily(), Strings.Providers.Common.WindowTodayUtc(), apiKeyScope, expiresAt);
		AddUsage(metrics, data, "usage_weekly", "usage.weekly", Strings.Providers.OpenRouter.UsageWeekly(), Strings.Providers.Common.WindowThisWeek(), apiKeyScope, expiresAt);
		AddUsage(metrics, data, "usage_monthly", "usage.monthly", Strings.Providers.OpenRouter.UsageMonthly(), Strings.Providers.Common.WindowThisMonth(), apiKeyScope, expiresAt);
		AddUsage(metrics, data, "usage", "usage.all_time", Strings.Providers.OpenRouter.UsageAllTime(), Strings.Providers.Common.WindowAllTime(), apiKeyScope, expiresAt);

		if (data.TryGetProperty("limit", out var limitElement) &&
			data.TryGetProperty("limit_remaining", out var remainingElement) &&
			ProviderHttp.ReadDecimal(limitElement) is { } limit &&
			ProviderHttp.ReadDecimal(remainingElement) is { } remaining)
		{
			var reset = data.TryGetProperty("limit_reset", out var resetElement) && resetElement.ValueKind == JsonValueKind.String
				? resetElement.GetString()
				: null;
			metrics.Add(new MetricSnapshot
			{
				Id = "key.limit",
				Label = LocalizedTexts.Resolve(Strings.Providers.OpenRouter.KeyLimitRemaining()),
				Value = remaining,
				Limit = limit,
				Unit = "USD",
				Currency = "USD",
				Direction = MetricDirection.Remaining,
				WindowLabel = ResetWindow(reset),
				Scope = apiKeyScope,
				ExpiresAt = expiresAt
			});
		}

		if (data.TryGetProperty("free_model_daily_requests", out var free) &&
			free.ValueKind == JsonValueKind.Object &&
			free.TryGetProperty("used", out var freeUsedElement) &&
			free.TryGetProperty("limit", out var freeLimitElement) &&
			ProviderHttp.ReadDecimal(freeUsedElement) is { } freeUsed &&
			ProviderHttp.ReadDecimal(freeLimitElement) is { } freeLimit)
		{
			metrics.Add(new MetricSnapshot
			{
				Id = "free.daily",
				Label = LocalizedTexts.Resolve(Strings.Providers.OpenRouter.FreeModelsToday()),
				Value = freeUsed,
				Limit = freeLimit,
				Unit = "requests",
				Direction = MetricDirection.Used,
				WindowLabel = LocalizedTexts.Resolve(Strings.Providers.Common.WindowTodayUtc()),
				Scope = accountScope,
				ExpiresAt = expiresAt
			}.WithDerivedPercent());
		}

		if (data.TryGetProperty("effective_budget", out var budget) &&
			budget.ValueKind == JsonValueKind.Object &&
			budget.TryGetProperty("remaining_usd", out var budgetRemainingElement) &&
			budget.TryGetProperty("limit_usd", out var budgetLimitElement) &&
			ProviderHttp.ReadDecimal(budgetRemainingElement) is { } budgetRemaining &&
			ProviderHttp.ReadDecimal(budgetLimitElement) is { } budgetLimit)
		{
			var interval = budget.TryGetProperty("reset_interval", out var intervalElement) && intervalElement.ValueKind == JsonValueKind.String
				? intervalElement.GetString()
				: null;
			var scope = budget.TryGetProperty("scope", out var scopeElement) && scopeElement.ValueKind == JsonValueKind.String
				? scopeElement.GetString()
				: null;
			var resets = budget.TryGetProperty("resets_at", out var resetsElement)
				? ProviderHttp.ReadTimestamp(resetsElement)
				: null;
			metrics.Add(new MetricSnapshot
			{
				Id = "budget.remaining",
				Label = LocalizedTexts.Resolve(Strings.Providers.OpenRouter.BudgetRemaining()),
				Value = budgetRemaining,
				Limit = budgetLimit,
				Unit = "USD",
				Currency = "USD",
				Direction = MetricDirection.Remaining,
				WindowLabel = ResetWindow(interval),
				Scope = scope,
				ResetsAt = resets,
				ExpiresAt = expiresAt
			});
		}

		var inventory = new List<InventoryItem>();
		if (data.TryGetProperty("label", out var labelElement) && labelElement.ValueKind == JsonValueKind.String &&
			labelElement.GetString() is { Length: > 0 } label)
		{
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.ApiKey()), label));
		}

		if (data.TryGetProperty("organization_id", out var organizationElement) && organizationElement.ValueKind == JsonValueKind.String &&
			organizationElement.GetString() is { Length: > 0 } organizationId)
		{
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.Organization()), organizationId));
		}

		if (data.TryGetProperty("workspace_id", out var workspaceElement) && workspaceElement.ValueKind == JsonValueKind.String &&
			workspaceElement.GetString() is { Length: > 0 } workspaceId)
		{
			inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.Workspace()), workspaceId));
		}

		if (data.TryGetProperty("budgets", out var budgets) && budgets.ValueKind == JsonValueKind.Array)
		{
			foreach (var budgetItem in budgets.EnumerateArray())
			{
				if (budgetItem.ValueKind != JsonValueKind.Object)
				{
					continue;
				}

				var scope = budgetItem.TryGetProperty("scope", out var scopeElement) && scopeElement.ValueKind == JsonValueKind.String
					? scopeElement.GetString()
					: null;
				var budgetSpend = budgetItem.TryGetProperty("spend_usd", out var budgetSpendElement) ? ProviderHttp.ReadDecimal(budgetSpendElement) : null;
				var budgetCap = budgetItem.TryGetProperty("limit_usd", out var budgetCapElement) ? ProviderHttp.ReadDecimal(budgetCapElement) : null;
				if (scope is null && budgetSpend is null && budgetCap is null)
				{
					continue;
				}

				var detail = budgetSpend is { } spendValue && budgetCap is { } capValue
					? $"{ProviderHttp.Number(spendValue)} / {ProviderHttp.Number(capValue)} USD"
					: null;
				inventory.Add(new InventoryItem(LocalizedTexts.Resolve(Strings.Inventory.Budget()), scope ?? "-", detail));
			}
		}

		return ProviderUsageResult.Success(metrics, inventory);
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

			var pricing = item.TryGetProperty("pricing", out var pricingElement) && pricingElement.ValueKind == JsonValueKind.Object
				? pricingElement
				: default;
			var notes = new List<string>();
			AddPriceNote(notes, pricing, "prompt", Strings.Providers.Common.ModelInputPrice());
			AddPriceNote(notes, pricing, "completion", Strings.Providers.Common.ModelOutputPrice());

			var context = item.TryGetProperty("context_length", out var contextElement)
				? ProviderHttp.ReadLong(contextElement)
				: null;
			var name = item.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
				? nameElement.GetString()
				: null;
			var type = item.TryGetProperty("architecture", out var architecture) &&
				architecture.ValueKind == JsonValueKind.Object &&
				architecture.TryGetProperty("modality", out var modality) &&
				modality.ValueKind == JsonValueKind.String
					? modality.GetString()
					: null;

			models.Add(new ModelInfo
			{
				Id = id,
				Name = string.IsNullOrWhiteSpace(name) ? null : name,
				Type = type,
				ContextLimit = context,
				Currency = notes.Count > 0 ? "USD" : null,
				Notes = notes
			});
		}

		return ProviderModelsResult.Success(models);
	}

	private static void AddUsage(
		List<MetricSnapshot> metrics,
		JsonElement data,
		string property,
		string id,
		MacroDeck.Localization.LocalizedString label,
		MacroDeck.Localization.LocalizedString window,
		string scope,
		DateTimeOffset? expiresAt)
	{
		if (!data.TryGetProperty(property, out var element) || ProviderHttp.ReadDecimal(element) is not { } value)
		{
			return;
		}

		metrics.Add(new MetricSnapshot
		{
			Id = id,
			Label = LocalizedTexts.Resolve(label),
			Value = value,
			Unit = "USD",
			Currency = "USD",
			Direction = MetricDirection.Used,
			WindowLabel = LocalizedTexts.Resolve(window),
			Scope = scope,
			ExpiresAt = expiresAt
		});
	}

	private static void AddPriceNote(
		List<string> notes,
		JsonElement pricing,
		string property,
		MacroDeck.Localization.LocalizedString kind)
	{
		if (pricing.ValueKind != JsonValueKind.Object)
		{
			return;
		}

		// The provider gives a decimal string; multiplying it into a per-million figure would invent a
		// presentation the provider did not state, so the supplied per-token number is shown as-is.
		var raw = pricing.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
			? element.GetString()
			: null;
		if (string.IsNullOrWhiteSpace(raw))
		{
			return;
		}

		notes.Add(LocalizedTexts.Resolve(Strings.Providers.Common.ModelPricePerToken(
			MacroDeck.Localization.LocalizedText.FromLocalized(kind),
			MacroDeck.Localization.LocalizedText.FromLiteral(raw),
			MacroDeck.Localization.LocalizedText.FromLiteral("USD"))));
	}

	private static string ResetWindow(string? reset)
	{
		return reset switch
		{
			"daily" => LocalizedTexts.Resolve(Strings.Providers.Common.WindowDaily()),
			"weekly" => LocalizedTexts.Resolve(Strings.Providers.Common.WindowWeekly()),
			"monthly" => LocalizedTexts.Resolve(Strings.Providers.Common.WindowMonthly()),
			null => LocalizedTexts.Resolve(Strings.Providers.Common.WindowNoReset()),
			_ => reset
		};
	}
}
