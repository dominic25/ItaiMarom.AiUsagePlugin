using System.Globalization;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;
using ItaiMarom.AiUsagePlugin.Services;
using MacroDeck.Localization;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.ConfigFlow;
using Serilog;

namespace ItaiMarom.AiUsagePlugin.ConfigFlow;

/// <summary>
/// Adds or edits one connection. The first step picks the provider (brand/service); the next step picks
/// how to sign in to it when the provider offers several methods (API key, subscription/CLI sign-in,
/// browser session cookie), and single-method providers go straight to their form. The account step
/// validates the credential or local sign-in with one read-only usage call before saving; the generic
/// connector walks through an optional cURL import, the request, the JSON mapping and a live preview.
/// Editing relies on the host prefilling fields by their stored key names, so the chosen provider group
/// is stored as a plain setting too.
/// </summary>
internal sealed class UsageConfigFlow : IConfigFlow
{
	public const string ProviderStep = "provider";
	public const string SignInStep = "sign-in";
	public const string AccountStep = "connection";
	public const string GenericImportStep = "generic-import";
	public const string GenericConnectionStep = "generic-connection";
	public const string GenericMetricsStep = "generic-metrics";
	public const string GenericPreviewStep = "generic-preview";

	private const string NameKey = "name";
	private const string ProviderGroupField = ConnectionKeys.ProviderGroup;
	private const string ProviderKey = ConnectionKeys.Provider;
	private const string ApiKeyField = ConnectionKeys.ApiKey;
	private const string RefreshKey = ConnectionKeys.RefreshSeconds;
	private const string CurlPasteKey = "curlPaste";
	private const string ConfirmKey = "confirmSave";
	private const string ConsentField = "consent";
	private const string Masked = "$masked";

	private static readonly string[] _metricFieldKeys =
	[
		GenericKeys.MetricId, GenericKeys.MetricLabel, GenericKeys.MetricPath, GenericKeys.MetricAggregate,
		GenericKeys.MetricUnit, GenericKeys.MetricDirection, GenericKeys.MetricLimitPath, GenericKeys.MetricPercentPath,
		GenericKeys.MetricWindow, GenericKeys.MetricScope, GenericKeys.MetricResetsAtPath, GenericKeys.MetricExpiresAtPath,
		GenericKeys.MetricStatusPath, GenericKeys.MetricLimitReachedPath, GenericKeys.MoreMetricsJson, GenericKeys.ModelsJson
	];

	private static readonly string[] _genericFieldKeys =
	[
		GenericKeys.Url, GenericKeys.Method, GenericKeys.Auth, GenericKeys.HeaderName, GenericKeys.QueryParam,
		GenericKeys.Username, GenericKeys.AllowInsecureHttp, GenericKeys.HeadersJson, GenericKeys.Body,
		GenericKeys.LinksJson, GenericKeys.StatusFeedUrl
	];

	private readonly ProviderRegistry _providers;
	private readonly IHttpClientFactory _httpClientFactory;
	private readonly TimeProvider _time;
	private readonly ILogger _logger;

	private readonly State _state = new();

	public UsageConfigFlow(ProviderRegistry providers, IHttpClientFactory httpClientFactory, TimeProvider time, ILogger logger)
	{
		_providers = providers;
		_httpClientFactory = httpClientFactory;
		_time = time;
		_logger = logger.ForContext<UsageConfigFlow>();
	}

	public Task<ConfigFlowResult> StartAsync(IConfigFlowContext context, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return Task.FromResult(ConfigFlowResult.Step(ProviderStepDefinition()));
	}

	public async Task<ConfigFlowResult> SubmitAsync(
		string stepId,
		IReadOnlyDictionary<string, object?> input,
		IConfigFlowContext context,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		switch (stepId)
		{
			case ProviderStep:
				return SubmitProviderGroup(input);
			case SignInStep:
				return SubmitSignIn(input);
			case AccountStep:
				return await SubmitAccountAsync(input, cancellationToken).ConfigureAwait(false);
			case GenericImportStep:
				return SubmitGenericImport(input);
			case GenericConnectionStep:
				return SubmitGenericConnection(input);
			case GenericMetricsStep:
				return await SubmitGenericMetricsAsync(input, cancellationToken).ConfigureAwait(false);
			case GenericPreviewStep:
				return SubmitGenericPreview(input);
			default:
				return ConfigFlowResult.Error(ProviderStepDefinition(), Strings.Setup.UnknownStep());
		}
	}

	private ConfigFlowResult SubmitProviderGroup(IReadOnlyDictionary<string, object?> input)
	{
		var groupId = FlowInput.Text(input, ProviderGroupField)?.Trim();
		var group = _providers.FindGroup(groupId);
		if (group is null)
		{
			return FieldError(ProviderStepDefinition(), ProviderGroupField, Strings.Setup.Provider.Required());
		}

		_state.ProviderGroupId = group.Id;
		if (group.ProviderIds.Count == 1)
		{
			var descriptor = _providers.FindDescriptor(group.ProviderIds[0])!;
			_state.ProviderId = descriptor.Id;
			return ConfigFlowResult.Step(descriptor.Id == GenericJsonProvider.ProviderId ? GenericImportStepDefinition() : AccountStepDefinition(descriptor));
		}

		_state.ProviderId = null;
		return ConfigFlowResult.Step(SignInStepDefinition(group));
	}

	private ConfigFlowResult SubmitSignIn(IReadOnlyDictionary<string, object?> input)
	{
		var group = _providers.FindGroup(_state.ProviderGroupId);
		if (group is null)
		{
			return ConfigFlowResult.Error(ProviderStepDefinition(), Strings.Setup.Provider.Required());
		}

		var providerId = FlowInput.Text(input, ProviderKey)?.Trim();
		if (providerId is null ||
			!group.ProviderIds.Contains(providerId, StringComparer.Ordinal) ||
			_providers.FindProvider(providerId) is null ||
			_providers.FindDescriptor(providerId) is not { } descriptor)
		{
			return FieldError(SignInStepDefinition(group), ProviderKey, Strings.Setup.SignIn.Required());
		}

		_state.ProviderId = descriptor.Id;
		return ConfigFlowResult.Step(descriptor.Id == GenericJsonProvider.ProviderId ? GenericImportStepDefinition() : AccountStepDefinition(descriptor));
	}

	private async Task<ConfigFlowResult> SubmitAccountAsync(
		IReadOnlyDictionary<string, object?> input,
		CancellationToken cancellationToken)
	{
		var descriptor = _providers.FindDescriptor(_state.ProviderId);
		if (descriptor is null || _providers.FindProvider(descriptor.Id) is not { } provider)
		{
			return ConfigFlowResult.Error(ProviderStepDefinition(), Strings.Setup.Provider.Required());
		}

		var name = FlowInput.Text(input, NameKey)?.Trim() ?? string.Empty;
		var rawSecret = descriptor.Credential == ProviderCredentialKind.LocalSignIn ? null : FlowInput.Text(input, ApiKeyField);
		var refresh = ReadRefresh(input, descriptor, out var refreshError);
		_state.Name = name;
		_state.RefreshSeconds = refresh;

		if (name.Length == 0)
		{
			return FieldError(AccountStepDefinition(descriptor), NameKey, Strings.Setup.Name.Required());
		}

		if (refreshError is not null)
		{
			return FieldError(AccountStepDefinition(descriptor), RefreshKey, Strings.Setup.Refresh.Range(Literal(FlowInput.Invariant(descriptor.MinimumRefreshSeconds)), Literal("86400")));
		}

		// Local CLI sign-ins and pasted session cookies reuse a sign-in the user already has with the
		// provider. Creator Guidelines §8 requires a legitimate, clearly communicated purpose, so the
		// user has to explicitly confirm it before the plugin reads anything.
		if (descriptor.Credential is ProviderCredentialKind.LocalSignIn or ProviderCredentialKind.SessionCookie &&
			!FlowInput.Bool(input, ConsentField, fallback: false))
		{
			return FieldError(AccountStepDefinition(descriptor), ConsentField, Strings.Setup.Consent.Required());
		}

		var values = new Dictionary<string, ConfigFlowValue>(StringComparer.Ordinal)
		{
			[ProviderGroupField] = ConfigFlowValue.Plain(_state.ProviderGroupId ?? _providers.GroupOf(descriptor.Id)?.Id ?? descriptor.Id),
			[ProviderKey] = ConfigFlowValue.Plain(descriptor.Id),
			[NameKey] = ConfigFlowValue.Plain(name),
			[RefreshKey] = ConfigFlowValue.Plain(FlowInput.Invariant(refresh))
		};

		if (descriptor.Credential == ProviderCredentialKind.LocalSignIn)
		{
			var candidate = new ProviderConnection
			{
				Id = Guid.NewGuid(),
				Name = name,
				ProviderId = descriptor.Id
			};

			var result = await FetchForValidationAsync(provider, descriptor, candidate, cancellationToken).ConfigureAwait(false);
			if (!result.Succeeded && !result.Failure.IsTransient())
			{
				var reason = DescribeFailure(result.Failure, result.FailureDetail);
				return ConfigFlowResult.Error(AccountStepDefinition(descriptor), Strings.Setup.LocalSignIn.Failed(Literal(reason)));
			}

			return ConfigFlowResult.Complete(name, values);
		}

		var masked = rawSecret == Masked;
		string? secret;
		if (descriptor.Credential == ProviderCredentialKind.SessionCookie)
		{
			if (masked)
			{
				secret = null;
			}
			else if (string.IsNullOrWhiteSpace(rawSecret))
			{
				return FieldError(AccountStepDefinition(descriptor), ApiKeyField, Strings.Setup.SessionCookie.Required());
			}
			else if (!SessionCookie.TryNormalize(rawSecret, out var normalized))
			{
				return FieldError(AccountStepDefinition(descriptor), ApiKeyField, Strings.Setup.SessionCookie.Invalid());
			}
			else
			{
				secret = normalized;
			}
		}
		else
		{
			secret = masked ? null : rawSecret?.Trim();
			if (!masked && string.IsNullOrEmpty(secret))
			{
				return FieldError(AccountStepDefinition(descriptor), ApiKeyField, Strings.Setup.ApiKey.Required());
			}
		}

		if (secret is not null)
		{
			var candidate = new ProviderConnection
			{
				Id = Guid.NewGuid(),
				Name = name,
				ProviderId = descriptor.Id,
				Secrets = new Dictionary<string, string>(StringComparer.Ordinal) { [ConnectionKeys.ApiKey] = secret }
			};

			var result = await FetchForValidationAsync(provider, descriptor, candidate, cancellationToken).ConfigureAwait(false);
			if (!result.Succeeded && !result.Failure.IsTransient())
			{
				var reason = DescribeFailure(result.Failure, result.FailureDetail);
				var message = descriptor.Credential == ProviderCredentialKind.SessionCookie
					? Strings.Setup.SessionCookie.Rejected(Literal(reason))
					: Strings.Setup.ApiKey.Rejected(Literal(reason));
				return FieldError(AccountStepDefinition(descriptor), ApiKeyField, message);
			}

			values[ApiKeyField] = ConfigFlowValue.Secret(secret);
		}

		return ConfigFlowResult.Complete(name, values);
	}

	private async Task<ProviderUsageResult> FetchForValidationAsync(
		IUsageProvider provider,
		ProviderDescriptor descriptor,
		ProviderConnection candidate,
		CancellationToken cancellationToken)
	{
		try
		{
			return await provider.FetchUsageAsync(candidate, cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception exception)
		{
			// A malformed secret (for example an API key the HTTP header writer rejects) must become a
			// field error in the flow, never an unhandled exception in the host.
			_logger.Debug("Validation call for {Provider} threw {ExceptionType}.", descriptor.Id, exception.GetType().Name);
			return ProviderUsageResult.Failed(FailureCategory.Rejected, "invalid-credential");
		}
	}

	private ConfigFlowResult SubmitGenericImport(IReadOnlyDictionary<string, object?> input)
	{
		var paste = FlowInput.Text(input, CurlPasteKey);
		if (string.IsNullOrWhiteSpace(paste))
		{
			_state.PendingImport = null;
			return ConfigFlowResult.Step(GenericConnectionStepDefinition());
		}

		if (!CurlImportParser.TryParse(paste, out var import, out _) || import is null)
		{
			return FieldError(GenericImportStepDefinition(), CurlPasteKey, Strings.Setup.Generic.CurlInvalid());
		}

		_state.PendingImport = import;
		_state.Draft.Clear();
		_state.DraftSecret = null;
		_state.DraftSecretMasked = false;
		return ConfigFlowResult.Step(GenericConnectionStepDefinition());
	}

	private ConfigFlowResult SubmitGenericConnection(IReadOnlyDictionary<string, object?> input)
	{
		var descriptor = _providers.FindDescriptor(GenericJsonProvider.ProviderId)!;

		foreach (var key in _genericFieldKeys)
		{
			_state.Draft[key] = FlowInput.Text(input, key)?.Trim() ?? string.Empty;
		}

		var name = FlowInput.Text(input, NameKey)?.Trim() ?? string.Empty;
		_state.Name = name;
		var rawSecret = FlowInput.Text(input, GenericKeys.Secret);
		if (rawSecret == Masked)
		{
			_state.DraftSecret = null;
			_state.DraftSecretMasked = true;
		}
		else
		{
			var typed = rawSecret?.Trim();
			_state.DraftSecret = string.IsNullOrEmpty(typed) ? _state.PendingImport?.Secret : typed;
			_state.DraftSecretMasked = false;
		}

		var refresh = ReadRefresh(input, descriptor, out var refreshError);
		_state.RefreshSeconds = refresh;
		_state.Draft[RefreshKey] = FlowInput.Invariant(refresh);

		if (name.Length == 0)
		{
			return FieldError(GenericConnectionStepDefinition(), NameKey, Strings.Setup.Name.Required());
		}

		if (refreshError is not null)
		{
			return FieldError(GenericConnectionStepDefinition(), RefreshKey, Strings.Setup.Refresh.Range(Literal(FlowInput.Invariant(descriptor.MinimumRefreshSeconds)), Literal("86400")));
		}

		var allowInsecure = FlowInput.Bool(input, GenericKeys.AllowInsecureHttp);
		_state.Draft[GenericKeys.AllowInsecureHttp] = FlowInput.EncodeBool(allowInsecure);

		var url = _state.Draft[GenericKeys.Url];
		if (!GenericRequest.ValidateUrl(url, allowInsecure, out _, out var urlError))
		{
			return FieldError(GenericConnectionStepDefinition(), GenericKeys.Url, UrlMessage(urlError));
		}

		var method = _state.Draft[GenericKeys.Method].ToUpperInvariant();
		if (method is not ("GET" or "POST"))
		{
			return FieldError(GenericConnectionStepDefinition(), GenericKeys.Method, Strings.Setup.Generic.MethodInvalid());
		}

		_state.Draft[GenericKeys.Method] = method;

		var auth = _state.Draft[GenericKeys.Auth].ToLowerInvariant();
		if (!GenericKeys.AuthTypes.Contains(auth))
		{
			return FieldError(GenericConnectionStepDefinition(), GenericKeys.Auth, Strings.Setup.Generic.AuthInvalid());
		}

		_state.Draft[GenericKeys.Auth] = auth;

		if (auth == "header" && _state.Draft[GenericKeys.HeaderName].Length == 0)
		{
			_state.Draft[GenericKeys.HeaderName] = "X-API-Key";
		}
		else if (auth == "query" && _state.Draft[GenericKeys.QueryParam].Length == 0)
		{
			_state.Draft[GenericKeys.QueryParam] = "key";
		}

		if (auth is "header" or "custom" && _state.Draft[GenericKeys.HeaderName].Length == 0)
		{
			return FieldError(GenericConnectionStepDefinition(), GenericKeys.HeaderName, Strings.Setup.Generic.HeaderNameRequired());
		}

		if (auth == "basic" && _state.Draft[GenericKeys.Username].Length == 0)
		{
			return FieldError(GenericConnectionStepDefinition(), GenericKeys.Username, Strings.Setup.Generic.UsernameRequired());
		}

		if (auth != "none" && _state.DraftSecret is null && !_state.DraftSecretMasked)
		{
			return FieldError(GenericConnectionStepDefinition(), GenericKeys.Secret, Strings.Setup.Generic.AuthRequired());
		}

		if (!GenericRequest.TryParsePlainHeaders(_state.Draft[GenericKeys.HeadersJson], out _, out _))
		{
			return FieldError(GenericConnectionStepDefinition(), GenericKeys.HeadersJson, Strings.Setup.Generic.HeadersInvalid());
		}

		_ = GenericMapping.ParseLinks(_state.Draft[GenericKeys.LinksJson], out var linksValid);
		if (!linksValid)
		{
			return FieldError(GenericConnectionStepDefinition(), GenericKeys.LinksJson, Strings.Setup.Generic.LinksInvalid());
		}

		if (_state.Draft[GenericKeys.StatusFeedUrl].Length > 0)
		{
			var feed = _state.Draft[GenericKeys.StatusFeedUrl];
			if (!Uri.TryCreate(feed, UriKind.Absolute, out var feedUri) ||
				!(feedUri.Scheme == Uri.UriSchemeHttps || (feedUri.Scheme == Uri.UriSchemeHttp && feedUri.IsLoopback)) ||
				!string.IsNullOrEmpty(feedUri.UserInfo))
			{
				return FieldError(GenericConnectionStepDefinition(), GenericKeys.StatusFeedUrl, Strings.Setup.Generic.StatusFeedInvalid());
			}
		}

		if (_state.Draft[GenericKeys.Body].Length > GenericRequest.MaxBodyLength)
		{
			return FieldError(GenericConnectionStepDefinition(), GenericKeys.Body, Strings.Setup.Generic.BodyTooLarge());
		}

		// The shared request builder is the final word on auth and header validity, so the flow and the
		// live fetch can never disagree about what is accepted.
		var draftConnection = BuildDraftConnection(mappingJson: null);
		if (!GenericRequest.TryBuild(draftConnection, out var request, out var requestError))
		{
			request?.Dispose();
			var field = requestError switch
			{
				"header-invalid" => GenericKeys.HeaderName,
				"query-invalid" => GenericKeys.QueryParam,
				"headers-invalid" => GenericKeys.HeadersJson,
				"body-too-large" => GenericKeys.Body,
				"url-required" or "url-invalid" or "url-scheme" or "url-insecure" or "url-userinfo" => GenericKeys.Url,
				_ => GenericKeys.Secret
			};
			return FieldError(GenericConnectionStepDefinition(), field, Strings.Setup.Generic.RequestInvalid(Literal(requestError ?? "invalid")));
		}

		request?.Dispose();
		return ConfigFlowResult.Step(GenericMetricsStepDefinition());
	}

	private async Task<ConfigFlowResult> SubmitGenericMetricsAsync(
		IReadOnlyDictionary<string, object?> input,
		CancellationToken cancellationToken)
	{
		foreach (var key in _metricFieldKeys)
		{
			_state.DraftMetric[key] = FlowInput.Text(input, key)?.Trim() ?? string.Empty;
		}

		if (_state.DraftMetric[GenericKeys.MetricAggregate].Length == 0)
		{
			_state.DraftMetric[GenericKeys.MetricAggregate] = "first";
		}

		if (_state.DraftMetric[GenericKeys.MetricDirection].Length == 0)
		{
			_state.DraftMetric[GenericKeys.MetricDirection] = "used";
		}

		if (!GenericKeys.Aggregates.Contains(_state.DraftMetric[GenericKeys.MetricAggregate]))
		{
			return FieldError(GenericMetricsStepDefinition(), GenericKeys.MetricAggregate, Strings.Setup.Generic.AggregateInvalid());
		}

		if (_state.DraftMetric[GenericKeys.MetricDirection] is not ("used" or "remaining"))
		{
			return FieldError(GenericMetricsStepDefinition(), GenericKeys.MetricDirection, Strings.Setup.Generic.DirectionInvalid());
		}

		var fields = _state.DraftMetric.ToDictionary(pair => pair.Key, pair => (string?)pair.Value, StringComparer.Ordinal);
		var document = GenericMapping.BuildDocument(fields, out var buildError);
		if (document is null)
		{
			var field = buildError switch
			{
				"more-metrics-not-array" or "more-metrics-invalid-json" => GenericKeys.MoreMetricsJson,
				"models-mapping-invalid" => GenericKeys.ModelsJson,
				_ => GenericKeys.MetricPath
			};
			return FieldError(GenericMetricsStepDefinition(), field, MappingMessage(buildError));
		}

		if (GenericMapping.TryParse(document, out var parseError) is null)
		{
			var field = parseError switch
			{
				"mapping-id-invalid" or "mapping-id-duplicate" => GenericKeys.MetricId,
				"mapping-aggregate-invalid" => GenericKeys.MetricAggregate,
				"mapping-direction-invalid" => GenericKeys.MetricDirection,
				"mapping-limit-invalid" => GenericKeys.MetricLimitPath,
				"mapping-models-invalid" or "mapping-models-path-invalid" => GenericKeys.ModelsJson,
				"mapping-metrics-empty" => GenericKeys.MetricPath,
				_ => GenericKeys.MetricPath
			};
			return FieldError(GenericMetricsStepDefinition(), field, MappingMessage(parseError));
		}

		_state.Draft[GenericKeys.MappingJson] = document;

		// With the stored credential untouched there is no secret in memory to preview with, so the
		// connection is saved as edited; the first poll validates it and reports any diagnosis.
		if (_state.DraftSecret is null && _state.DraftSecretMasked && _state.Draft[GenericKeys.Auth] != "none")
		{
			return CompleteGeneric();
		}

		var draftConnection = BuildDraftConnection(document);
		var preview = await GenericJsonProvider
			.PreviewAsync(draftConnection, _httpClientFactory.CreateClient(HttpClientNames.Provider), _time, cancellationToken)
			.ConfigureAwait(false);

		if (!preview.Succeeded)
		{
			var reason = DescribeFailure(preview.Failure, preview.Detail);
			if (preview.Failure.IsTransient())
			{
				_state.PreviewSummary = LocalizedTexts.Resolve(Strings.Setup.Generic.PreviewTransient(Literal(reason)));
				return ConfigFlowResult.Step(GenericPreviewStepDefinition());
			}

			// Hard failures usually come from the request or the credential, both on the previous step.
			return ConfigFlowResult.Error(
				GenericConnectionStepDefinition(),
				Strings.Setup.Generic.PreviewFailed(Literal(reason)));
		}

		_state.PreviewSummary = BuildPreviewSummary(preview);
		return ConfigFlowResult.Step(GenericPreviewStepDefinition());
	}

	private ConfigFlowResult SubmitGenericPreview(IReadOnlyDictionary<string, object?> input)
	{
		if (!FlowInput.Bool(input, ConfirmKey, fallback: false))
		{
			return ConfigFlowResult.Step(GenericMetricsStepDefinition());
		}

		return CompleteGeneric();
	}

	private ConfigFlowResult CompleteGeneric()
	{
		var name = string.IsNullOrWhiteSpace(_state.Name)
			? _state.Draft.GetValueOrDefault(NameKey) ?? LocalizedTexts.Resolve(Strings.Setup.Generic.DefaultName())
			: _state.Name;
		var values = new Dictionary<string, ConfigFlowValue>(StringComparer.Ordinal)
		{
			[ProviderGroupField] = ConfigFlowValue.Plain(GenericJsonProvider.ProviderId),
			[ProviderKey] = ConfigFlowValue.Plain(GenericJsonProvider.ProviderId),
			[NameKey] = ConfigFlowValue.Plain(name),
			[RefreshKey] = ConfigFlowValue.Plain(_state.Draft.GetValueOrDefault(RefreshKey) is { Length: > 0 } refresh ? refresh : FlowInput.Invariant(_providers.FindDescriptor(GenericJsonProvider.ProviderId)!.DefaultRefreshSeconds))
		};

		foreach (var key in _genericFieldKeys.Concat(_metricFieldKeys))
		{
			if (key == GenericKeys.AllowInsecureHttp)
			{
				values[key] = ConfigFlowValue.Plain(_state.Draft.GetValueOrDefault(key) ?? "false");
			}
			else if (key is GenericKeys.HeadersJson or GenericKeys.Body or GenericKeys.LinksJson or GenericKeys.StatusFeedUrl)
			{
				values[key] = ConfigFlowValue.Plain(_state.Draft.GetValueOrDefault(key) ?? string.Empty);
			}
			else if (_metricFieldKeys.Contains(key))
			{
				values[key] = ConfigFlowValue.Plain(_state.DraftMetric.GetValueOrDefault(key) ?? string.Empty);
			}
			else
			{
				values[key] = ConfigFlowValue.Plain(_state.Draft.GetValueOrDefault(key) ?? string.Empty);
			}
		}

		values[GenericKeys.MappingJson] = ConfigFlowValue.Plain(_state.Draft.GetValueOrDefault(GenericKeys.MappingJson) ?? string.Empty);

		if (!_state.DraftSecretMasked && !string.IsNullOrEmpty(_state.DraftSecret))
		{
			values[GenericKeys.Secret] = ConfigFlowValue.Secret(_state.DraftSecret);
		}

		if (_state.PendingImport?.ExtraSecretHeadersJson is { Length: > 0 } extraHeaders)
		{
			values[GenericKeys.ExtraSecretHeaders] = ConfigFlowValue.Secret(extraHeaders);
		}

		if (_state.PendingImport?.ExtraQueryParamsJson is { Length: > 0 } extraQuery)
		{
			values[GenericKeys.ExtraQueryParams] = ConfigFlowValue.Secret(extraQuery);
		}

		var completed = ConfigFlowResult.Complete(name, values);
		_state.PendingImport = null;
		_state.DraftSecret = null;
		_state.DraftSecretMasked = false;
		return completed;
	}

	private ProviderConnection BuildDraftConnection(string? mappingJson)
	{
		var settings = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var key in _genericFieldKeys)
		{
			if (_state.Draft.GetValueOrDefault(key) is { Length: > 0 } value)
			{
				settings[key] = value;
			}
		}

		if (mappingJson is not null)
		{
			settings[GenericKeys.MappingJson] = mappingJson;
		}

		var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
		if (!string.IsNullOrEmpty(_state.DraftSecret))
		{
			secrets[GenericKeys.Secret] = _state.DraftSecret;
		}

		if (_state.PendingImport?.ExtraSecretHeadersJson is { Length: > 0 } extraHeaders)
		{
			secrets[GenericKeys.ExtraSecretHeaders] = extraHeaders;
		}

		if (_state.PendingImport?.ExtraQueryParamsJson is { Length: > 0 } extraQuery)
		{
			secrets[GenericKeys.ExtraQueryParams] = extraQuery;
		}

		return new ProviderConnection
		{
			Id = Guid.NewGuid(),
			Name = _state.Name ?? "draft",
			ProviderId = GenericJsonProvider.ProviderId,
			Settings = settings,
			Secrets = secrets
		};
	}

	private static string BuildPreviewSummary(GenericPreviewResult preview)
	{
		var builder = new System.Text.StringBuilder();
		if (preview.Metrics.Count == 0)
		{
			builder.Append(LocalizedTexts.Resolve(Strings.Setup.Generic.PreviewNoMetrics()));
		}
		else
		{
			builder.AppendLine(LocalizedTexts.Resolve(Strings.Setup.Generic.PreviewExtractedHeader()));
			foreach (var metric in preview.Metrics)
			{
				builder.AppendLine(LocalizedTexts.Resolve(Strings.Setup.Generic.PreviewSummaryLine(
					LocalizedText.FromLiteral(metric.Label),
					LocalizedText.FromLiteral(UsageText.ValueText(metric)))));
			}
		}

		if (preview.ModelCount > 0)
		{
			builder.AppendLine(LocalizedTexts.Resolve(Strings.Setup.Generic.PreviewModelsLine(LocalizedText.FromLiteral(preview.ModelCount.ToString(CultureInfo.InvariantCulture)))));
		}

		return builder.ToString().TrimEnd();
	}

	private static int ReadRefresh(IReadOnlyDictionary<string, object?> input, ProviderDescriptor descriptor, out string? error)
	{
		error = null;
		var value = FlowInput.Number(input, RefreshKey);
		if (value is null)
		{
			return descriptor.DefaultRefreshSeconds;
		}

		if (double.IsNaN(value.Value) || double.IsInfinity(value.Value) || value < descriptor.MinimumRefreshSeconds || value > 86400)
		{
			error = "range";
			return descriptor.DefaultRefreshSeconds;
		}

		return (int)Math.Round(value.Value);
	}

	private static ConfigFlowResult FieldError(ConfigFlowStep step, string field, LocalizedText message)
	{
		return ConfigFlowResult.Error(step, message, new Dictionary<string, LocalizedText> { [field] = message });
	}

	private ConfigFlowStep ProviderStepDefinition()
	{
		var options = _providers.Groups
			.Select(group => new ActionParameterOption { Value = group.Id, Label = group.Name })
			.ToList();

		return new ConfigFlowStep
		{
			StepId = ProviderStep,
			Title = Strings.Setup.Provider.Title(),
			Description = Strings.Setup.Provider.Description(),
			Fields =
			[
				ActionParameter.Choice(ProviderGroupField, options, label: Strings.Setup.Provider.Label(), required: true)
			]
		};
	}

	private ConfigFlowStep SignInStepDefinition(ProviderGroup group)
	{
		var options = group.ProviderIds
			.Select(providerId => _providers.FindDescriptor(providerId)!)
			.Select(descriptor =>
			{
				// Choice option labels are plain localized text in the host UI: compose the resolved
				// string as a literal so the suffix never reaches the picker as an unresolved template.
				var label = LocalizedTexts.Resolve(descriptor.SignInLabel ?? descriptor.DisplayName);
				if (descriptor.Experimental)
				{
					label = label + " " + LocalizedTexts.Resolve(Strings.Setup.SignIn.ExperimentalSuffix());
				}

				return new ActionParameterOption
				{
					Value = descriptor.Id,
					Label = LocalizedText.FromLiteral(label)
				};
			})
			.ToList();

		var experimental = group.ProviderIds.Any(providerId => _providers.FindDescriptor(providerId) is { Experimental: true });
		return new ConfigFlowStep
		{
			StepId = SignInStep,
			Title = Strings.Setup.SignIn.Title(),
			Description = LocalizedText.FromLiteral(LocalizedTexts.Resolve(Strings.Setup.SignIn.Description(group.Name))),
			Instructions = experimental ? ExperimentalInstructions() : [],
			Links = experimental ? ExperimentalLinks() : [],
			Fields =
			[
				ActionParameter.Choice(ProviderKey, options, label: Strings.Setup.SignIn.Label(), required: true)
			]
		};
	}

	private static ConfigFlowInstruction[] ExperimentalInstructions()
	{
		return
		[
			new ConfigFlowInstruction
			{
				Text = LocalizedText.FromLiteral(LocalizedTexts.Resolve(Strings.Setup.Experimental.Feedback()))
			},
			new ConfigFlowInstruction
			{
				Text = LocalizedText.FromLiteral(LocalizedTexts.Resolve(Strings.Setup.Experimental.LogsGuide()))
			}
		];
	}

	private static ConfigFlowLink[] ExperimentalLinks()
	{
		return
		[
			new ConfigFlowLink
			{
				Label = LocalizedText.FromLiteral(LocalizedTexts.Resolve(Strings.Setup.Experimental.DiscordLink())),
				Url = CommunityLinks.DiscordUrl
			},
			new ConfigFlowLink
			{
				Label = LocalizedText.FromLiteral(LocalizedTexts.Resolve(Strings.Setup.Experimental.IssueLink())),
				Url = CommunityLinks.ExperimentalIssueUrl
			}
		];
	}

	private ConfigFlowStep AccountStepDefinition(ProviderDescriptor descriptor)
	{
		var description = descriptor.Experimental
			? LocalizedText.FromLiteral(LocalizedTexts.Resolve(descriptor.Description) + " " + LocalizedTexts.Resolve(Strings.Setup.ApiKey.Experimental()))
			: descriptor.Description;

		ActionParameter[] credentialFields = descriptor.Credential switch
		{
			ProviderCredentialKind.LocalSignIn => [],
			ProviderCredentialKind.SessionCookie =>
			[
				ActionParameter.Secret(ApiKeyField, label: Strings.Setup.SessionCookie.Label(), description: Strings.Setup.SessionCookie.Description())
			],
			_ =>
			[
				ActionParameter.Secret(ApiKeyField, label: Strings.Setup.ApiKey.Label(), description: Strings.Setup.ApiKey.Description())
			]
		};

		var instructions = new List<ConfigFlowInstruction>();
		switch (descriptor.Credential)
		{
			case ProviderCredentialKind.LocalSignIn:
				instructions.Add(new ConfigFlowInstruction { Text = LocalizedText.FromLiteral(LocalizedTexts.Resolve(Strings.Setup.LocalSignIn.Instructions())) });
				break;
			case ProviderCredentialKind.SessionCookie:
				instructions.Add(new ConfigFlowInstruction { Text = LocalizedText.FromLiteral(LocalizedTexts.Resolve(Strings.Setup.SessionCookie.Instructions())) });
				break;
		}

		var links = new List<ConfigFlowLink>();
		if (descriptor.Credential == ProviderCredentialKind.SessionCookie &&
			(descriptor.UsageDashboardUrl ?? descriptor.ConsoleUrl) is { Length: > 0 } dashboardUrl)
		{
			links.Add(new ConfigFlowLink
			{
				Label = LocalizedText.FromLiteral(LocalizedTexts.Resolve(Strings.Setup.SessionCookie.OpenDashboard())),
				Url = dashboardUrl
			});
		}

		if (descriptor.Experimental)
		{
			instructions.AddRange(ExperimentalInstructions());
			links.AddRange(ExperimentalLinks());
		}

		var fields = new List<ActionParameter>
		{
			ActionParameter.Text(NameKey, label: Strings.Setup.Name.Label(), description: Strings.Setup.Name.Description(), required: true, maxLength: 100, defaultValue: _state.Name)
		};
		fields.AddRange(credentialFields);
		if (descriptor.Credential is ProviderCredentialKind.LocalSignIn or ProviderCredentialKind.SessionCookie)
		{
			fields.Add(ActionParameter.Toggle(
				ConsentField,
				label: Strings.Setup.Consent.Label(),
				description: Strings.Setup.Consent.Description(),
				defaultValue: false));
		}

		return new ConfigFlowStep
		{
			StepId = AccountStep,
			Title = Strings.Setup.Account.Title(),
			Description = description,
			Instructions = instructions,
			Links = links,
			Fields = fields,
			AdvancedFields =
			[
				ActionParameter.Number(
					RefreshKey,
					label: Strings.Setup.Refresh.Label(),
					description: Strings.Setup.Refresh.Description(Literal(FlowInput.Invariant(descriptor.MinimumRefreshSeconds))),
					min: descriptor.MinimumRefreshSeconds,
					max: 86400,
					step: 60,
					defaultValue: _state.RefreshSeconds ?? descriptor.DefaultRefreshSeconds)
			]
		};
	}

	private static ConfigFlowStep GenericImportStepDefinition()
	{
		return new ConfigFlowStep
		{
			StepId = GenericImportStep,
			Title = Strings.Setup.Generic.ImportTitle(),
			Description = Strings.Setup.Generic.ImportDescription(),
			Fields =
			[
				ActionParameter.MultilineText(CurlPasteKey, label: Strings.Setup.Generic.CurlLabel(), maxLength: 20000)
			]
		};
	}

	private ConfigFlowStep GenericConnectionStepDefinition()
	{
		var descriptor = _providers.FindDescriptor(GenericJsonProvider.ProviderId)!;
		var import = _state.PendingImport;

		string Value(string key, Func<CurlImport, string?> fromImport, string fallback)
		{
			if (_state.Draft.TryGetValue(key, out var draft))
			{
				return draft;
			}

			return (import is null ? null : fromImport(import)) ?? fallback;
		}

		var auth = Value(GenericKeys.Auth, item => item.Auth, "none");

		return new ConfigFlowStep
		{
			StepId = GenericConnectionStep,
			Title = Strings.Setup.Generic.ConnectionTitle(),
			Description = Strings.Setup.Generic.ConnectionDescription(),
			Fields =
			[
				ActionParameter.Text(NameKey, label: Strings.Setup.Name.Label(), description: Strings.Setup.Name.Description(), required: true, maxLength: 100, defaultValue: _state.Name ?? string.Empty),
				ActionParameter.Text(GenericKeys.Url, label: Strings.Setup.Generic.Url.Label(), description: Strings.Setup.Generic.Url.Description(), placeholder: Strings.Setup.Generic.UrlPlaceholder(), defaultValue: Value(GenericKeys.Url, item => item.Url, string.Empty), required: true),
				ActionParameter.Choice(
					GenericKeys.Method,
					[
						new ActionParameterOption { Value = "GET", Label = LocalizedText.FromLiteral("GET") },
						new ActionParameterOption { Value = "POST", Label = LocalizedText.FromLiteral("POST") }
					],
					label: Strings.Setup.Generic.Method.Label(),
					defaultValue: Value(GenericKeys.Method, item => item.Method, "GET")),
				ActionParameter.Choice(
					GenericKeys.Auth,
					[
						new ActionParameterOption { Value = "none", Label = Strings.Setup.Generic.Auth.None() },
						new ActionParameterOption { Value = "bearer", Label = Strings.Setup.Generic.Auth.Bearer() },
						new ActionParameterOption { Value = "header", Label = Strings.Setup.Generic.Auth.Header() },
						new ActionParameterOption { Value = "query", Label = Strings.Setup.Generic.Auth.Query() },
						new ActionParameterOption { Value = "basic", Label = Strings.Setup.Generic.Auth.Basic() },
						new ActionParameterOption { Value = "cookie", Label = Strings.Setup.Generic.Auth.Cookie() },
						new ActionParameterOption { Value = "custom", Label = Strings.Setup.Generic.Auth.Custom() }
					],
					label: Strings.Setup.Generic.Auth.Label(),
					description: Strings.Setup.Generic.Auth.Description(),
					defaultValue: auth),
				ActionParameter.Text(GenericKeys.HeaderName, label: Strings.Setup.Generic.HeaderName.Label(), description: Strings.Setup.Generic.HeaderName.Description(), defaultValue: Value(GenericKeys.HeaderName, item => item.HeaderName, string.Empty))
					.OnlyWhen(GenericKeys.Auth, "header", "custom"),
				ActionParameter.Text(GenericKeys.QueryParam, label: Strings.Setup.Generic.QueryParam.Label(), defaultValue: Value(GenericKeys.QueryParam, item => item.QueryParam, string.Empty))
					.OnlyWhen(GenericKeys.Auth, "query"),
				ActionParameter.Text(GenericKeys.Username, label: Strings.Setup.Generic.Username.Label(), defaultValue: Value(GenericKeys.Username, item => item.Username, string.Empty))
					.OnlyWhen(GenericKeys.Auth, "basic"),
				ActionParameter.Secret(GenericKeys.Secret, label: Strings.Setup.Generic.Secret.Label(), description: Strings.Setup.Generic.Secret.Description()),
				ActionParameter.Toggle(GenericKeys.AllowInsecureHttp, label: Strings.Setup.Generic.AllowInsecure.Label(), description: Strings.Setup.Generic.AllowInsecure.Description(), defaultValue: false)
			],
			AdvancedFields =
			[
				ActionParameter.MultilineText(GenericKeys.HeadersJson, label: Strings.Setup.Generic.Headers.Label(), description: Strings.Setup.Generic.Headers.Description(), defaultValue: Value(GenericKeys.HeadersJson, item => item.HeadersJson, string.Empty)),
				ActionParameter.MultilineText(GenericKeys.Body, label: Strings.Setup.Generic.Body.Label(), description: Strings.Setup.Generic.Body.Description(), defaultValue: Value(GenericKeys.Body, item => item.Body, string.Empty)),
				ActionParameter.MultilineText(GenericKeys.LinksJson, label: Strings.Setup.Generic.Links.Label(), description: Strings.Setup.Generic.Links.Description(), defaultValue: Value(GenericKeys.LinksJson, _ => null, string.Empty)),
				ActionParameter.Text(GenericKeys.StatusFeedUrl, label: Strings.Setup.Generic.StatusFeed.Label(), description: Strings.Setup.Generic.StatusFeed.Description(), defaultValue: Value(GenericKeys.StatusFeedUrl, _ => null, string.Empty)),
				ActionParameter.Number(
					RefreshKey,
					label: Strings.Setup.Refresh.Label(),
					description: Strings.Setup.Refresh.Description(Literal(FlowInput.Invariant(descriptor.MinimumRefreshSeconds))),
					min: descriptor.MinimumRefreshSeconds,
					max: 86400,
					step: 60,
					defaultValue: int.TryParse(_state.Draft.GetValueOrDefault(RefreshKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var stored) ? stored : descriptor.DefaultRefreshSeconds)
			]
		};
	}

	private ConfigFlowStep GenericMetricsStepDefinition()
	{
		string Metric(string key)
		{
			return _state.DraftMetric.GetValueOrDefault(key) ?? string.Empty;
		}

		var aggregate = Metric(GenericKeys.MetricAggregate) is { Length: > 0 } storedAggregate ? storedAggregate : "first";
		var direction = Metric(GenericKeys.MetricDirection) is { Length: > 0 } storedDirection ? storedDirection : "used";

		return new ConfigFlowStep
		{
			StepId = GenericMetricsStep,
			Title = Strings.Setup.Generic.MetricsTitle(),
			Description = Strings.Setup.Generic.MetricsDescription(),
			Fields =
			[
				ActionParameter.Text(GenericKeys.MetricId, label: Strings.Setup.Generic.MetricId.Label(), description: Strings.Setup.Generic.MetricId.Description(), placeholder: Strings.Setup.Generic.MetricIdPlaceholder(), defaultValue: Metric(GenericKeys.MetricId), required: true, maxLength: 48),
				ActionParameter.Text(GenericKeys.MetricPath, label: Strings.Setup.Generic.MetricPath.Label(), description: Strings.Setup.Generic.MetricPath.Description(), placeholder: Strings.Setup.Generic.MetricPathPlaceholder(), defaultValue: Metric(GenericKeys.MetricPath), required: true),
				ActionParameter.Text(GenericKeys.MetricLabel, label: Strings.Setup.Generic.MetricLabel.Label(), description: Strings.Setup.Generic.MetricLabel.Description(), placeholder: Strings.Setup.Generic.MetricLabelPlaceholder(), defaultValue: Metric(GenericKeys.MetricLabel), maxLength: 80),
				ActionParameter.Choice(
					GenericKeys.MetricAggregate,
					[
						new ActionParameterOption { Value = "first", Label = Strings.Setup.Generic.Aggregate.First() },
						new ActionParameterOption { Value = "sum", Label = Strings.Setup.Generic.Aggregate.Sum() },
						new ActionParameterOption { Value = "count", Label = Strings.Setup.Generic.Aggregate.Count() },
						new ActionParameterOption { Value = "min", Label = Strings.Setup.Generic.Aggregate.Min() },
						new ActionParameterOption { Value = "max", Label = Strings.Setup.Generic.Aggregate.Max() }
					],
					label: Strings.Setup.Generic.MetricAggregate.Label(),
					defaultValue: aggregate),
				ActionParameter.Text(GenericKeys.MetricUnit, label: Strings.Setup.Generic.MetricUnit.Label(), description: Strings.Setup.Generic.MetricUnit.Description(), placeholder: Strings.Setup.Generic.MetricUnitPlaceholder(), defaultValue: Metric(GenericKeys.MetricUnit), maxLength: 16),
				ActionParameter.Choice(
					GenericKeys.MetricDirection,
					[
						new ActionParameterOption { Value = "used", Label = Strings.Setup.Generic.Direction.Used() },
						new ActionParameterOption { Value = "remaining", Label = Strings.Setup.Generic.Direction.Remaining() }
					],
					label: Strings.Setup.Generic.MetricDirection.Label(),
					defaultValue: direction),
				ActionParameter.Text(GenericKeys.MetricPercentPath, label: Strings.Setup.Generic.MetricPercentPath.Label(), description: Strings.Setup.Generic.MetricPercentPath.Description(), defaultValue: Metric(GenericKeys.MetricPercentPath)),
				ActionParameter.Text(GenericKeys.MetricLimitPath, label: Strings.Setup.Generic.MetricLimitPath.Label(), description: Strings.Setup.Generic.MetricLimitPath.Description(), defaultValue: Metric(GenericKeys.MetricLimitPath))
			],
			AdvancedFields =
			[
				ActionParameter.Text(GenericKeys.MetricWindow, label: Strings.Setup.Generic.MetricWindow.Label(), defaultValue: Metric(GenericKeys.MetricWindow), maxLength: 60),
				ActionParameter.Text(GenericKeys.MetricScope, label: Strings.Setup.Generic.MetricScope.Label(), defaultValue: Metric(GenericKeys.MetricScope), maxLength: 60),
				ActionParameter.Text(GenericKeys.MetricResetsAtPath, label: Strings.Setup.Generic.MetricResetsAtPath.Label(), defaultValue: Metric(GenericKeys.MetricResetsAtPath)),
				ActionParameter.Text(GenericKeys.MetricExpiresAtPath, label: Strings.Setup.Generic.MetricExpiresAtPath.Label(), defaultValue: Metric(GenericKeys.MetricExpiresAtPath)),
				ActionParameter.Text(GenericKeys.MetricStatusPath, label: Strings.Setup.Generic.MetricStatusPath.Label(), defaultValue: Metric(GenericKeys.MetricStatusPath)),
				ActionParameter.Text(GenericKeys.MetricLimitReachedPath, label: Strings.Setup.Generic.MetricLimitReachedPath.Label(), defaultValue: Metric(GenericKeys.MetricLimitReachedPath)),
				ActionParameter.MultilineText(GenericKeys.MoreMetricsJson, label: Strings.Setup.Generic.MoreMetrics.Label(), description: Strings.Setup.Generic.MoreMetrics.Description(), defaultValue: Metric(GenericKeys.MoreMetricsJson)),
				ActionParameter.MultilineText(GenericKeys.ModelsJson, label: Strings.Setup.Generic.Models.Label(), description: Strings.Setup.Generic.Models.Description(), defaultValue: Metric(GenericKeys.ModelsJson))
			]
		};
	}

	private ConfigFlowStep GenericPreviewStepDefinition()
	{
		return new ConfigFlowStep
		{
			StepId = GenericPreviewStep,
			Title = Strings.Setup.Generic.PreviewTitle(),
			Description = Strings.Setup.Generic.PreviewDescription(),
			Instructions = _state.PreviewSummary is { Length: > 0 } summary
				? [new ConfigFlowInstruction { Text = LocalizedText.FromLiteral(summary) }]
				: [],
			Fields =
			[
				ActionParameter.Toggle(ConfirmKey, label: Strings.Setup.Generic.ConfirmLabel(), defaultValue: true)
			]
		};
	}

	private static LocalizedText UrlMessage(string? error)
	{
		return error switch
		{
			"url-required" => Strings.Setup.Generic.UrlRequired(),
			"url-invalid" => Strings.Setup.Generic.UrlInvalid(),
			"url-scheme" => Strings.Setup.Generic.UrlScheme(),
			"url-insecure" => Strings.Setup.Generic.UrlInsecure(),
			"url-userinfo" => Strings.Setup.Generic.UrlUserinfo(),
			_ => Strings.Setup.Generic.UrlInvalid()
		};
	}

	private static LocalizedText MappingMessage(string? error)
	{
		if (error is null)
		{
			return Strings.Setup.Generic.MappingInvalid(Literal("mapping-invalid"));
		}

		return error switch
		{
			"mapping-id-invalid" or "mapping-id-duplicate" or "mapping-metrics-empty" => Strings.Setup.Generic.MetricIdInvalid(),
			"mapping-path-invalid" => Strings.Setup.Generic.MetricPathInvalid(),
			"mapping-aggregate-invalid" => Strings.Setup.Generic.AggregateInvalid(),
			"mapping-direction-invalid" => Strings.Setup.Generic.DirectionInvalid(),
			"more-metrics-not-array" or "more-metrics-invalid-json" => Strings.Setup.Generic.MoreMetricsInvalid(),
			"models-mapping-invalid" or "mapping-models-invalid" or "mapping-models-path-invalid" => Strings.Setup.Generic.ModelsInvalid(),
			_ => Strings.Setup.Generic.MappingInvalid(Literal(error))
		};
	}

	private static string DescribeFailure(FailureCategory failure, string? detail)
	{
		var title = UsageText.FailureTitle(failure);
		return string.IsNullOrWhiteSpace(detail)
			? title
			: LocalizedTexts.Resolve(Strings.Errors.WithDetail(Literal(title), Literal(detail)));
	}

	private static LocalizedText Literal(string text) => LocalizedText.FromLiteral(text);

	private sealed class State
	{
		public string? ProviderGroupId { get; set; }

		public string? ProviderId { get; set; }

		public string? Name { get; set; }

		public int? RefreshSeconds { get; set; }

		public CurlImport? PendingImport { get; set; }

		public Dictionary<string, string> Draft { get; } = new(StringComparer.Ordinal);

		public Dictionary<string, string> DraftMetric { get; } = new(StringComparer.Ordinal);

		public string? DraftSecret { get; set; }

		public bool DraftSecretMasked { get; set; }

		public string? PreviewSummary { get; set; }
	}
}
