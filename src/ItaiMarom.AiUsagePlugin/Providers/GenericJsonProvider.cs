using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;

namespace ItaiMarom.AiUsagePlugin.Providers;

internal sealed record GenericPreviewResult(
	bool Succeeded,
	IReadOnlyList<MetricSnapshot> Metrics,
	int ModelCount,
	FailureCategory Failure,
	string? Detail,
	DateTimeOffset? RetryAfter);

/// <summary>
/// The generic HTTP/JSON connector: one user-configured read-only request plus a mapping document.
/// It never logs or stores a response body; only the mapped, extracted values leave a fetch.
/// </summary>
internal sealed class GenericJsonProvider : IUsageProvider, IModelsProvider
{
	public const string ProviderId = "generic";

	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;

	public GenericJsonProvider(IHttpClientFactory httpClientFactory, TimeProvider time)
	{
		_httpClientFactory = httpClientFactory;
		_time = time;
	}

	public string Id => ProviderId;

	public async Task<ProviderUsageResult> FetchUsageAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		var mapping = GenericMapping.TryParse(connection.Setting(GenericKeys.MappingJson), out var mappingError);
		if (mapping is null)
		{
			return ProviderUsageResult.Failed(FailureCategory.Configuration, mappingError ?? "mapping-invalid");
		}

		using var request = BuildRequest(connection, out var error);
		if (request is null)
		{
			return ProviderUsageResult.Failed(FailureCategory.Configuration, error);
		}

		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, readProviderError: false, cancellationToken)
			.ConfigureAwait(false);
		if (!response.Succeeded)
		{
			return ProviderUsageResult.Failed(response.Failure, response.Detail, response.RetryAfter);
		}

		return ProviderUsageResult.Success(mapping.Apply(response.Json!.RootElement));
	}

	public async Task<ProviderModelsResult> FetchModelsAsync(
		ProviderConnection connection,
		CancellationToken cancellationToken)
	{
		var mapping = GenericMapping.TryParse(connection.Setting(GenericKeys.MappingJson), out var mappingError);
		if (mapping is null)
		{
			return ProviderModelsResult.Failed(FailureCategory.Configuration, mappingError ?? "mapping-invalid");
		}

		if (mapping.Models is null)
		{
			return ProviderModelsResult.Success([]);
		}

		using var request = BuildRequest(connection, out var error);
		if (request is null)
		{
			return ProviderModelsResult.Failed(FailureCategory.Configuration, error);
		}

		using var response = await ProviderHttp
			.SendJsonAsync(_httpClientFactory.CreateClient(HttpClientNames.Provider), request, _time, readProviderError: false, cancellationToken)
			.ConfigureAwait(false);
		if (!response.Succeeded)
		{
			return ProviderModelsResult.Failed(response.Failure, response.Detail);
		}

		return ProviderModelsResult.Success(mapping.ApplyModels(response.Json!.RootElement));
	}

	/// <summary>
	/// Runs the configured read-only request once and maps the response, for the config flow's preview
	/// step. Only extracted values and counts are returned; the response body is disposed here.
	/// </summary>
	public static async Task<GenericPreviewResult> PreviewAsync(
		ProviderConnection connection,
		HttpClient client,
		TimeProvider time,
		CancellationToken cancellationToken)
	{
		var mapping = GenericMapping.TryParse(connection.Setting(GenericKeys.MappingJson), out var mappingError);
		if (mapping is null)
		{
			return new GenericPreviewResult(false, [], 0, FailureCategory.Configuration, mappingError, null);
		}

		if (!GenericRequest.TryBuild(connection, out var request, out var error) || request is null)
		{
			return new GenericPreviewResult(false, [], 0, FailureCategory.Configuration, error, null);
		}

		using (request)
		using (var response = await ProviderHttp
			.SendJsonAsync(client, request, time, readProviderError: false, cancellationToken)
			.ConfigureAwait(false))
		{
			if (!response.Succeeded)
			{
				return new GenericPreviewResult(false, [], 0, response.Failure, response.Detail, response.RetryAfter);
			}

			var root = response.Json!.RootElement;
			return new GenericPreviewResult(
				true,
				mapping.Apply(root),
				mapping.Models is null ? 0 : mapping.ApplyModels(root).Count,
				FailureCategory.None,
				null,
				null);
		}
	}

	private static HttpRequestMessage? BuildRequest(ProviderConnection connection, out string? error)
	{
		if (!GenericRequest.TryBuild(connection, out var request, out error))
		{
			return null;
		}

		return request;
	}
}
