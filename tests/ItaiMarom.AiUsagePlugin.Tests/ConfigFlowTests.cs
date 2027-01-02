using System.Net;
using ItaiMarom.AiUsagePlugin.ConfigFlow;
using ItaiMarom.AiUsagePlugin.Providers;
using MacroDeck.Plugin.Testing;
using MacroDeck.Sdk.ConfigFlow;
using MacroDeck.Sdk.Http;
using NUnit.Framework;
using Serilog;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class ConfigFlowTests
{
	private static readonly ILogger _logger = new LoggerConfiguration().CreateLogger();

	private static (UsageConfigFlow Flow, StubHandler Handler) CreateFlow(Func<HttpRequestMessage, HttpResponseMessage> responder)
	{
		var handler = new StubHandler(responder);
		var factory = new FixedHttpClientFactory(handler);
		var time = new ManualTimeProvider();
		var registry = ProviderRegistry.CreateDefault(factory, time);
		return (new UsageConfigFlow(registry, factory, time, _logger), handler);
	}

	private static Task<ConfigFlowResult> SubmitAsync(UsageConfigFlow flow, string stepId, params (string Key, object? Value)[] input)
	{
		var dictionary = new Dictionary<string, object?>(StringComparer.Ordinal);
		foreach (var (key, value) in input)
		{
			dictionary[key] = value;
		}

		return flow.SubmitAsync(stepId, dictionary, new StubContext(), CancellationToken.None);
	}

	private static async Task<ConfigFlowResult> StartAsync(UsageConfigFlow flow)
	{
		return await flow.StartAsync(new StubContext(), CancellationToken.None);
	}

	/// <summary>Picks the provider group on the first step and, when the provider has several methods, the sign-in method on the second step.</summary>
	private static async Task<ConfigFlowResult> ChooseProviderAsync(UsageConfigFlow flow, string providerId)
	{
		var groupId = providerId switch
		{
			AnthropicProvider.ProviderId or ClaudeCliProvider.ProviderId => ProviderGroups.ClaudeId,
			OpenAiProvider.ProviderId or CodexCliProvider.ProviderId => ProviderGroups.OpenAiId,
			XaiProvider.ProviderId or GrokCliProvider.ProviderId => ProviderGroups.XaiId,
			AntigravityProvider.ProviderId => ProviderGroups.GoogleGeminiId,
			MiniMaxProvider.ProviderId or MiniMaxAdminProvider.ProviderId => ProviderGroups.MiniMaxId,
			ZaiProvider.GlobalProviderId or ZaiProvider.ChinaProviderId => ProviderGroups.ZaiId,
			_ => providerId
		};
		var groupStep = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, groupId));
		if (groupStep.NextStep?.StepId != UsageConfigFlow.SignInStep)
		{
			return groupStep;
		}

		return await SubmitAsync(flow, UsageConfigFlow.SignInStep, (ConnectionKeys.Provider, providerId));
	}

	[OneTimeTearDown]
	public void DisposeLogger()
	{
		(_logger as IDisposable)?.Dispose();
	}

	// ----- provider picker and key-based providers -----

	[Test]
	public async Task The_first_step_offers_providers_and_the_second_offers_their_sign_in_methods()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));

		var result = await StartAsync(flow);

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Step));
		Assert.That(result.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.ProviderStep));
		var groups = result.NextStep.Fields.Single(field => field.Name == ConnectionKeys.ProviderGroup);
		var values = groups.Options!.Select(option => option.Value).ToList();
		Assert.That(values.Take(2), Is.EqualTo(new[] { OpenCodeGoProvider.ProviderId, GenericJsonProvider.ProviderId }), "live-tested providers stay first");
		Assert.That(values, Does.Contain(ProviderGroups.ClaudeId));
		Assert.That(values, Does.Contain(ProviderGroups.OpenAiId));
		Assert.That(values, Does.Contain(ProviderGroups.GoogleGeminiId));
		Assert.That(values, Does.Contain(ProviderGroups.XaiId));
		Assert.That(values, Does.Contain(ProviderGroups.MiniMaxId));
		Assert.That(values, Does.Contain(ProviderGroups.ZaiId));
		Assert.That(values, Does.Not.Contain("claude-code"), "removed sign-in adapters are not listed as providers");
		Assert.That(values, Does.Not.Contain("gemini-cli"));
		Assert.That(values, Does.Not.Contain("github-copilot"));
		Assert.That(values, Does.Not.Contain("claude-web"));
		Assert.That(values, Does.Not.Contain("chatgpt-web"));
		Assert.That(values.Count, Is.EqualTo(17));
	}

	[Test]
	public async Task Choosing_a_provider_then_a_sign_in_method_reaches_the_matching_account_form()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));

		var claudeGroup = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, ProviderGroups.ClaudeId));
		Assert.That(claudeGroup.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.SignInStep));
		var methodField = claudeGroup.NextStep.Fields.Single(field => field.Name == ConnectionKeys.Provider);
		Assert.That(methodField.Options!.Select(option => option.Value),
			Is.EqualTo(new[] { AnthropicProvider.ProviderId, ClaudeCliProvider.ProviderId }));
		Assert.Multiple(() =>
		{
			foreach (var option in methodField.Options!)
			{
				var label = LocalizedTexts.Resolve(option.Label!);
				Assert.That(label, Does.Not.Contain("{label}"), option.Value);
				Assert.That(label, Does.EndWith("(experimental)"), option.Value);
				Assert.That(label, Does.Not.Contain("experimental) ("), option.Value);
			}

			Assert.That(LocalizedTexts.Resolve(claudeGroup.NextStep.Description!), Does.Not.Contain("{provider}"));
			Assert.That(LocalizedTexts.Resolve(claudeGroup.NextStep.Description!), Does.Contain("Claude (Anthropic)"));
		});

		var wrongMethod = await SubmitAsync(flow, UsageConfigFlow.SignInStep, (ConnectionKeys.Provider, OpenAiProvider.ProviderId));
		Assert.That(wrongMethod.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(wrongMethod.FieldErrors, Does.ContainKey(ConnectionKeys.Provider), "a method from another provider is refused");

		var claudeCli = await SubmitAsync(flow, UsageConfigFlow.SignInStep, (ConnectionKeys.Provider, ClaudeCliProvider.ProviderId));
		Assert.That(claudeCli.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep));
		Assert.That(claudeCli.NextStep.Fields.Select(field => field.Name), Is.EquivalentTo(new List<string> { "name", "consent" }), "a local CLI usage cache asks for no secret, only consent");
		var claudeInstructions = claudeCli.NextStep.Instructions!.Select(instruction => LocalizedTexts.Resolve(instruction.Text)).ToList();
		Assert.That(claudeInstructions, Has.Some.Contains("Why:"));
		Assert.That(claudeInstructions, Has.Some.Contains("Discord"));
		Assert.That(claudeInstructions, Has.Some.Contains("GitHub issue"));
		Assert.That(claudeInstructions, Has.Some.Contains("host-YYYYMMDD.log"));
		Assert.That(claudeInstructions, Has.Some.Contains("%APPDATA%\\MacroDeck\\logs"));
		var claudeLinks = claudeCli.NextStep.Links!;
		Assert.That(claudeLinks.Select(link => link.Url), Does.Contain(CommunityLinks.DiscordUrl));
		Assert.That(claudeLinks.Select(link => link.Url), Does.Contain(CommunityLinks.ExperimentalIssueUrl));

		var openAi = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, ProviderGroups.OpenAiId));
		Assert.That(openAi.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.SignInStep));
		var openAiMethodField = openAi.NextStep.Fields.Single(field => field.Name == ConnectionKeys.Provider);
		Assert.That(openAiMethodField.Options!.Select(option => option.Value),
			Is.EqualTo(new[] { OpenAiProvider.ProviderId, CodexCliProvider.ProviderId }));
		Assert.Multiple(() =>
		{
			foreach (var option in openAiMethodField.Options!)
			{
				var label = LocalizedTexts.Resolve(option.Label!);
				Assert.That(label, Does.Not.Contain("{label}"), option.Value);
				Assert.That(label, Does.EndWith("(experimental)"), option.Value);
				Assert.That(label, Does.Not.Contain("experimental) ("), option.Value);
			}
		});

		var codex = await SubmitAsync(flow, UsageConfigFlow.SignInStep, (ConnectionKeys.Provider, CodexCliProvider.ProviderId));
		Assert.That(codex.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep));
		Assert.That(codex.NextStep.Fields.Select(field => field.Name), Is.EquivalentTo(new List<string> { "name", "consent" }), "Codex CLI usage asks for no secret, only consent");
		var codexInstructions = codex.NextStep.Instructions!.Select(instruction => LocalizedTexts.Resolve(instruction.Text)).ToList();
		Assert.That(codexInstructions, Has.Some.Contains("Why:"));
		Assert.That(codexInstructions, Has.Some.Contains("Discord"));
		Assert.That(codexInstructions, Has.Some.Contains("GitHub issue"));
		Assert.That(codexInstructions, Has.Some.Contains("host-YYYYMMDD.log"));
		Assert.That(codexInstructions, Has.Some.Contains("%APPDATA%\\MacroDeck\\logs"));
		Assert.That(codex.NextStep.Links!.Select(link => link.Url), Does.Contain(CommunityLinks.DiscordUrl));
		Assert.That(codex.NextStep.Links!.Select(link => link.Url), Does.Contain(CommunityLinks.ExperimentalIssueUrl));

		var wrongOpenAiMethod = await SubmitAsync(flow, UsageConfigFlow.SignInStep, (ConnectionKeys.Provider, AnthropicProvider.ProviderId));
		Assert.That(wrongOpenAiMethod.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(wrongOpenAiMethod.FieldErrors, Does.ContainKey(ConnectionKeys.Provider));

		var xai = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, ProviderGroups.XaiId));
		Assert.That(xai.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.SignInStep));
		var xaiMethodField = xai.NextStep.Fields.Single(field => field.Name == ConnectionKeys.Provider);
		Assert.That(xaiMethodField.Options!.Select(option => option.Value),
			Is.EqualTo(new[] { XaiProvider.ProviderId, GrokCliProvider.ProviderId }));
		var grok = await SubmitAsync(flow, UsageConfigFlow.SignInStep, (ConnectionKeys.Provider, GrokCliProvider.ProviderId));
		Assert.That(grok.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep));
		Assert.That(grok.NextStep.Fields.Select(field => field.Name), Is.EquivalentTo(new List<string> { "name", "consent" }));

		var google = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, ProviderGroups.GoogleGeminiId));
		Assert.Multiple(() =>
		{
			Assert.That(google.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep), "Gemini CLI sign-in is removed; Antigravity CLI is the only Google method");
			Assert.That(google.NextStep.Fields.Select(field => field.Name), Is.EquivalentTo(new List<string> { "name", "consent" }));
		});
	}

	[Test]
	public void Experimental_feedback_uses_the_official_macro_deck_discord_and_issue_template()
	{
		Assert.Multiple(() =>
		{
			Assert.That(CommunityLinks.DiscordUrl, Is.EqualTo("https://discord.gg/FNndKDN8py"));
			Assert.That(CommunityLinks.ExperimentalIssueUrl, Is.EqualTo(
				"https://github.com/dominic25/ItaiMarom.AiUsagePlugin/issues/new?template=experimental-provider.yml"));
		});
	}

	[Test]
	public async Task Single_method_providers_skip_the_sign_in_step()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));

		var go = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, OpenCodeGoProvider.ProviderId));
		Assert.That(go.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep));
		Assert.That(go.NextStep.Links, Is.Empty, "a tested provider does not ask for experimental feedback");
		Assert.That(go.NextStep.Instructions!.Select(instruction => LocalizedTexts.Resolve(instruction.Text)), Has.None.Contains("Discord"));

		var generic = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, GenericJsonProvider.ProviderId));
		Assert.That(generic.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericImportStep));

		var google = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, ProviderGroups.GoogleGeminiId));
		Assert.That(google.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep));
		Assert.That(google.NextStep.Links!.Select(link => link.Url), Does.Contain(CommunityLinks.ExperimentalIssueUrl));
		Assert.That(google.NextStep.Instructions!.Select(instruction => LocalizedTexts.Resolve(instruction.Text)), Has.Some.Contains("Discord"));
	}

	[Test]
	public async Task Every_provider_belongs_to_exactly_one_group_and_multi_method_groups_have_method_labels()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));
		_ = flow;
		var registry = ProviderRegistry.CreateDefault(new FixedHttpClientFactory(new StubHandler(_ => StubHandler.Json(HttpStatusCode.OK, "{}"))), new ManualTimeProvider());
		var groupMembers = registry.Groups.SelectMany(group => group.ProviderIds).ToList();
		Assert.Multiple(() =>
		{
			Assert.That(groupMembers, Is.EquivalentTo(registry.Descriptors.Select(descriptor => descriptor.Id)));
			Assert.That(groupMembers.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(groupMembers.Count));
			foreach (var group in registry.Groups.Where(group => group.ProviderIds.Count > 1))
			{
				foreach (var providerId in group.ProviderIds)
				{
					Assert.That(registry.FindDescriptor(providerId)!.SignInLabel, Is.Not.Null, $"{group.Id}/{providerId}");
				}
			}
		});
	}

	[Test]
	public async Task An_unknown_provider_is_rejected()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));

		var result = await ChooseProviderAsync(flow, "nope");

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(result.FieldErrors, Does.ContainKey(ConnectionKeys.ProviderGroup));
	}

	[Test]
	public async Task OpenCode_Go_validates_the_key_with_a_read_only_usage_call_and_saves_it_as_a_secret()
	{
		var (flow, handler) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));

		var picker = await ChooseProviderAsync(flow, OpenCodeGoProvider.ProviderId);
		Assert.That(picker.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep));

		var result = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "My Go"), ("apiKey", "go-secret"));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
		Assert.That(result.EntryTitle, Is.EqualTo("My Go"));
		Assert.That(result.Values![ConnectionKeys.Provider].Value, Is.EqualTo(OpenCodeGoProvider.ProviderId));
		Assert.That(result.Values[ConnectionKeys.Provider].IsSecret, Is.False);
		Assert.That(result.Values[ConnectionKeys.RefreshSeconds].Value, Is.EqualTo("300"));
		Assert.That(result.Values[ConnectionKeys.ApiKey].Value, Is.EqualTo("go-secret"));
		Assert.That(result.Values[ConnectionKeys.ApiKey].IsSecret, Is.True);
		Assert.That(handler.Requests.Single().RequestUri!.AbsolutePath, Is.EqualTo("/inference/go/v1/usage"));
	}

	[Test]
	public async Task A_rejected_key_is_a_field_error_on_the_key_and_nothing_is_saved()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.Unauthorized, """{ "error": { "message": "Invalid API key" } }"""));
		await ChooseProviderAsync(flow, OpenCodeGoProvider.ProviderId);

		var result = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "My Go"), ("apiKey", "bad"));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(result.FieldErrors, Does.ContainKey(ConnectionKeys.ApiKey));
		Assert.That(LocalizedTexts.Resolve(result.FieldErrors![ConnectionKeys.ApiKey]), Does.Contain("Invalid API key"));
	}

	[Test]
	public async Task A_transient_failure_while_validating_still_saves_the_connection_for_retry()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.ServiceUnavailable, "{}"));
		await ChooseProviderAsync(flow, OpenCodeGoProvider.ProviderId);

		var result = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "My Go"), ("apiKey", "maybe-good"));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
	}

	[Test]
	public async Task A_name_and_key_are_required()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));
		await ChooseProviderAsync(flow, OpenCodeGoProvider.ProviderId);

		var noName = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "  "), ("apiKey", "key"));
		var noKey = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Go"), ("apiKey", "  "));

		Assert.That(noName.FieldErrors, Does.ContainKey("name"));
		Assert.That(noKey.FieldErrors, Does.ContainKey(ConnectionKeys.ApiKey));
	}

	[Test]
	public async Task A_refresh_interval_below_the_provider_minimum_is_a_field_error()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, Fixtures.GoUsageBody));
		await ChooseProviderAsync(flow, OpenCodeGoProvider.ProviderId);

		var result = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Go"), ("apiKey", "key"), (ConnectionKeys.RefreshSeconds, 5d));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(result.FieldErrors, Does.ContainKey(ConnectionKeys.RefreshSeconds));
	}

	[Test]
	public async Task Editing_without_touching_the_masked_key_saves_without_calling_the_provider()
	{
		var (flow, handler) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.Unauthorized, "{}"));
		await ChooseProviderAsync(flow, OpenCodeGoProvider.ProviderId);

		var result = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "Go renamed"), ("apiKey", "$masked"), (ConnectionKeys.RefreshSeconds, 120d));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
		Assert.That(result.Values, Does.Not.ContainKey(ConnectionKeys.ApiKey));
		Assert.That(result.Values![ConnectionKeys.RefreshSeconds].Value, Is.EqualTo("120"));
		Assert.That(handler.CallCount, Is.EqualTo(0));
	}

	[Test]
	public async Task A_malformed_api_key_becomes_a_field_error_instead_of_an_exception()
	{
		var (flow, handler) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, "{}"));
		var group = await SubmitAsync(flow, UsageConfigFlow.ProviderStep, (ConnectionKeys.ProviderGroup, ProviderGroups.OpenAiId));
		Assert.That(group.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.SignInStep));
		var method = await SubmitAsync(flow, UsageConfigFlow.SignInStep, (ConnectionKeys.Provider, OpenAiProvider.ProviderId));
		Assert.That(method.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.AccountStep));

		var result = await SubmitAsync(flow, UsageConfigFlow.AccountStep, ("name", "OpenAI"), (ConnectionKeys.ApiKey, "bad key with spaces"));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(result.FieldErrors, Does.ContainKey(ConnectionKeys.ApiKey));
		Assert.That(LocalizedTexts.Resolve(result.FieldErrors![ConnectionKeys.ApiKey]), Does.Not.Contain("exception"));
		_ = handler;
	}

	// ----- generic connector -----

	private static string[] WorkspaceKeys =>
	[
		ConnectionKeys.Provider, ConnectionKeys.RefreshSeconds, GenericKeys.Url, GenericKeys.Method, GenericKeys.Auth,
		GenericKeys.HeaderName, GenericKeys.QueryParam, GenericKeys.Username, GenericKeys.AllowInsecureHttp,
		GenericKeys.HeadersJson, GenericKeys.Body, GenericKeys.LinksJson, GenericKeys.StatusFeedUrl,
		GenericKeys.MetricId, GenericKeys.MetricLabel, GenericKeys.MetricPath, GenericKeys.MetricAggregate,
		GenericKeys.MetricUnit, GenericKeys.MetricDirection, GenericKeys.MetricLimitPath, GenericKeys.MetricPercentPath,
		GenericKeys.MetricWindow, GenericKeys.MetricScope, GenericKeys.MetricResetsAtPath, GenericKeys.MetricExpiresAtPath,
		GenericKeys.MetricStatusPath, GenericKeys.MetricLimitReachedPath, GenericKeys.MoreMetricsJson, GenericKeys.ModelsJson,
		GenericKeys.MappingJson
	];

	[Test]
	public async Task Generic_connection_offers_no_cookie_option_and_rejects_cookie_as_a_header_name()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, "{}"));
		await ChooseProviderAsync(flow, GenericJsonProvider.ProviderId);
		var importStep = await SubmitAsync(flow, UsageConfigFlow.GenericImportStep, ("curlPaste", ""));
		Assert.That(importStep.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericConnectionStep));
		var authField = importStep.NextStep.Fields.Single(field => field.Name == GenericKeys.Auth);
		Assert.That(authField.Options!.Select(option => option.Value), Does.Not.Contain("cookie"));

		var rejected = await SubmitAsync(
			flow,
			UsageConfigFlow.GenericConnectionStep,
			("name", "Cookie test"),
			(GenericKeys.Url, "https://api.example.com/usage"),
			(GenericKeys.Method, "GET"),
			(GenericKeys.Auth, "header"),
			(GenericKeys.HeaderName, "Cookie"),
			(GenericKeys.Secret, "session=abc"));
		Assert.That(rejected.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(rejected.FieldErrors, Does.ContainKey(GenericKeys.HeaderName));
	}

	[Test]
	public async Task A_curl_paste_prefills_the_request_step_and_the_raw_paste_is_never_stored()
	{
		var (flow, handler) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, """{ "data": { "balance": 12.5 } }"""));
		await ChooseProviderAsync(flow, GenericJsonProvider.ProviderId);
		const string paste = """
			curl 'https://api.example.com/usage?key=query-secret&window=month' -H 'authorization: Bearer header-secret' -H 'accept: application/json'
			""";

		var step = await SubmitAsync(flow, UsageConfigFlow.GenericImportStep, ("curlPaste", paste));

		Assert.That(step.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericConnectionStep));
		string Default(string name) => step.NextStep.Fields.Concat(step.NextStep.AdvancedFields ?? []).Single(field => field.Name == name).DefaultValue as string ?? string.Empty;
		Assert.That(Default(GenericKeys.Url), Is.EqualTo("https://api.example.com/usage?window=month"));
		Assert.That(Default(GenericKeys.Auth), Is.EqualTo("bearer"));
		Assert.That(Default(GenericKeys.Method), Is.EqualTo("GET"));

		// The extracted credential lives only in the flow's memory: leaving the secret field empty
		// reuses it, and the finished values never contain the pasted command.
		var metricsStep = await SubmitAsync(
			flow,
			UsageConfigFlow.GenericConnectionStep,
			("name", "Example"),
			(GenericKeys.Url, Default(GenericKeys.Url)),
			(GenericKeys.Method, "GET"),
			(GenericKeys.Auth, "bearer"),
			(GenericKeys.Secret, ""));
		Assert.That(metricsStep.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericMetricsStep));

		var preview = await SubmitAsync(
			flow,
			UsageConfigFlow.GenericMetricsStep,
			(GenericKeys.MetricId, "balance"),
			(GenericKeys.MetricLabel, "Balance"),
			(GenericKeys.MetricPath, "$.data.balance"),
			(GenericKeys.MetricUnit, "USD"));
		Assert.That(preview.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericPreviewStep));
		Assert.That(handler.Requests.Single().Headers.Authorization!.ToString(), Is.EqualTo("Bearer header-secret"));
		Assert.That(handler.Requests.Single().RequestUri!.Query, Does.Contain("window=month"));
		Assert.That(handler.Requests.Single().RequestUri!.Query, Does.Contain("key=query-secret"));

		var previewText = string.Join("\n", preview.NextStep.Instructions!.Select(instruction => instruction.Text.Literal));
		Assert.That(previewText, Does.Contain("Balance: 12.5 USD used"));

		var complete = await SubmitAsync(flow, UsageConfigFlow.GenericPreviewStep, ("confirmSave", true));
		Assert.That(complete.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
		Assert.That(complete.EntryTitle, Is.EqualTo("Example"));
		Assert.That(complete.Values!.Keys, Is.SupersetOf(WorkspaceKeys));
		Assert.That(complete.Values![GenericKeys.Secret].Value, Is.EqualTo("header-secret"));
		Assert.That(complete.Values[GenericKeys.Secret].IsSecret, Is.True);
		Assert.That(complete.Values[GenericKeys.ExtraQueryParams].IsSecret, Is.True);
		Assert.That(complete.Values[GenericKeys.ExtraQueryParams].Value, Does.Contain("query-secret"));
		Assert.That(complete.Values[GenericKeys.Url].Value, Is.EqualTo("https://api.example.com/usage?window=month"));
		Assert.That(complete.Values[GenericKeys.Url].Value, Does.Not.Contain("query-secret"));
		Assert.That(complete.Values.Values.Any(value => (value.Value ?? string.Empty).Contains("curl ", StringComparison.OrdinalIgnoreCase)), Is.False);
	}

	[Test]
	public async Task A_manually_entered_request_is_previewed_and_masked_secrets_skip_the_preview_on_edit()
	{
		var (flow, handler) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, """{ "usage": 4 }"""));
		await ChooseProviderAsync(flow, GenericJsonProvider.ProviderId);
		var step = await SubmitAsync(flow, UsageConfigFlow.GenericImportStep, ("curlPaste", ""));
		Assert.That(step.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericConnectionStep));

		var metrics = await SubmitAsync(
			flow,
			UsageConfigFlow.GenericConnectionStep,
			("name", "Mock"),
			(GenericKeys.Url, "http://127.0.0.1:9999/usage"),
			(GenericKeys.Method, "GET"),
			(GenericKeys.Auth, "header"),
			(GenericKeys.HeaderName, "X-Api-Key"),
			(GenericKeys.Secret, "typed-secret"));
		Assert.That(metrics.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericMetricsStep));

		var preview = await SubmitAsync(
			flow,
			UsageConfigFlow.GenericMetricsStep,
			(GenericKeys.MetricId, "calls"),
			(GenericKeys.MetricPath, "$.usage"),
			(GenericKeys.MetricAggregate, "first"),
			(GenericKeys.MetricUnit, "requests"),
			(GenericKeys.MetricDirection, "used"));
		Assert.That(preview.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericPreviewStep));
		Assert.That(handler.Requests.Single().Headers.GetValues("X-Api-Key").Single(), Is.EqualTo("typed-secret"));

		// Submitting false returns to the metrics step; submitting true completes.
		var back = await SubmitAsync(flow, UsageConfigFlow.GenericPreviewStep, ("confirmSave", false));
		Assert.That(back.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericMetricsStep));
		Assert.That(back.NextStep.Fields.Single(field => field.Name == GenericKeys.MetricId).DefaultValue, Is.EqualTo("calls"));

		var complete = await SubmitAsync(flow, UsageConfigFlow.GenericPreviewStep, ("confirmSave", true));
		Assert.That(complete.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
		Assert.That(complete.Values![GenericKeys.Secret].Value, Is.EqualTo("typed-secret"));
		Assert.That(complete.Values[GenericKeys.MappingJson].Value, Does.Contain("\"calls\""));
		Assert.That(complete.Values[GenericKeys.Secret].IsSecret, Is.True);
	}

	[Test]
	public async Task Editing_with_a_masked_generic_secret_completes_without_a_preview_request()
	{
		var (flow, handler) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, """{ "usage": 4 }"""));
		await ChooseProviderAsync(flow, GenericJsonProvider.ProviderId);
		await SubmitAsync(flow, UsageConfigFlow.GenericImportStep, ("curlPaste", ""));
		await SubmitAsync(
			flow,
			UsageConfigFlow.GenericConnectionStep,
			("name", "Mock"),
			(GenericKeys.Url, "https://api.example.com/usage"),
			(GenericKeys.Method, "GET"),
			(GenericKeys.Auth, "bearer"),
			(GenericKeys.Secret, "$masked"));

		var result = await SubmitAsync(
			flow,
			UsageConfigFlow.GenericMetricsStep,
			(GenericKeys.MetricId, "calls"),
			(GenericKeys.MetricPath, "$.usage"),
			(GenericKeys.MetricAggregate, "first"),
			(GenericKeys.MetricUnit, "requests"),
			(GenericKeys.MetricDirection, "used"));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
		Assert.That(result.Values, Does.Not.ContainKey(GenericKeys.Secret));
		Assert.That(handler.CallCount, Is.EqualTo(0));
	}

	[Test]
	public async Task An_invalid_curl_paste_is_a_field_error_on_the_paste()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, "{}"));
		await ChooseProviderAsync(flow, GenericJsonProvider.ProviderId);

		var result = await SubmitAsync(flow, UsageConfigFlow.GenericImportStep, ("curlPaste", "hello world"));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(result.FieldErrors, Does.ContainKey("curlPaste"));
	}

	[TestCase("http://api.example.com/usage", "url")]
	[TestCase("ftp://api.example.com/usage", "url")]
	[TestCase("not a url", "url")]
	public async Task Unsafe_or_invalid_urls_are_field_errors(string url, string field)
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, "{}"));
		await ChooseProviderAsync(flow, GenericJsonProvider.ProviderId);
		await SubmitAsync(flow, UsageConfigFlow.GenericImportStep, ("curlPaste", ""));

		var result = await SubmitAsync(
			flow,
			UsageConfigFlow.GenericConnectionStep,
			("name", "Mock"),
			(GenericKeys.Url, url),
			(GenericKeys.Method, "GET"),
			(GenericKeys.Auth, "none"));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(result.FieldErrors, Does.ContainKey(field));
	}

	[Test]
	public async Task Credential_headers_in_plain_headers_are_rejected()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, "{}"));
		await ChooseProviderAsync(flow, GenericJsonProvider.ProviderId);
		await SubmitAsync(flow, UsageConfigFlow.GenericImportStep, ("curlPaste", ""));

		var result = await SubmitAsync(
			flow,
			UsageConfigFlow.GenericConnectionStep,
			("name", "Mock"),
			(GenericKeys.Url, "https://api.example.com/usage"),
			(GenericKeys.Method, "GET"),
			(GenericKeys.Auth, "none"),
			(GenericKeys.HeadersJson, """{ "Authorization": "Bearer leak" }"""));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(result.FieldErrors, Does.ContainKey(GenericKeys.HeadersJson));
	}

	[Test]
	public async Task Missing_auth_material_is_a_field_error_on_the_secret()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, "{}"));
		await ChooseProviderAsync(flow, GenericJsonProvider.ProviderId);
		await SubmitAsync(flow, UsageConfigFlow.GenericImportStep, ("curlPaste", ""));

		var result = await SubmitAsync(
			flow,
			UsageConfigFlow.GenericConnectionStep,
			("name", "Mock"),
			(GenericKeys.Url, "https://api.example.com/usage"),
			(GenericKeys.Method, "GET"),
			(GenericKeys.Auth, "bearer"),
			(GenericKeys.Secret, ""));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(result.FieldErrors, Does.ContainKey(GenericKeys.Secret));
	}

	[Test]
	public async Task A_mapping_without_a_valid_metric_id_is_a_field_error()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.OK, """{ "usage": 4 }"""));
		await ChooseProviderAsync(flow, GenericJsonProvider.ProviderId);
		await SubmitAsync(flow, UsageConfigFlow.GenericImportStep, ("curlPaste", ""));
		await SubmitAsync(
			flow,
			UsageConfigFlow.GenericConnectionStep,
			("name", "Mock"),
			(GenericKeys.Url, "https://api.example.com/usage"),
			(GenericKeys.Method, "GET"),
			(GenericKeys.Auth, "none"));

		var badId = await SubmitAsync(flow, UsageConfigFlow.GenericMetricsStep, (GenericKeys.MetricId, "bad id"), (GenericKeys.MetricPath, "$.usage"));
		var badPath = await SubmitAsync(flow, UsageConfigFlow.GenericMetricsStep, (GenericKeys.MetricId, "calls"), (GenericKeys.MetricPath, "nope nope"));

		Assert.That(badId.FieldErrors, Does.ContainKey(GenericKeys.MetricId));
		Assert.That(badPath.FieldErrors, Does.ContainKey(GenericKeys.MetricPath));
	}

	[Test]
	public async Task A_failed_preview_returns_to_the_request_step_with_the_message_and_keeps_the_draft()
	{
		var (flow, handler) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.Unauthorized, "{}"));
		await ChooseProviderAsync(flow, GenericJsonProvider.ProviderId);
		await SubmitAsync(flow, UsageConfigFlow.GenericImportStep, ("curlPaste", ""));
		await SubmitAsync(
			flow,
			UsageConfigFlow.GenericConnectionStep,
			("name", "Mock"),
			(GenericKeys.Url, "https://api.example.com/usage"),
			(GenericKeys.Method, "GET"),
			(GenericKeys.Auth, "bearer"),
			(GenericKeys.Secret, "bad"));

		var result = await SubmitAsync(
			flow,
			UsageConfigFlow.GenericMetricsStep,
			(GenericKeys.MetricId, "calls"),
			(GenericKeys.MetricPath, "$.usage"),
			(GenericKeys.MetricAggregate, "first"),
			(GenericKeys.MetricUnit, "requests"),
			(GenericKeys.MetricDirection, "used"));

		Assert.That(result.Kind, Is.EqualTo(ConfigFlowResultKind.Error));
		Assert.That(result.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericConnectionStep));
		Assert.That(LocalizedTexts.Resolve(result.ErrorMessage), Does.Contain("Sign-in failed"));
		Assert.That(result.NextStep.Fields.Single(field => field.Name == GenericKeys.Url).DefaultValue, Is.EqualTo("https://api.example.com/usage"));

		// Fixing the credential and submitting again reuses the drafted mapping and reaches the preview.
		handler.Requests.Clear();
		var fixedStep = await SubmitAsync(
			flow,
			UsageConfigFlow.GenericConnectionStep,
			("name", "Mock"),
			(GenericKeys.Url, "https://api.example.com/usage"),
			(GenericKeys.Method, "GET"),
			(GenericKeys.Auth, "bearer"),
			(GenericKeys.Secret, "good"));
		Assert.That(fixedStep.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericMetricsStep));
		Assert.That(fixedStep.NextStep.Fields.Single(field => field.Name == GenericKeys.MetricId).DefaultValue, Is.EqualTo("calls"));
	}

	[Test]
	public async Task A_transient_preview_failure_still_offers_to_save()
	{
		var (flow, _) = CreateFlow(_ => StubHandler.Json(HttpStatusCode.ServiceUnavailable, "{}"));
		await ChooseProviderAsync(flow, GenericJsonProvider.ProviderId);
		await SubmitAsync(flow, UsageConfigFlow.GenericImportStep, ("curlPaste", ""));
		await SubmitAsync(
			flow,
			UsageConfigFlow.GenericConnectionStep,
			("name", "Mock"),
			(GenericKeys.Url, "https://api.example.com/usage"),
			(GenericKeys.Method, "GET"),
			(GenericKeys.Auth, "none"));

		var result = await SubmitAsync(flow, UsageConfigFlow.GenericMetricsStep, (GenericKeys.MetricId, "calls"), (GenericKeys.MetricPath, "$.usage"));

		Assert.That(result.NextStep!.StepId, Is.EqualTo(UsageConfigFlow.GenericPreviewStep));
		var complete = await SubmitAsync(flow, UsageConfigFlow.GenericPreviewStep, ("confirmSave", true));
		Assert.That(complete.Kind, Is.EqualTo(ConfigFlowResultKind.Complete));
	}

	private sealed class StubContext : IConfigFlowContext
	{
		public IOAuthSession OAuth => throw new NotSupportedException();

		public IHostHttp Http => DefaultHostHttp.Instance;
	}
}
