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
