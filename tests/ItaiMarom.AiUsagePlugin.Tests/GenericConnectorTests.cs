using System.Net;
using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using MacroDeck.Plugin.Testing;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class JsonPathTests
{
	private static JsonElement Parse(string json)
	{
		return JsonElement.Parse(json);
	}

	[Test]
	public void Dotted_and_bracket_paths_select_properties_and_indexes()
	{
		var root = Parse("""{ "data": { "usage": [10, 20, 30], "odd-key": "x" } }""");

		Assert.That(JsonPath.Select(root, "$.data.usage[1]").Single().GetInt32(), Is.EqualTo(20));
		Assert.That(JsonPath.Select(root, "data.usage[2]").Single().GetInt32(), Is.EqualTo(30));
		Assert.That(JsonPath.Select(root, "$.data['odd-key']").Single().GetString(), Is.EqualTo("x"));
		Assert.That(JsonPath.Select(root, "$.missing.value"), Is.Empty);
		Assert.That(JsonPath.Select(root, "$.data.usage[9]"), Is.Empty);
	}

	[Test]
	public void Wildcards_walk_arrays_and_objects()
	{
		var root = Parse("""{ "items": [ { "cost": 1 }, { "cost": 2.5 }, { "other": 9 } ] }""");

		var costs = JsonPath.Select(root, "$.items[*].cost");

		Assert.That(costs.Select(node => node.GetDouble()), Is.EqualTo(new List<double> { 1d, 2.5d }));
	}

	[TestCase("")]
	[TestCase("$.")]
	[TestCase("$.data[abc]")]
	[TestCase("$.data[")]
	[TestCase("$..data")]
	public void Invalid_paths_are_rejected(string path)
	{
		Assert.That(JsonPath.TryParse(path, out _), Is.False, path);
	}
}

[TestFixture]
public sealed class GenericMappingTests
{
	private static JsonElement Parse(string json)
	{
		return JsonElement.Parse(json);
	}

	[Test]
	public void Sum_and_count_aggregate_over_arrays()
	{
		var mapping = GenericMapping.TryParse(Fixtures.Mapping("""
			[
			  { "id": "cost", "label": "Cost", "path": "$.items[*].cost", "aggregate": "sum", "unit": "USD", "currency": "usd", "window": "Monthly" },
			  { "id": "calls", "label": "Calls", "path": "$.items[*].id", "aggregate": "count", "unit": "requests" }
			]
			"""), out var error)!;

		var metrics = mapping.Apply(Parse("""{ "items": [ { "id": "a", "cost": 1.25 }, { "id": "b", "cost": 2 }, { "id": "c" } ] }"""));

		Assert.That(error, Is.Null);
		Assert.That(metrics.Single(metric => metric.Id == "cost").Value, Is.EqualTo(3.25m));
		Assert.That(metrics.Single(metric => metric.Id == "cost").Currency, Is.EqualTo("USD"));
		Assert.That(metrics.Single(metric => metric.Id == "calls").Value, Is.EqualTo(3m));
	}

	[Test]
	public void A_path_that_does_not_resolve_is_not_supplied_rather_than_zero()
	{
		var mapping = GenericMapping.TryParse(Fixtures.Mapping("""
			[
			  { "id": "balance", "label": "Balance", "path": "$.data.balance", "unit": "USD" },
			  { "id": "empty_sum", "label": "Empty sum", "path": "$.data.items[*].cost", "aggregate": "sum", "unit": "USD" }
			]
			"""), out _)!;

		var metrics = mapping.Apply(Parse("""{ "data": { "other": 1, "items": [] } }"""));

		Assert.That(metrics, Is.Empty);
	}

	[Test]
	public void Zero_is_kept_when_the_provider_really_supplied_zero()
	{
		var mapping = GenericMapping.TryParse(Fixtures.Mapping("""[ { "id": "spend", "path": "$.spend", "unit": "USD" } ]"""), out _)!;

		var metric = mapping.Apply(Parse("""{ "spend": 0 }""")).Single();

		Assert.That(metric.Value, Is.EqualTo(0m));
	}

	[Test]
	public void A_supplied_percentage_is_preferred_over_a_derived_one()
	{
		var mapping = GenericMapping.TryParse(Fixtures.Mapping("""
			[ { "id": "quota", "path": "$.used", "unit": "tokens", "limitPath": "$.limit", "percentPath": "$.used_percent" } ]
			"""), out _)!;

		var metric = mapping.Apply(Parse("""{ "used": 10, "limit": 100, "used_percent": 42 }""")).Single();

		Assert.That(metric.PercentUsed, Is.EqualTo(42m));
		Assert.That(metric.PercentIsSupplied, Is.True);
	}

	[Test]
	public void A_percentage_is_derived_only_from_a_used_value_and_a_limit()
	{
		var mapping = GenericMapping.TryParse(Fixtures.Mapping("""
			[
			  { "id": "used", "path": "$.used", "limitPath": "$.limit", "unit": "USD" },
			  { "id": "remaining", "path": "$.remaining", "limitPath": "$.limit", "unit": "USD", "direction": "remaining" }
			]
			"""), out _)!;

		var metrics = mapping.Apply(Parse("""{ "used": 25, "remaining": 75, "limit": 100 }"""));

		var used = metrics.Single(metric => metric.Id == "used");
		Assert.That(used.PercentUsed, Is.EqualTo(25m));
		Assert.That(used.PercentIsSupplied, Is.False);

		var remaining = metrics.Single(metric => metric.Id == "remaining");
		Assert.That(remaining.PercentUsed, Is.Null);
		Assert.That(remaining.Direction, Is.EqualTo(MetricDirection.Remaining));
	}

	[Test]
	public void A_percent_unit_makes_the_value_a_supplied_percentage()
	{
		var mapping = GenericMapping.TryParse(Fixtures.Mapping("""[ { "id": "used", "path": "$.percent", "unit": "%" } ]"""), out _)!;

		var metric = mapping.Apply(Parse("""{ "percent": 30 }""")).Single();

		Assert.That(metric.PercentUsed, Is.EqualTo(30m));
		Assert.That(metric.PercentIsSupplied, Is.True);
		Assert.That(metric.Value, Is.EqualTo(30m));
	}

	[Test]
	public void Timestamps_and_status_and_limit_reached_flag_are_read()
	{
		var mapping = GenericMapping.TryParse(Fixtures.Mapping("""
			[ { "id": "quota", "path": "$.percent", "unit": "%", "resetsAtPath": "$.resets_at", "expiresAtPath": "$.expires_at", "statusPath": "$.status", "limitReachedPath": "$.exhausted" } ]
			"""), out _)!;

		var metric = mapping.Apply(Parse("""
			{ "percent": 55, "resets_at": "2026-12-01T00:00:00Z", "expires_at": "2027-01-01T00:00:00Z", "status": "ok", "exhausted": true }
			""")).Single();

		Assert.Multiple(() =>
		{
			Assert.That(metric.ResetsAt, Is.EqualTo(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)));
			Assert.That(metric.ExpiresAt, Is.EqualTo(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)));
			Assert.That(metric.ProviderStatus, Is.EqualTo("ok"));
			Assert.That(metric.LimitReached, Is.True);
		});
	}

	[Test]
	public void One_hundred_percent_used_counts_as_limit_reached()
	{
		var mapping = GenericMapping.TryParse(Fixtures.Mapping("""[ { "id": "quota", "path": "$.percent", "unit": "%" } ]"""), out _)!;

		Assert.That(mapping.Apply(Parse("""{ "percent": 100 }""")).Single().LimitReached, Is.True);
		Assert.That(mapping.Apply(Parse("""{ "percent": 99.5 }""")).Single().LimitReached, Is.False);
	}

	[Test]
	public void An_epoch_number_is_read_as_a_timestamp()
	{
		var mapping = GenericMapping.TryParse(Fixtures.Mapping("""[ { "id": "quota", "path": "$.v", "resetsAtPath": "$.reset" } ]"""), out _)!;

		var metric = mapping.Apply(Parse("""{ "v": 1, "reset": 1798761600 }""")).Single();

		Assert.That(metric.ResetsAt, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1798761600)));
	}

	[Test]
	public void Model_mapping_reads_relative_fields_inside_each_item()
	{
		var mapping = GenericMapping.TryParse(Fixtures.Mapping(
			"""[ { "id": "count", "path": "$.models[*].id", "aggregate": "count" } ]""",
			""" { "path": "$.models", "id": "id", "name": "display.name", "contextLimit": "limits.context", "inputPrice": "pricing.input", "currency": "USD" } """), out var error)!;

		var models = mapping.ApplyModels(Parse("""
			{ "models": [
			  { "id": "m1", "display": { "name": "Model One" }, "limits": { "context": 128000 }, "pricing": { "input": 1.5 } },
			  { "name": "no id" }
			] }
			"""));

		Assert.That(error, Is.Null);
		var model = models.Single();
		Assert.Multiple(() =>
		{
			Assert.That(model.Id, Is.EqualTo("m1"));
			Assert.That(model.Name, Is.EqualTo("Model One"));
			Assert.That(model.ContextLimit, Is.EqualTo(128000));
			Assert.That(model.InputPricePerMillion, Is.EqualTo(1.5m));
			Assert.That(model.Currency, Is.EqualTo("USD"));
		});
	}

	[TestCase("""{ "metrics": [] }""", "mapping-metrics-empty")]
	[TestCase("""{ "metrics": [ { "id": "bad id", "path": "$.a" } ] }""", "mapping-id-invalid")]
	[TestCase("""{ "metrics": [ { "id": "a", "path": "$.a" }, { "id": "a", "path": "$.b" } ] }""", "mapping-id-duplicate")]
	[TestCase("""{ "metrics": [ { "id": "a", "path": "not a path" } ] }""", "mapping-path-invalid")]
	[TestCase("""{ "metrics": [ { "id": "a", "path": "$.a", "aggregate": "median" } ] }""", "mapping-aggregate-invalid")]
	[TestCase("""{ "metrics": [ { "id": "a", "path": "$.a", "direction": "sideways" } ] }""", "mapping-direction-invalid")]
	[TestCase("""{ "metrics": [ { "id": "a", "path": "$.a", "limit": -1 } ] }""", "mapping-limit-invalid")]
	public void Invalid_mappings_are_rejected_with_a_reason(string json, string expected)
	{
		Assert.That(GenericMapping.TryParse(json, out var error), Is.Null);
		Assert.That(error, Is.EqualTo(expected));
	}

	[Test]
	public void The_guided_fields_build_the_mapping_document()
	{
		var fields = new Dictionary<string, string?>
		{
			[GenericKeys.MetricId] = "balance",
			[GenericKeys.MetricLabel] = "Balance",
			[GenericKeys.MetricPath] = "$.data.balance",
			[GenericKeys.MetricAggregate] = "first",
			[GenericKeys.MetricUnit] = "USD",
			[GenericKeys.MetricDirection] = "remaining",
			[GenericKeys.MetricLimitPath] = "$.data.limit",
			[GenericKeys.MoreMetricsJson] = """[ { "id": "spend", "path": "$.data.spend" } ]""",
			[GenericKeys.ModelsJson] = """{ "path": "$.data.models" }"""
		};

		var document = GenericMapping.BuildDocument(fields, out var error)!.Dump();

		Assert.That(error, Is.Null);
		Assert.That(GenericMapping.TryParse(document, out _)!.Metrics.Select(metric => metric.Id), Is.EqualTo(new List<string> { "balance", "spend" }));
	}

	[Test]
	public void Custom_links_must_be_label_to_http_url_objects()
	{
		Assert.That(GenericMapping.ParseLinks("""{ "Dashboard": "https://example.com/usage" }""", out var valid), Has.Count.EqualTo(1));
		Assert.That(valid, Is.True);

		GenericMapping.ParseLinks("""{ "Bad": "javascript:alert(1)" }""", out valid);
		Assert.That(valid, Is.False);

		GenericMapping.ParseLinks("""{ "Bad": "https://user:pass@example.com/" }""", out valid);
		Assert.That(valid, Is.False);
	}
}

internal static class JsonTestExtensions
{
	public static string Dump(this string json)
	{
		using var document = JsonDocument.Parse(json);
		return document.RootElement.GetRawText();
	}
}

[TestFixture]
public sealed class GenericRequestTests
{
	private static ProviderConnection Connection(
		string url,
		string auth = "none",
		string? secret = null,
		Dictionary<string, string>? settings = null,
		Dictionary<string, string>? secrets = null)
	{
		var allSettings = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			[GenericKeys.Url] = url,
			[GenericKeys.Auth] = auth
		};
		if (settings is not null)
		{
			foreach (var pair in settings)
			{
				allSettings[pair.Key] = pair.Value;
			}
		}

		var allSecrets = new Dictionary<string, string>(StringComparer.Ordinal);
		if (secret is not null)
		{
			allSecrets[GenericKeys.Secret] = secret;
		}

		if (secrets is not null)
		{
			foreach (var pair in secrets)
			{
				allSecrets[pair.Key] = pair.Value;
			}
		}

		return new ProviderConnection
		{
			Id = Guid.NewGuid(),
			Name = "test",
			ProviderId = GenericJsonProvider.ProviderId,
			Settings = allSettings,
			Secrets = allSecrets
		};
	}

	[TestCase("https://api.example.com/usage", false, true)]
	[TestCase("http://127.0.0.1:8080/usage", false, true)]
	[TestCase("http://localhost:8080/usage", false, true)]
	[TestCase("http://api.example.com/usage", false, false)]
	[TestCase("http://api.example.com/usage", true, true)]
	[TestCase("ftp://api.example.com/usage", true, false)]
	[TestCase("https://user:pass@api.example.com/usage", true, false)]
	[TestCase("not a url", true, false)]
	[TestCase("", false, false)]
	public void Urls_are_scheme_checked_and_plain_http_needs_loopback_or_explicit_consent(string url, bool allowInsecure, bool expected)
	{
		var ok = GenericRequest.ValidateUrl(url, allowInsecure, out _, out var error);
		Assert.That(ok, Is.EqualTo(expected), error);
	}

	[Test]
	public void Plain_http_to_a_remote_host_needs_the_explicit_flag()
	{
		var refused = Connection("http://api.example.com/usage");
		Assert.That(GenericRequest.TryBuild(refused, out var request, out var error), Is.False);
		Assert.That(error, Is.EqualTo("url-insecure"));
		Assert.That(request, Is.Null);

		var allowed = Connection("http://api.example.com/usage", settings: new() { [GenericKeys.AllowInsecureHttp] = "true" });
		Assert.That(GenericRequest.TryBuild(allowed, out var allowedRequest, out _), Is.True);
		allowedRequest!.Dispose();
	}

	[Test]
	public void Bearer_auth_adds_the_authorization_header_and_no_url_secret()
	{
		Assert.That(GenericRequest.TryBuild(Connection("https://api.example.com/usage", "bearer", "tok-123"), out var request, out _), Is.True);
		using (request)
		{
			Assert.That(request!.Headers.Authorization!.Scheme, Is.EqualTo("Bearer"));
			Assert.That(request.Headers.Authorization.Parameter, Is.EqualTo("tok-123"));
			Assert.That(request.RequestUri!.Query, Is.Empty);
		}
	}

	[Test]
	public void Api_key_header_and_custom_header_use_the_configured_name()
	{
		using var apiKey = Build("https://api.example.com/usage", "header", "secret-1", new() { [GenericKeys.HeaderName] = "X-Api-Key" });
		Assert.That(apiKey.Headers.GetValues("X-Api-Key").Single(), Is.EqualTo("secret-1"));

		using var custom = Build("https://api.example.com/usage", "custom", "Token abc", new() { [GenericKeys.HeaderName] = "Authorization" });
		Assert.That(custom.Headers.GetValues("Authorization").Single(), Is.EqualTo("Token abc"));
	}

	[Test]
	public void Query_auth_replaces_an_existing_parameter_and_keeps_the_others()
	{
		using var request = Build("https://api.example.com/usage?key=old&window=month", "query", "new key", new() { [GenericKeys.QueryParam] = "key" });

		Assert.That(request.RequestUri!.Query, Does.Not.Contain("old"));
		Assert.That(request.RequestUri.Query, Does.Contain("key=new%20key"));
		Assert.That(request.RequestUri.Query, Does.Contain("window=month"));
	}

	[Test]
	public void Basic_auth_encodes_username_and_password()
	{
		using var request = Build("https://api.example.com/usage", "basic", "pa:ss", new() { [GenericKeys.Username] = "user" });

		Assert.That(request.Headers.Authorization!.Scheme, Is.EqualTo("Basic"));
		Assert.That(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization.Parameter!)), Is.EqualTo("user:pa:ss"));
	}

	[Test]
	public void Cookie_auth_is_not_offered_or_accepted()
	{
		Assert.That(GenericKeys.AuthTypes, Does.Not.Contain("cookie"));
		var connection = Connection("https://api.example.com/usage", "cookie", "session=abc; theme=dark");
		Assert.That(GenericRequest.TryBuild(connection, out var request, out var error), Is.False);
		Assert.That(request, Is.Null);
		Assert.That(error, Is.EqualTo("auth-invalid"));
	}

	[Test]
	public void Cookie_is_rejected_as_an_auth_header_name()
	{
		foreach (var auth in new[] { "header", "custom" })
		{
			foreach (var headerName in new[] { "Cookie", "cookie", " Cookie " })
			{
				var connection = Connection(
					"https://api.example.com/usage",
					auth,
					"session=abc",
					new() { [GenericKeys.HeaderName] = headerName });
				Assert.That(GenericRequest.TryBuild(connection, out var request, out var error), Is.False, $"{auth}:{headerName}");
				Assert.That(request, Is.Null, $"{auth}:{headerName}");
				Assert.That(error, Is.EqualTo("header-invalid"), $"{auth}:{headerName}");
			}
		}
	}

	[Test]
	public void Legacy_cookie_extra_headers_are_not_sent()
	{
		using var request = Build(
			"https://api.example.com/usage",
			"bearer",
			"tok",
			secrets: new()
			{
				[GenericKeys.ExtraSecretHeaders] = """{ "Cookie": "session=abc", "X-Session-Token": "sess" }"""
			});

		Assert.That(request.Headers.Contains("Cookie"), Is.False);
		Assert.That(request.Headers.GetValues("X-Session-Token").Single(), Is.EqualTo("sess"));
	}

	[Test]
	public void Extra_secret_headers_and_query_parameters_are_applied()
	{
		using var request = Build(
			"https://api.example.com/usage",
			"bearer",
			"tok",
			new() { [GenericKeys.HeadersJson] = """{ "Accept": "application/json", "X-Title": "hub" }""" },
			new()
			{
				[GenericKeys.ExtraSecretHeaders] = """{ "X-Session-Token": "sess" }""",
				[GenericKeys.ExtraQueryParams] = """{ "api_key": "q-secret" }"""
			});

		Assert.That(request.Headers.GetValues("X-Session-Token").Single(), Is.EqualTo("sess"));
		Assert.That(request.RequestUri!.Query, Does.Contain("api_key=q-secret"));
	}

	[Test]
	public void Credential_looking_plain_headers_are_rejected()
	{
		foreach (var name in new[] { "Authorization", "Cookie", "X-Api-Key", "x-session-token" })
		{
			var connection = Connection("https://api.example.com/usage", settings: new()
			{
				[GenericKeys.HeadersJson] = $$"""{ "{{name}}": "leak" }"""
			});
			Assert.That(GenericRequest.TryBuild(connection, out _, out var error), Is.False, name);
			Assert.That(error, Is.EqualTo("headers-invalid"), name);
		}
	}

	[Test]
	public void Control_characters_in_plain_headers_secrets_or_extra_headers_are_rejected()
	{
		Assert.That(GenericRequest.TryParsePlainHeaders("""{ "X-Test": "a\r\nX-Evil: 1" }""", out _, out var error), Is.False);
		Assert.That(error, Is.EqualTo("headers-invalid"));

		var badSecret = Connection("https://api.example.com/usage", "header", secret: "a\r\nX-Evil: 1", settings: new()
		{
			[GenericKeys.HeaderName] = "X-Key"
		});
		Assert.That(GenericRequest.TryBuild(badSecret, out _, out error), Is.False);
		Assert.That(error, Is.EqualTo("auth-invalid"));

		var badExtra = Connection("https://api.example.com/usage", "bearer", "tok", secrets: new()
		{
			[GenericKeys.ExtraSecretHeaders] = """{ "X-Token": "a\r\nX-Evil: 1" }"""
		});
		Assert.That(GenericRequest.TryBuild(badExtra, out _, out error), Is.False);
		Assert.That(error, Is.EqualTo("headers-invalid"));
	}

	[Test]
	public void A_post_body_is_sent_with_the_content_type()
	{
		var connection = Connection("https://api.example.com/usage", settings: new()
		{
			[GenericKeys.Method] = "POST",
			[GenericKeys.Body] = """{ "query": "usage" }""",
			[GenericKeys.HeadersJson] = """{ "Content-Type": "application/json" }"""
		});

		Assert.That(GenericRequest.TryBuild(connection, out var request, out _), Is.True);
		using (request)
		{
			Assert.That(request!.Method, Is.EqualTo(HttpMethod.Post));
			Assert.That(request.Content, Is.Not.Null);
			Assert.That(request.Content!.Headers.ContentType!.MediaType, Is.EqualTo("application/json"));
		}
	}

	[Test]
	public void Missing_auth_material_is_reported_without_a_request()
	{
		Assert.That(GenericRequest.TryBuild(Connection("https://api.example.com/usage", "bearer", secret: null), out _, out var error), Is.False);
		Assert.That(error, Is.EqualTo("auth-incomplete"));
	}

	private static HttpRequestMessage Build(
		string url,
		string auth,
		string secret,
		Dictionary<string, string>? settings = null,
		Dictionary<string, string>? secrets = null)
	{
		Assert.That(GenericRequest.TryBuild(Connection(url, auth, secret, settings, secrets), out var request, out var error), Is.True, error);
		return request!;
	}
}

[TestFixture]
public sealed class GenericJsonProviderTests
{
	[Test]
	public async Task A_configured_request_is_sent_with_auth_and_mapped_to_metrics()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, """
			{ "data": { "balance": 12.5, "limit": 50, "items": [ { "cost": 1 }, { "cost": 2 } ], "resets_at": "2026-12-01T00:00:00Z" } }
			"""));
		var provider = new GenericJsonProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider());
		var connection = Fixtures.Generic(
			Guid.NewGuid(),
			"https://api.example.com/usage?window=month",
			Fixtures.Mapping("""
			[
			  { "id": "balance", "label": "Balance", "path": "$.data.balance", "limitPath": "$.data.limit", "unit": "USD", "resetsAtPath": "$.data.resets_at" },
			  { "id": "spend", "label": "Spend", "path": "$.data.items[*].cost", "aggregate": "sum", "unit": "USD", "resetsAtPath": "$.data.resets_at" }
			]
			"""),
			auth: "bearer",
			secret: "tok");

		var result = await provider.FetchUsageAsync(connection, CancellationToken.None);

		Assert.That(result.Succeeded, Is.True);
		var request = handler.Requests.Single();
		Assert.That(request.RequestUri!.ToString(), Is.EqualTo("https://api.example.com/usage?window=month"));
		Assert.That(request.Headers.Authorization!.ToString(), Is.EqualTo("Bearer tok"));
		var balance = result.Metrics.Single(metric => metric.Id == "balance");
		Assert.That(balance.Value, Is.EqualTo(12.5m));
		Assert.That(balance.Limit, Is.EqualTo(50m));
		Assert.That(balance.PercentUsed, Is.EqualTo(25m));
		Assert.That(result.Metrics.Single(metric => metric.Id == "spend").Value, Is.EqualTo(3m));
	}

	[Test]
	public async Task A_redirect_is_reported_as_an_endpoint_change_without_following_it()
	{
		var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Redirect)
		{
			Headers = { Location = new Uri("https://other.example/steal") }
		});
		var provider = new GenericJsonProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider());
		var connection = Fixtures.Generic(
			Guid.NewGuid(),
			"https://api.example.com/usage",
			Fixtures.Mapping("""[ { "id": "a", "path": "$.a" } ]"""),
			"bearer",
			"tok");

		var result = await provider.FetchUsageAsync(connection, CancellationToken.None);

		Assert.That(result.Failure, Is.EqualTo(FailureCategory.EndpointChanged));
		Assert.That(handler.CallCount, Is.EqualTo(1));
	}

	[TestCase(HttpStatusCode.Unauthorized, "Authentication")]
	[TestCase(HttpStatusCode.Forbidden, "Entitlement")]
	[TestCase(HttpStatusCode.NotFound, "EndpointChanged")]
	[TestCase(HttpStatusCode.TooManyRequests, "RateLimited")]
	[TestCase(HttpStatusCode.InternalServerError, "ProviderError")]
	public async Task Error_statuses_map_to_categories_without_exposing_the_body(HttpStatusCode status, string expected)
	{
		var handler = new StubHandler(_ => StubHandler.Json(status, """{ "error": "secret detail from body" }"""));
		var provider = new GenericJsonProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider());
		var connection = Fixtures.Generic(Guid.NewGuid(), "https://api.example.com/usage", Fixtures.Mapping("""[ { "id": "a", "path": "$.a" } ]"""));

		var result = await provider.FetchUsageAsync(connection, CancellationToken.None);

		Assert.That(result.Failure.ToString(), Is.EqualTo(expected));
		Assert.That(result.FailureDetail, Is.EqualTo($"HTTP {(int)status}"));
	}

	[Test]
	public async Task A_non_json_response_is_an_invalid_response()
	{
		var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>login</html>") });
		var provider = new GenericJsonProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider());
		var connection = Fixtures.Generic(Guid.NewGuid(), "https://api.example.com/usage", Fixtures.Mapping("""[ { "id": "a", "path": "$.a" } ]"""));

		var result = await provider.FetchUsageAsync(connection, CancellationToken.None);

		Assert.That(result.Failure, Is.EqualTo(FailureCategory.InvalidResponse));
		Assert.That(result.FailureDetail, Is.EqualTo("invalid-json"));
	}

	[Test]
	public async Task Models_are_fetched_only_when_a_models_mapping_is_saved()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, """
			{ "data": [ { "id": "m1" } ] }
			"""));
		var provider = new GenericJsonProvider(new FixedHttpClientFactory(handler), new ManualTimeProvider());
		var without = Fixtures.Generic(Guid.NewGuid(), "https://api.example.com/usage", Fixtures.Mapping("""[ { "id": "a", "path": "$.data" } ]"""));
		var with = Fixtures.Generic(Guid.NewGuid(), "https://api.example.com/usage", Fixtures.Mapping(
			"""[ { "id": "a", "path": "$.data" } ]""",
			"""{ "path": "$.data", "id": "id" }"""));

		var none = await provider.FetchModelsAsync(without, CancellationToken.None);
		var mapped = await provider.FetchModelsAsync(with, CancellationToken.None);

		Assert.That(none.Succeeded, Is.True);
		Assert.That(none.Models, Is.Empty);
		Assert.That(handler.CallCount, Is.EqualTo(1));
		Assert.That(mapped.Models.Single().Id, Is.EqualTo("m1"));
	}

	[Test]
	public async Task The_preview_reads_metrics_and_model_count_in_one_request()
	{
		var handler = new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, """
			{ "data": [ { "id": "m1", "value": 5 }, { "id": "m2", "value": 7 } ] }
			"""));
		var connection = Fixtures.Generic(Guid.NewGuid(), "https://api.example.com/usage", Fixtures.Mapping(
			"""[ { "id": "total", "path": "$.data[*].value", "aggregate": "sum", "unit": "requests" } ]""",
			"""{ "path": "$.data", "id": "id" }"""));

		var preview = await GenericJsonProvider.PreviewAsync(connection, new FixedHttpClientFactory(handler).CreateClient("x"), new ManualTimeProvider(), CancellationToken.None);

		Assert.That(preview.Succeeded, Is.True);
		Assert.That(handler.CallCount, Is.EqualTo(1));
		Assert.That(preview.Metrics.Single().Value, Is.EqualTo(12m));
		Assert.That(preview.ModelCount, Is.EqualTo(2));
	}
}

[TestFixture]
public sealed class CurlImportParserTests
{
	[Test]
	public void A_bearer_header_becomes_the_encrypted_bearer_secret_and_leaves_the_headers()
	{
		var paste = """
			curl 'https://api.example.com/v1/usage?window=month' \
			  -H 'accept: application/json' \
			  -H 'authorization: Bearer sk-secret-token' \
			  -H 'x-title: My App' \
			  --compressed
			""";

		Assert.That(CurlImportParser.TryParse(paste, out var import, out var error), Is.True, error);
		Assert.Multiple(() =>
		{
			Assert.That(import!.Url, Is.EqualTo("https://api.example.com/v1/usage?window=month"));
			Assert.That(import.Method, Is.EqualTo("GET"));
			Assert.That(import.Auth, Is.EqualTo("bearer"));
			Assert.That(import.Secret, Is.EqualTo("sk-secret-token"));
			Assert.That(import.ExtraSecretHeadersJson, Is.Null);
			Assert.That(import.HeadersJson, Does.Contain("accept"));
			Assert.That(import.HeadersJson, Does.Contain("x-title"));
			Assert.That(import.HeadersJson, Does.Not.Contain("sk-secret-token"));
		});
	}

	[Test]
	public void An_api_key_header_becomes_a_header_auth_secret_and_other_secret_headers_stay_encrypted()
	{
		var paste = """
			curl 'https://api.example.com/usage' -H 'x-api-key: key-123' -H 'x-session-token: sess-456' -H 'accept: application/json'
			""";

		Assert.That(CurlImportParser.TryParse(paste, out var import, out _), Is.True);
		Assert.Multiple(() =>
		{
			Assert.That(import!.Auth, Is.EqualTo("header"));
			Assert.That(import.HeaderName, Is.EqualTo("x-api-key"));
			Assert.That(import.Secret, Is.EqualTo("key-123"));
			Assert.That(import.ExtraSecretHeadersJson, Does.Contain("sess-456"));
			Assert.That(import.HeadersJson, Does.Not.Contain("key-123"));
			Assert.That(import.HeadersJson, Does.Not.Contain("sess-456"));
		});
	}

	[Test]
	public void Cookie_flags_and_headers_are_ignored_in_curl_pastes()
	{
		var paste = "curl 'https://api.example.com/usage' -b 'session=abc; theme=dark' -H 'cookie: other=1' -H 'accept: application/json'";

		Assert.That(CurlImportParser.TryParse(paste, out var import, out _), Is.True);
		Assert.Multiple(() =>
		{
			Assert.That(import!.Auth, Is.EqualTo("none"));
			Assert.That(import.Secret, Is.Null);
			Assert.That(import.ExtraSecretHeadersJson, Is.Null);
			Assert.That(import.HeadersJson, Does.Contain("accept"));
			Assert.That(import.HeadersJson, Does.Not.Contain("session"));
			Assert.That(import.HeadersJson, Does.Not.Contain("other=1"));
			Assert.That(import.HeadersJson, Does.Not.Contain("cookie"));
		});
	}

	[Test]
	public void A_credential_query_parameter_moves_into_the_query_auth_and_off_the_url()
	{
		var paste = "curl 'https://api.example.com/usage?key=abc123&window=month'";

		Assert.That(CurlImportParser.TryParse(paste, out var import, out _), Is.True);
		Assert.Multiple(() =>
		{
			Assert.That(import!.Auth, Is.EqualTo("query"));
			Assert.That(import.QueryParam, Is.EqualTo("key"));
			Assert.That(import.Secret, Is.EqualTo("abc123"));
			Assert.That(import.Url, Is.EqualTo("https://api.example.com/usage?window=month"));
			Assert.That(import.Url, Does.Not.Contain("abc123"));
		});
	}

	[Test]
	public void Basic_auth_from_user_flag_or_url_userinfo_is_decoded()
	{
		Assert.That(CurlImportParser.TryParse("curl https://api.example.com/usage -u 'alice:s3cret'", out var fromFlag, out _), Is.True);
		Assert.That(fromFlag!.Auth, Is.EqualTo("basic"));
		Assert.That(fromFlag.Username, Is.EqualTo("alice"));
		Assert.That(fromFlag.Secret, Is.EqualTo("s3cret"));

		Assert.That(CurlImportParser.TryParse("curl 'https://alice:s3cret@api.example.com/usage'", out var fromUrl, out _), Is.True);
		Assert.That(fromUrl!.Auth, Is.EqualTo("basic"));
		Assert.That(fromUrl.Username, Is.EqualTo("alice"));
		Assert.That(fromUrl.Secret, Is.EqualTo("s3cret"));
		Assert.That(fromUrl.Url, Is.EqualTo("https://api.example.com/usage"));
	}

	[Test]
	public void Post_data_becomes_a_post_body()
	{
		var paste = """curl 'https://api.example.com/graphql' -H 'content-type: application/json' --data-raw '{"query":"usage"}'""";

		Assert.That(CurlImportParser.TryParse(paste, out var import, out _), Is.True);
		Assert.That(import!.Method, Is.EqualTo("POST"));
		Assert.That(import.Body, Is.EqualTo("""{"query":"usage"}"""));
		Assert.That(import.HeadersJson, Does.Contain("content-type"));
	}

	[Test]
	public void Ansi_c_quoted_headers_and_cmd_line_continuations_are_understood()
	{
		var paste = "curl.exe \"https://api.example.com/usage\" ^\n  -H $'accept: application/json' ^\n  -H $'authorization: Bearer tok\\'en'";

		Assert.That(CurlImportParser.TryParse(paste, out var import, out var error), Is.True, error);
		Assert.That(import!.Auth, Is.EqualTo("bearer"));
		Assert.That(import.Secret, Is.EqualTo("tok'en"));
		Assert.That(import.HeadersJson, Does.Contain("accept"));
	}

	[TestCase("")]
	[TestCase("not a curl command")]
	[TestCase("curl -H 'accept: application/json'")]
	[TestCase("curl 'ftp://example.com/file'")]
	public void Unusable_pastes_are_refused_without_echoing_them(string paste)
	{
		Assert.That(CurlImportParser.TryParse(paste, out var import, out var error), Is.False);
		Assert.That(import, Is.Null);
		Assert.That(error, Is.Not.Null);
	}
}
