namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>Setting and secret keys stored in a config entry. Changing a key strands saved entries.</summary>
internal static class ConnectionKeys
{
	/// <summary>Plain setting holding the provider group id chosen on the first setup step.</summary>
	public const string ProviderGroup = "providerGroup";

	/// <summary>Plain setting holding the provider adapter id (the chosen sign-in method).</summary>
	public const string Provider = "provider";

	/// <summary>Plain setting holding the requested refresh interval in seconds.</summary>
	public const string RefreshSeconds = "refreshSeconds";

	/// <summary>Secret holding an API key for key-based providers.</summary>
	public const string ApiKey = "apiKey";
}

internal static class HttpClientNames
{
	/// <summary>Named client with redirects disabled and no client-level timeout.</summary>
	public const string Provider = "ai-usage-provider";
}
