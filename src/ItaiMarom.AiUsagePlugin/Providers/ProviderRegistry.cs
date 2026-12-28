namespace ItaiMarom.AiUsagePlugin.Providers;

internal sealed record ProviderEntry(ProviderDescriptor Descriptor, IUsageProvider Provider);

/// <summary>Every provider adapter the plugin ships, keyed by the id stored in each config entry.</summary>
internal sealed class ProviderRegistry
{
	private readonly Dictionary<string, ProviderEntry> _entries;

	public ProviderRegistry(IEnumerable<ProviderEntry> entries)
	{
		_entries = entries.ToDictionary(entry => entry.Descriptor.Id, StringComparer.Ordinal);
		Descriptors = [.. _entries.Values.Select(entry => entry.Descriptor)];
	}

	public IReadOnlyList<ProviderDescriptor> Descriptors { get; }

	public ProviderDescriptor? FindDescriptor(string? id)
	{
		return id is not null && _entries.TryGetValue(id, out var entry) ? entry.Descriptor : null;
	}

	public IUsageProvider? FindProvider(string? id)
	{
		return id is not null && _entries.TryGetValue(id, out var entry) ? entry.Provider : null;
	}

	public IModelsProvider? FindModelsProvider(string? id)
	{
		return id is not null && _entries.TryGetValue(id, out var entry) ? entry.Provider as IModelsProvider : null;
	}

	public static ProviderRegistry CreateDefault(IHttpClientFactory httpClientFactory, TimeProvider time)
	{
		return new ProviderRegistry(
		[
			new ProviderEntry(OpenCodeGo(), new OpenCodeGoProvider(httpClientFactory, time)),
			new ProviderEntry(Generic(), new GenericJsonProvider(httpClientFactory, time)),
			new ProviderEntry(OpenRouter(), new OpenRouterProvider(httpClientFactory, time)),
			new ProviderEntry(DeepSeek(), new DeepSeekProvider(httpClientFactory, time))
		]);
	}

	internal static ProviderDescriptor OpenCodeGo()
	{
		return new ProviderDescriptor
		{
			Id = OpenCodeGoProvider.ProviderId,
			DisplayName = Strings.Providers.OpenCodeGo.Name(),
			Description = Strings.Providers.OpenCodeGo.Description(),
			Experimental = false,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://opencode.ai/console",
			UsageDashboardUrl = "https://opencode.ai/console/go",
			ApiKeysUrl = "https://opencode.ai/console/api",
			SupportsModels = true
		};
	}

	internal static ProviderDescriptor Generic()
	{
		return new ProviderDescriptor
		{
			Id = GenericJsonProvider.ProviderId,
			DisplayName = Strings.Providers.Generic.Name(),
			Description = Strings.Providers.Generic.Description(),
			Experimental = false,
			MinimumRefreshSeconds = 30,
			DefaultRefreshSeconds = 300,
			SupportsModels = true,
			SupportsStatus = true,
			IsUserConfiguredEndpoint = true
		};
	}

	internal static ProviderDescriptor OpenRouter()
	{
		return new ProviderDescriptor
		{
			Id = OpenRouterProvider.ProviderId,
			DisplayName = Strings.Providers.OpenRouter.Name(),
			Description = Strings.Providers.OpenRouter.Description(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://openrouter.ai/",
			UsageDashboardUrl = "https://openrouter.ai/activity",
			ApiKeysUrl = "https://openrouter.ai/settings/keys",
			StatusPageUrl = "https://status.openrouter.ai/",
			SupportsModels = true
		};
	}

	internal static ProviderDescriptor DeepSeek()
	{
		return new ProviderDescriptor
		{
			Id = DeepSeekProvider.ProviderId,
			DisplayName = Strings.Providers.DeepSeek.Name(),
			Description = Strings.Providers.DeepSeek.Description(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://platform.deepseek.com/",
			UsageDashboardUrl = "https://platform.deepseek.com/usage",
			ApiKeysUrl = "https://platform.deepseek.com/api_keys",
			StatusPageUrl = "https://status.deepseek.com/",
			SupportsModels = true
		};
	}
}
