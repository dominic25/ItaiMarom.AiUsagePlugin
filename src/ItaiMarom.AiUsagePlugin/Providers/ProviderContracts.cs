using ItaiMarom.AiUsagePlugin.Domain;
using MacroDeck.Localization;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>The result of one read-only usage fetch. Failures carry a technical detail, never prose for the UI.</summary>
internal sealed record ProviderUsageResult
{
	public bool Succeeded { get; init; }

	public IReadOnlyList<MetricSnapshot> Metrics { get; init; } = [];

	/// <summary>Read-only credential inventory the provider's usage response exposes (keys, workspaces, budgets).</summary>
	public IReadOnlyList<InventoryItem> Inventory { get; init; } = [];

	public FailureCategory Failure { get; init; } = FailureCategory.None;

	/// <summary>Short technical or provider-supplied detail, for example "HTTP 503". Never a secret or body.</summary>
	public string? FailureDetail { get; init; }

	public DateTimeOffset? RetryAfter { get; init; }

	public static ProviderUsageResult Success(IReadOnlyList<MetricSnapshot> metrics, IReadOnlyList<InventoryItem>? inventory = null)
	{
		return new ProviderUsageResult { Succeeded = true, Metrics = metrics, Inventory = inventory ?? [] };
	}

	public static ProviderUsageResult Failed(
		FailureCategory category,
		string? detail = null,
		DateTimeOffset? retryAfter = null)
	{
		return new ProviderUsageResult
		{
			Succeeded = false,
			Failure = category,
			FailureDetail = detail,
			RetryAfter = retryAfter
		};
	}
}

internal sealed record ProviderModelsResult
{
	public bool Succeeded { get; init; }

	public IReadOnlyList<ModelInfo> Models { get; init; } = [];

	public FailureCategory Failure { get; init; } = FailureCategory.None;

	public string? FailureDetail { get; init; }

	public static ProviderModelsResult Success(IReadOnlyList<ModelInfo> models)
	{
		return new ProviderModelsResult { Succeeded = true, Models = models };
	}

	public static ProviderModelsResult Failed(FailureCategory category, string? detail = null)
	{
		return new ProviderModelsResult { Succeeded = false, Failure = category, FailureDetail = detail };
	}
}

/// <summary>Read-only access to one provider's usage endpoint. Implementations never run inference.</summary>
internal interface IUsageProvider
{
	string Id { get; }

	Task<ProviderUsageResult> FetchUsageAsync(ProviderConnection connection, CancellationToken cancellationToken);
}

/// <summary>Optional capability: a provider that lists its models through a read-only endpoint.</summary>
internal interface IModelsProvider
{
	Task<ProviderModelsResult> FetchModelsAsync(ProviderConnection connection, CancellationToken cancellationToken);
}

/// <summary>How the setup flow collects (or reuses) the credential for a provider.</summary>
internal enum ProviderCredentialKind
{
	/// <summary>An API key saved in the encrypted <c>apiKey</c> field.</summary>
	ApiKey,

	/// <summary>A browser session cookie saved in the encrypted <c>apiKey</c> field.</summary>
	SessionCookie,

	/// <summary>No secret in the plugin: the provider CLI already signed in on this computer.</summary>
	LocalSignIn
}

/// <summary>Static description of a provider: identity, picker copy, refresh bounds and quick links.</summary>
internal sealed record ProviderDescriptor
{
	public required string Id { get; init; }

	public required LocalizedText DisplayName { get; init; }

	public required LocalizedText Description { get; init; }

	/// <summary>Short sign-in method label shown on the second setup step when the provider has several methods.</summary>
	public LocalizedText? SignInLabel { get; init; }

	/// <summary>
	/// Experimental providers are built from published documentation but have not been live-verified by
	/// the publisher. They are labelled in the picker and in the Store listing.
	/// </summary>
	public bool Experimental { get; init; }

	public int MinimumRefreshSeconds { get; init; } = 60;

	public int DefaultRefreshSeconds { get; init; } = 300;

	public string? ConsoleUrl { get; init; }

	public string? UsageDashboardUrl { get; init; }

	public string? ApiKeysUrl { get; init; }

	public string? StatusPageUrl { get; init; }

	/// <summary>Optional Statuspage-compatible JSON feed for a built-in provider's status.</summary>
	public string? StatusFeedUrl { get; init; }

	public bool SupportsModels { get; init; }

	public bool SupportsStatus { get; init; }

	/// <summary>True when the connection's own settings hold the endpoint and mapping (the generic connector).</summary>
	public bool IsUserConfiguredEndpoint { get; init; }

	/// <summary>What the setup flow asks for: an API key, a browser session cookie or nothing (local sign-in).</summary>
	public ProviderCredentialKind Credential { get; init; } = ProviderCredentialKind.ApiKey;
}

/// <summary>A provider's status feed and its current reading, when the provider publishes one.</summary>
internal interface IStatusFeed
{
	string SourceName { get; }

	Uri FeedUri { get; }

	Task<ProviderStatusSnapshot> FetchAsync(CancellationToken cancellationToken);
}
