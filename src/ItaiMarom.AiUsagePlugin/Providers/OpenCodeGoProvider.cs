using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>
/// OpenCode Go: the reference adapter. Reads the documented usage endpoint with the user's Go key.
/// The usage call is read-only and is not an inference request; the key is sent only to opencode.ai.
/// </summary>
internal sealed class OpenCodeGoProvider : IUsageProvider, IModelsProvider
{
	public const string ProviderId = "opencode-go";

	public const string BaseUrl = "https://opencode.ai/inference/go/v1";

	private static readonly string[] _knownMeters = ["rolling", "weekly", "monthly"];

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public OpenCodeGoProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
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

		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(BaseUrl + "/usage"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, true, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseUsage(response.Json!.RootElement)
			: ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
	}

	public async Task<ProviderModelsResult> FetchModelsAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		using var request = ProviderHttp.JsonRequest(HttpMethod.Get, new Uri(BaseUrl + "/models"));
		if (connection.Secret(ConnectionKeys.ApiKey) is { } key)
		{
			// With a key the list only contains the models the key's workspace can use.
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
		}

		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, false, cancellationToken)
			.ConfigureAwait(false);

		return response.Succeeded
			? ParseModels(response.Json!.RootElement)
			: ProviderModelsResult.Failed(response.Failure, response.Detail);
	}

	internal static ProviderUsageResult ParseUsage(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object ||
			!root.TryGetProperty("usage", out var usage) ||
			usage.ValueKind != JsonValueKind.Object)
		{
			return ProviderUsageResult.Failed(FailureCategory.InvalidResponse, "missing-usage");
		}

		var metrics = new List<MetricSnapshot>();
		foreach (var meter in usage.EnumerateObject())
		{
			if (meter.Value.ValueKind != JsonValueKind.Object ||
				!meter.Value.TryGetProperty("percent", out var percentElement))
			{
				continue;
			}

			var percent = ProviderHttp.ReadDecimal(percentElement);
			if (percent is null or < 0m)
			{
				continue;
			}

			var status = meter.Value.TryGetProperty("status", out var statusElement) &&
				statusElement.ValueKind == JsonValueKind.String
					? statusElement.GetString()
					: null;
			var resetsAt = meter.Value.TryGetProperty("resetsAt", out var resetsElement)
				? ProviderHttp.ReadTimestamp(resetsElement)
				: null;

			var (label, window) = LabelsFor(meter.Name);
			var period = meter.Name switch
			{
				"rolling" => MetricPeriod.RollingFiveHours,
				"weekly" => MetricPeriod.Weekly,
				"monthly" => MetricPeriod.Monthly,
				_ => MetricPeriod.None
			};

			metrics.Add(new MetricSnapshot
			{
				Id = meter.Name,
				Label = label,
				Unit = "%",
				PercentUsed = percent,
				PercentIsSupplied = true,
				Direction = MetricDirection.Used,
				WindowLabel = window,
				Period = period,
				ResetsAt = resetsAt,
				ProviderStatus = status,
				LimitReached = string.Equals(status, "rate-limited", StringComparison.OrdinalIgnoreCase) || percent >= 100m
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

			long? context = null;
			long? output = null;
			if (item.TryGetProperty("limit", out var limit) && limit.ValueKind == JsonValueKind.Object)
			{
				if (limit.TryGetProperty("context", out var contextElement))
				{
					context = ProviderHttp.ReadLong(contextElement);
				}

				if (limit.TryGetProperty("output", out var outputElement))
				{
					output = ProviderHttp.ReadLong(outputElement);
				}
			}

			decimal? inputPrice = null;
			decimal? outputPrice = null;
			if (item.TryGetProperty("cost", out var cost) &&
				cost.ValueKind == JsonValueKind.Object &&
				cost.TryGetProperty("text", out var text) &&
				text.ValueKind == JsonValueKind.Object)
			{
				if (text.TryGetProperty("input", out var input) &&
					input.ValueKind == JsonValueKind.Object &&
					input.TryGetProperty("price", out var inputPriceElement))
				{
					inputPrice = ProviderHttp.ReadDecimal(inputPriceElement);
				}

				if (text.TryGetProperty("output", out var outputCost) &&
					outputCost.ValueKind == JsonValueKind.Object &&
					outputCost.TryGetProperty("price", out var outputPriceElement))
				{
					outputPrice = ProviderHttp.ReadDecimal(outputPriceElement);
				}
			}

			var allowances = new List<ModelAllowance>();
			if (item.TryGetProperty("go", out var go) &&
				go.ValueKind == JsonValueKind.Object &&
				go.TryGetProperty("monthly_usage", out var monthly) &&
				monthly.ValueKind == JsonValueKind.Object)
			{
				foreach (var plan in monthly.EnumerateObject())
				{
					if (ProviderHttp.ReadDecimal(plan.Value) is { } value)
					{
						allowances.Add(new ModelAllowance(PlanName(plan.Name), ProviderHttp.Number(value)));
					}
				}
			}

			var notes = new List<string>();
			if (item.TryGetProperty("go", out var goFlags) && goFlags.ValueKind == JsonValueKind.Object)
			{
				if (goFlags.TryGetProperty("training", out var training) &&
					training.ValueKind is JsonValueKind.True or JsonValueKind.False)
				{
					notes.Add(LocalizedTexts.Resolve(training.GetBoolean()
						? Strings.Providers.OpenCodeGo.ModelTrainsOnRequests()
						: Strings.Providers.OpenCodeGo.ModelDoesNotTrain()));
				}

				if (goFlags.TryGetProperty("zdr", out var zdr) && zdr.ValueKind is JsonValueKind.True or JsonValueKind.False)
				{
					notes.Add(LocalizedTexts.Resolve(zdr.GetBoolean()
						? Strings.Providers.OpenCodeGo.ModelZeroDataRetention()
						: Strings.Providers.OpenCodeGo.ModelKeepsData()));
				}
			}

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
				InputPricePerMillion = inputPrice,
				OutputPricePerMillion = outputPrice,
				Currency = inputPrice is not null || outputPrice is not null ? "USD" : null,
				Allowances = allowances,
				Notes = notes
			});
		}

		return ProviderModelsResult.Success(models);
	}

	private static (string Label, string Window) LabelsFor(string meter)
	{
		return meter switch
		{
			"rolling" => (
				LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.RollingLabel()),
				LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.RollingWindow())),
			"weekly" => (
				LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.WeeklyLabel()),
				LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.WeeklyWindow())),
			"monthly" => (
				LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.MonthlyLabel()),
				LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.MonthlyWindow())),
			_ => (meter, meter)
		};
	}

	private static string PlanName(string plan)
	{
		return plan switch
		{
			"go" => "Go",
			"go-plus" => "Go Plus",
			"go-teams" => "Go Teams",
			_ => plan
		};
	}
}
