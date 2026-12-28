using System.Net;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using MacroDeck.Plugin.Testing;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class OpenCodeGoProviderTests
{
	private static readonly DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

	private static (OpenCodeGoProvider Provider, StubHandler Handler, ManualTimeProvider Time) Create(Func<HttpRequestMessage, HttpResponseMessage> responder)
	{
		var handler = new StubHandler(responder);
		var time = new ManualTimeProvider(_now);
		return (new OpenCodeGoProvider(new FixedHttpClientFactory(handler), time), handler, time);
	}

	[Test]
	public async Task The_documented_usage_response_becomes_three_meters()
	{
		var (provider, handler, _) = Create(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));
		var connection = Fixtures.OpenCode(Guid.NewGuid());

		var result = await provider.FetchUsageAsync(connection, CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://opencode.ai/inference/go/v1/usage"));
		Assert.That(handler.Requests.Single().Headers.Authorization!.ToString(), Is.EqualTo("Bearer go-key"));
		Assert.That(result.Metrics.Select(metric => metric.Id), Is.EqualTo(new List<string> { "rolling", "weekly", "monthly" }));

		var rolling = result.Metrics[0];
		Assert.Multiple(() =>
		{
			Assert.That(rolling.PercentUsed, Is.EqualTo(30m));
			Assert.That(rolling.PercentIsSupplied, Is.True);
			Assert.That(rolling.Value, Is.Null);
			Assert.That(rolling.Unit, Is.EqualTo("%"));
			Assert.That(rolling.Direction, Is.EqualTo(MetricDirection.Used));
			Assert.That(rolling.ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 11, 21, 15, 0, 0, TimeSpan.Zero)));
			Assert.That(rolling.ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 11, 21, 15, 0, 0, TimeSpan.Zero)));
			Assert.That(rolling.LimitReached, Is.False);
			Assert.That(rolling.ProviderStatus, Is.EqualTo("ok"));
		});

		var weekly = result.Metrics[1];
		Assert.Multiple(() =>
		{
			Assert.That(weekly.PercentUsed, Is.EqualTo(100m));
			Assert.That(weekly.ProviderStatus, Is.EqualTo("rate-limited"));
			Assert.That(weekly.LimitReached, Is.True);
			Assert.That(weekly.ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero)));
		});
	}

	[Test]
	public async Task A_meter_missing_from_the_response_is_omitted_not_zero()
	{
		var (provider, _, _) = Create(_ => StubHandler.Json(HttpStatusCode.OK, """
			{ "usage": { "rolling": { "status": "ok", "percent": 0, "resetsAt": "2026-11-21T15:00:00Z" } } }
			"""));

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(result.Metrics.Select(metric => metric.Id), Is.EqualTo(new List<string> { "rolling" }));
		Assert.That(result.Metrics[0].PercentUsed, Is.EqualTo(0m));
	}

	[Test]
	public async Task An_unknown_meter_with_a_percent_is_kept_with_its_provider_name()
	{
		var (provider, _, _) = Create(_ => StubHandler.Json(HttpStatusCode.OK, """
			{ "usage": { "daily": { "status": "ok", "percent": 12 } } }
			"""));

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Metrics.Single().Id, Is.EqualTo("daily"));
		Assert.That(result.Metrics.Single().PercentUsed, Is.EqualTo(12m));
	}

	[Test]
	public async Task Invalid_credentials_map_to_authentication()
	{
		var (provider, _, _) = Create(_ => StubHandler.Json(HttpStatusCode.Unauthorized, """{ "error": { "message": "Invalid API key" } }"""));

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Succeeded, Is.False);
		Assert.That(result.Failure, Is.EqualTo(FailureCategory.Authentication));
		Assert.That(result.FailureDetail, Is.EqualTo("Invalid API key"));
	}

	[Test]
	public async Task A_key_outside_go_maps_to_entitlement_with_the_documented_message()
	{
		var (provider, _, _) = Create(_ => StubHandler.Json(HttpStatusCode.Forbidden, """
			{ "type": "error", "error": { "type": "EntitlementError", "message": "OpenCode Go subscription required." } }
			"""));

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Failure, Is.EqualTo(FailureCategory.Entitlement));
		Assert.That(result.FailureDetail, Is.EqualTo("OpenCode Go subscription required."));
	}

	[Test]
	public async Task Rate_limiting_keeps_the_retry_after_time()
	{
		var (provider, _, _) = Create(_ => StubHandler.Json(HttpStatusCode.TooManyRequests, "{}", response =>
			response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(90))));

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Failure, Is.EqualTo(FailureCategory.RateLimited));
		Assert.That(result.RetryAfter, Is.EqualTo(_now.AddSeconds(90)));
	}

	[TestCase(HttpStatusCode.NotFound, "EndpointChanged")]
	[TestCase(HttpStatusCode.InternalServerError, "ProviderError")]
	[TestCase(HttpStatusCode.BadRequest, "Rejected")]
	public async Task Http_status_codes_map_to_diagnosis_categories(HttpStatusCode status, string expected)
	{
		var (provider, _, _) = Create(_ => StubHandler.Json(status, "{}"));

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Failure.ToString(), Is.EqualTo(expected));
	}

	[Test]
	public async Task A_redirect_is_an_endpoint_change_and_not_followed()
	{
		var (provider, _, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.Found)
		{
			Headers = { Location = new Uri("https://elsewhere.example/usage") }
		});

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Failure, Is.EqualTo(FailureCategory.EndpointChanged));
		Assert.That(result.FailureDetail, Is.EqualTo("HTTP 302"));
	}

	[Test]
	public async Task A_non_json_success_is_an_invalid_response()
	{
		var (provider, _, _) = Create(_ => StubHandler.Json(HttpStatusCode.OK, "<html>not json</html>"));

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Failure, Is.EqualTo(FailureCategory.InvalidResponse));
	}

	[Test]
	public async Task A_response_without_the_usage_object_is_an_invalid_response()
	{
		var (provider, _, _) = Create(_ => StubHandler.Json(HttpStatusCode.OK, """{ "something": "else" }"""));

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Failure, Is.EqualTo(FailureCategory.InvalidResponse));
		Assert.That(result.FailureDetail, Is.EqualTo("missing-usage"));
	}

	[Test]
	public async Task An_oversize_response_is_rejected()
	{
		var huge = "{\"usage\":{\"rolling\":{\"percent\":30,\"pad\":\"" + new string('x', 1_100_000) + "\"}}}";
		var (provider, _, _) = Create(_ => StubHandler.Json(HttpStatusCode.OK, huge));

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Failure, Is.EqualTo(FailureCategory.InvalidResponse));
		Assert.That(result.FailureDetail, Is.EqualTo("oversize"));
	}

	[Test]
	public async Task A_missing_key_fails_before_any_request()
	{
		var (provider, handler, _) = Create(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid(), key: null), CancellationToken.None);

		Assert.That(result.Failure, Is.EqualTo(FailureCategory.Configuration));
		Assert.That(handler.CallCount, Is.EqualTo(0));
	}

	[Test]
	public async Task A_timeout_maps_to_a_transient_network_failure()
	{
		var handler = new StubHandler(async (_, cancellationToken) =>
		{
			await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
			return StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody);
		});
		var provider = new OpenCodeGoProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider(_now));

		var result = await provider.FetchUsageAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Failure, Is.EqualTo(FailureCategory.Network));
		Assert.That(result.FailureDetail, Is.EqualTo("timeout"));
	}

	[Test]
	public async Task The_models_endpoint_returns_supplied_metadata_only()
	{
		var (provider, handler, _) = Create(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoModelsBody));

		var result = await provider.FetchModelsAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.ToString(), Is.EqualTo("https://opencode.ai/inference/go/v1/models"));
		var model = result.Models.Single();
		Assert.Multiple(() =>
		{
			Assert.That(model.Id, Is.EqualTo("deepseek-v4.1-flash"));
			Assert.That(model.Name, Is.EqualTo("DeepSeek V4.1 Flash 1214"));
			Assert.That(model.ContextLimit, Is.EqualTo(1_000_000));
			Assert.That(model.OutputLimit, Is.EqualTo(384_000));
			Assert.That(model.InputPricePerMillion, Is.EqualTo(0.15m));
			Assert.That(model.OutputPricePerMillion, Is.EqualTo(0.6m));
			Assert.That(model.Currency, Is.EqualTo("USD"));
			Assert.That(model.Allowances.Select(allowance => $"{allowance.Plan}={allowance.Value}"), Is.EqualTo(new List<string> { "Go=100", "Go Plus=200", "Go Teams=105" }));
			Assert.That(model.Notes, Has.Some.Contains("Zero data retention: yes"));
		});
	}

	[Test]
	public async Task Models_without_cost_or_limits_leave_those_fields_null()
	{
		var (provider, _, _) = Create(_ => StubHandler.Json(HttpStatusCode.OK, """{ "data": [ { "id": "bare-model" } ] }"""));

		var result = await provider.FetchModelsAsync(Fixtures.OpenCode(Guid.NewGuid()), CancellationToken.None);

		var model = result.Models.Single();
		Assert.Multiple(() =>
		{
			Assert.That(model.ContextLimit, Is.Null);
			Assert.That(model.InputPricePerMillion, Is.Null);
			Assert.That(model.Currency, Is.Null);
			Assert.That(model.Allowances, Is.Empty);
		});
	}
}
