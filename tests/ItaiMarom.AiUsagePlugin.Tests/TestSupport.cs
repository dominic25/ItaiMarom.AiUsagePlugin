using System.Net;
using System.Text;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;

namespace ItaiMarom.AiUsagePlugin.Tests;

internal sealed class FixedHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
	public HttpClient CreateClient(string name)
	{
		return new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
	}
}

/// <summary>In-process HTTP handler: records every request and answers from a responder callback.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
	private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
	private readonly object _gate = new();

	public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
		: this((request, _) => Task.FromResult(responder(request)))
	{
	}

	public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
	{
		_responder = responder;
	}

	public List<HttpRequestMessage> Requests { get; } = [];

	public List<string> RequestBodies { get; } = [];

	public int CallCount
	{
		get
		{
			lock (_gate)
			{
				return Requests.Count;
			}
		}
	}

	protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
	{
		string? body = null;
		if (request.Content is not null)
		{
			body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
		}

		lock (_gate)
		{
			Requests.Add(request);
			if (body is not null)
			{
				RequestBodies.Add(body);
			}
		}

		return await _responder(request, cancellationToken).ConfigureAwait(false);
	}

	public static HttpResponseMessage Json(HttpStatusCode status, string json, Action<HttpResponseMessage>? configure = null)
	{
		var response = new HttpResponseMessage(status)
		{
			Content = new StringContent(json, Encoding.UTF8, "application/json")
		};
		configure?.Invoke(response);
		return response;
	}
}

internal static class Fixtures
{
	public const string GoUsageBody = """
		{
		  "usage": {
		    "rolling": { "status": "ok", "percent": 30, "resetsAt": "2026-11-21T15:00:00.000Z" },
		    "weekly": { "status": "rate-limited", "percent": 100, "resetsAt": "2026-11-23T00:00:00.000Z" },
		    "monthly": { "status": "ok", "percent": 50, "resetsAt": "2026-12-01T00:00:00.000Z" }
		  }
		}
		""";

	public const string GoModelsBody = """
		{
		  "object": "list",
		  "data": [
		    {
		      "id": "deepseek-v4.1-flash",
		      "object": "model",
		      "owned_by": "opencode",
		      "name": "DeepSeek V4.1 Flash 1214",
		      "type": "chat",
		      "limit": { "context": 1000000, "output": 384000 },
		      "cost": { "text": { "input": { "price": 0.15 }, "output": { "price": 0.6 } } },
		      "go": { "monthly_usage": { "go": 100, "go-plus": 200, "go-teams": 105 }, "training": false, "zdr": true }
		    }
		  ]
		}
		""";

	public const string OpenRouterKeyBody = """
		{
		  "data": {
		    "label": "sk-or-v1-au7...890",
		    "limit": 100,
		    "limit_reset": "monthly",
		    "limit_remaining": 74.5,
		    "usage": 25.5,
		    "usage_daily": 1.5,
		    "usage_weekly": 8.5,
		    "usage_monthly": 25.5,
		    "byok_usage": 0,
		    "is_free_tier": false,
		    "expires_at": "2027-12-31T23:59:59Z",
		    "organization_id": "org-1",
		    "workspace_id": "ws-1",
		    "free_model_daily_requests": { "used": 12, "limit": 50, "remaining": 38 },
		    "budgets": [
		      { "scope": "member", "limit_usd": 50, "spend_usd": 32.5, "remaining_usd": 17.5, "resets_at": "2026-10-12T00:00:00.000Z" }
		    ],
		    "effective_budget": { "scope": "member", "limit_usd": 50, "spend_usd": 32.5, "remaining_usd": 17.5, "reset_interval": "weekly", "resets_at": "2026-10-12T00:00:00Z" }
		  }
		}
		""";

	public const string DeepSeekBalanceBody = """
		{
		  "is_available": true,
		  "balance_infos": [
		    { "currency": "CNY", "total_balance": "110.00", "granted_balance": "10.00", "topped_up_balance": "100.00" },
		    { "currency": "USD", "total_balance": "15.25", "granted_balance": "0.00", "topped_up_balance": "15.25" }
		  ]
		}
		""";

	public const string OpenRouterModelsBody = """
		{
		  "data": [
		    { "id": "openai/gpt-x", "name": "GPT X", "context_length": 128000, "pricing": { "prompt": "0.000001", "completion": "0.000002" } }
		  ]
		}
		""";

	public const string DeepSeekModelsBody = """
		{ "object": "list", "data": [ { "id": "deepseek-chat", "object": "model", "owned_by": "deepseek" } ] }
		""";

	public const string KimiBalanceBody = """
		{
		  "code": 0,
		  "data": { "available_balance": 49.58894, "voucher_balance": 46.58893, "cash_balance": 3.00001 },
		  "scode": "0x0",
		  "status": true
		}
		""";

	public const string VercelCreditsBody = """
		{
		  "balance": "95.50",
		  "token_pass": {
		    "remaining": "12.34",
		    "resets_at": "2026-12-01T00:00:00.000Z",
		    "window": {
		      "limit": "4.00",
		      "used": "1.25",
		      "started_at": "2026-11-15T12:00:00.000Z",
		      "resets_at": "2026-11-15T17:00:00.000Z"
		    }
		  },
		  "total_used": "4.50"
		}
		""";

	public const string VercelModelsBody = """
		{
		  "object": "list",
		  "data": [
		    {
		      "id": "openai/gpt-x",
		      "name": "GPT X",
		      "context_window": 128000,
		      "max_tokens": 64000,
		      "type": "language",
		      "pricing": { "input": "0.000002", "output": "0.000012" }
		    }
		  ]
		}
		""";

	public const string SyntheticQuotasBody = """
		{
		  "subscription": { "limit": 500, "requests": 33, "renewsAt": "2026-12-23T00:39:26Z" },
		  "search": { "hourly": { "limit": 250, "requests": 5, "renewsAt": "2026-12-22T20:39:26Z" } },
		  "freeToolCalls": { "limit": 1620, "requests": 271, "renewsAt": "2026-12-23T10:17:00Z" },
		  "rollingFiveHourLimit": { "nextTickAt": "2026-12-22T20:45:00Z", "tickPercent": 5, "remaining": 540, "max": 600, "limited": false },
		  "weeklyTokenLimit": {
		    "nextRegenAt": "2026-12-22T20:40:06Z",
		    "percentRemaining": 31.18,
		    "maxCredits": "24.72",
		    "remainingCredits": "7.71",
		    "nextRegenCredits": "0.49"
		  }
		}
		""";

	public const string SyntheticLegacyQuotasBody = """
		{ "subscription": { "limit": 135, "requests": 0, "renewsAt": "2025-09-21T14:36:14.288Z" } }
		""";

	public const string ZaiQuotaBody = """
		{
		  "code": 200,
		  "msg": "Operation successful",
		  "success": true,
		  "data": {
		    "limits": [
		      { "type": "TOKENS_LIMIT", "unit": 3, "number": 5, "percentage": 1, "nextResetTime": 1778753640304 },
		      { "type": "TOKENS_LIMIT", "unit": 6, "number": 1, "percentage": 12, "nextResetTime": 1779792169974 },
		      { "type": "TIME_LIMIT", "unit": 5, "number": 1, "usage": 1000, "currentValue": 50, "remaining": 950, "percentage": 5, "nextResetTime": 1781345721976 }
		    ],
		    "level": "pro"
		  }
		}
		""";

	public const string GroqModelsBody = """
		{
		  "object": "list",
		  "data": [
		    { "id": "llama-3.3-70b-versatile", "object": "model", "owned_by": "Meta", "context_window": 131072, "max_completion_tokens": 32768 }
		  ]
		}
		""";

	public const string MiniMaxUsageBody = """
		{
		  "model_remains": [
		    {
		      "model_name": "general",
		      "current_interval_used_percent": "8%",
		      "current_interval_total_percent": "100%",
		      "current_interval_status": 1,
		      "end_time": 1796731215319,
		      "remains_time": 1553506,
		      "current_weekly_used_percent": "19%",
		      "current_weekly_total_percent": "100%",
		      "current_weekly_status": 2,
		      "weekly_end_time": 1797274352477,
		      "weekly_remains_time": 544690664
		    }
		  ],
		  "base_resp": { "status_code": 0, "status_msg": "success" }
		}
		""";

	public const string MiniMaxAdminBalanceBody = """
		{
		  "group_id": "1900000000000000001",
		  "available_amount": "152.35",
		  "cash_balance": "102.35",
		  "voucher_balance": "20.00",
		  "overdraft_limit": "30.00",
		  "owed_amount": "0.00",
		  "currency": "USD",
		  "balance_as_of": 1793548800
		}
		""";

	public const string MartLlmBalanceBody = """
		{ "object": "balance", "balance_usd": 12.4, "held_usd": 0.35, "available_usd": 12.05 }
		""";

	public const string OpenAiCostsTodayBody = """
		{
		  "object": "page",
		  "data": [
		    {
		      "object": "bucket",
		      "start_time": 1798416000,
		      "end_time": 1798502400,
		      "results": [
		        { "object": "organization.costs.result", "amount": { "value": 1.25, "currency": "usd" }, "line_item": null }
		      ]
		    }
		  ],
		  "has_more": false,
		  "next_page": null
		}
		""";

	public const string OpenAiCostsYesterdayBody = """
		{
		  "object": "page",
		  "data": [
		    {
		      "object": "bucket",
		      "start_time": 1798329600,
		      "end_time": 1798416000,
		      "results": [
		        { "object": "organization.costs.result", "amount": { "value": 0.75, "currency": "usd" }, "line_item": null }
		      ]
		    }
		  ],
		  "has_more": false,
		  "next_page": null
		}
		""";

	public const string OpenAiUsageTodayBody = """
		{
		  "object": "page",
		  "data": [
		    {
		      "object": "bucket",
		      "start_time": 1798416000,
		      "end_time": 1798502400,
		      "results": [
		        { "object": "organization.usage.completions.result", "input_tokens": 1200, "output_tokens": 340, "num_model_requests": 18 }
		      ]
		    }
		  ],
		  "has_more": false,
		  "next_page": null
		}
		""";

	public const string AnthropicCostMonthBody = """
		{
		  "data": [
		    {
		      "starting_at": "2026-12-01T00:00:00Z",
		      "ending_at": "2026-12-28T12:00:00Z",
		      "cost": { "amount": "41280.500000", "currency": "USD", "requests": 140 }
		    }
		  ],
		  "has_more": false,
		  "next_page": null
		}
		""";

	public const string AnthropicUsageMonthBody = """
		{
		  "data": [
		    {
		      "starting_at": "2026-12-01T00:00:00Z",
		      "ending_at": "2026-12-28T12:00:00Z",
		      "usage": { "total_tokens": 5590800, "requests": 4210 }
		    }
		  ],
		  "has_more": false,
		  "next_page": null
		}
		""";

	public const string MistralBudgetBody = """
		{
		  "api_budget": { "usage_percentage": "42.5", "initial_budget": "300", "currency": "USD", "reset_at": "2027-01-01T00:00:00Z", "payg_enabled": false },
		  "vibe_budget": { "usage_percentage": 12, "initial_budget": 100, "currency": "USD", "reset_at": "2027-01-01T00:00:00Z", "payg_enabled": false }
		}
		""";

	public const string XaiValidationBody = """
		{
		  "apiKeyId": "b86ba29d-9f47-4b3a-a6ae-e69432d5f0dc",
		  "teamId": "legacy-team",
		  "scope": "SCOPE_TEAM",
		  "scopeId": "65c1e471-205f-4566-9c5a-07198badf4ce",
		  "name": "Billing reader",
		  "acls": ["team-token:endpoint:GetPrepaidBalance"]
		}
		""";

	public const string XaiBalanceBody = """
		{
		  "changes": [
		    { "teamId": "65c1e471-205f-4566-9c5a-07198badf4ce", "changeOrigin": "PURCHASE", "amount": { "val": "-1000" } }
		  ],
		  "total": { "val": "-2433" }
		}
		""";

	public static ProviderConnection Keyed(string providerId, string? key = "test-key", string name = "Test connection", Guid? id = null)
	{
		return new ProviderConnection
		{
			Id = id ?? Guid.NewGuid(),
			Name = name,
			ProviderId = providerId,
			Secrets = key is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [ConnectionKeys.ApiKey] = key }
		};
	}

	public static ProviderConnection OpenCode(Guid id, string name = "OpenCode Go", string? key = "go-key")
	{
		return new ProviderConnection
		{
			Id = id,
			Name = name,
			ProviderId = OpenCodeGoProvider.ProviderId,
			Secrets = key is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [ConnectionKeys.ApiKey] = key }
		};
	}

	public static ProviderConnection Generic(
		Guid id,
		string url,
		string mappingJson,
		string auth = "none",
		string? secret = null,
		string name = "Generic",
		IReadOnlyDictionary<string, string>? extraSettings = null,
		IReadOnlyDictionary<string, string>? extraSecrets = null)
	{
		var settings = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			[GenericKeys.Url] = url,
			[GenericKeys.Method] = "GET",
			[GenericKeys.Auth] = auth,
			[GenericKeys.MappingJson] = mappingJson
		};
		if (extraSettings is not null)
		{
			foreach (var pair in extraSettings)
			{
				settings[pair.Key] = pair.Value;
			}
		}

		var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
		if (!string.IsNullOrEmpty(secret))
		{
			secrets[GenericKeys.Secret] = secret;
		}

		if (extraSecrets is not null)
		{
			foreach (var pair in extraSecrets)
			{
				secrets[pair.Key] = pair.Value;
			}
		}

		return new ProviderConnection
		{
			Id = id,
			Name = name,
			ProviderId = GenericJsonProvider.ProviderId,
			Settings = settings,
			Secrets = secrets
		};
	}

	public static string Mapping(string metricsJson, string? modelsJson = null)
	{
		return modelsJson is null
			? $$"""{ "version": 1, "metrics": {{metricsJson}} }"""
			: $$"""{ "version": 1, "metrics": {{metricsJson}}, "models": {{modelsJson}} }""";
	}

	public static ConnectionSnapshot Snapshot(
		Guid connectionId,
		ConnectionStatus status,
		params MetricSnapshot[] metrics)
	{
		return new ConnectionSnapshot
		{
			ConnectionId = connectionId,
			ProviderId = OpenCodeGoProvider.ProviderId,
			ConnectionName = "OpenCode Go",
			Status = status,
			FetchedAt = status is ConnectionStatus.Ok or ConnectionStatus.Stale ? DateTimeOffset.UtcNow.AddMinutes(-1) : null,
			AttemptedAt = DateTimeOffset.UtcNow,
			Metrics = metrics
		};
	}

	public static MetricSnapshot PercentMetric(string id = "rolling", string label = "Rolling limit", decimal percent = 30, bool reached = false, DateTimeOffset? resetsAt = null, string? status = "ok")
	{
		return new MetricSnapshot
		{
			Id = id,
			Label = label,
			Unit = "%",
			PercentUsed = percent,
			PercentIsSupplied = true,
			Direction = MetricDirection.Used,
			LimitReached = reached,
			ResetsAt = resetsAt,
			ProviderStatus = status
		};
	}

	public static MetricSnapshot AmountMetric(
		string id,
		decimal value,
		decimal? limit = null,
		string unit = "USD",
		MetricDirection direction = MetricDirection.Used,
		string? window = "Monthly",
		string? scope = "API key")
	{
		return new MetricSnapshot
		{
			Id = id,
			Label = id,
			Value = value,
			Limit = limit,
			Unit = unit,
			Currency = unit == "USD" ? "USD" : null,
			Direction = direction,
			WindowLabel = window,
			Scope = scope
		}.WithDerivedPercent();
	}
}
