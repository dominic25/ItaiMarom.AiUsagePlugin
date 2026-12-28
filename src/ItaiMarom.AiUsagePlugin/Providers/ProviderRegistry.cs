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
		Groups = ProviderGroups.Build(Descriptors);
	}

	public IReadOnlyList<ProviderDescriptor> Descriptors { get; }

	/// <summary>Providers offered on the first setup step, each with its sign-in methods.</summary>
	public IReadOnlyList<ProviderGroup> Groups { get; }

	public ProviderGroup? FindGroup(string? id)
	{
		return id is not null ? Groups.FirstOrDefault(group => string.Equals(group.Id, id, StringComparison.Ordinal)) : null;
	}

	public ProviderGroup? GroupOf(string providerId)
	{
		return Groups.FirstOrDefault(group => group.ProviderIds.Contains(providerId, StringComparer.Ordinal));
	}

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
			new ProviderEntry(OpenAi(), new OpenAiProvider(httpClientFactory, time)),
			new ProviderEntry(Anthropic(), new AnthropicProvider(httpClientFactory, time)),
			new ProviderEntry(ClaudeCode(), new ClaudeCodeProvider(httpClientFactory, time)),
			new ProviderEntry(Codex(), new CodexProvider(httpClientFactory, time)),
			new ProviderEntry(GeminiCli(), new GeminiCliProvider(httpClientFactory, time)),
			new ProviderEntry(Antigravity(), new AntigravityProvider()),
			new ProviderEntry(ClaudeWeb(), new ClaudeWebProvider(httpClientFactory, time)),
			new ProviderEntry(ChatGptWeb(), new ChatGptWebProvider(httpClientFactory, time)),
			new ProviderEntry(GitHubCopilot(), new GitHubCopilotProvider(httpClientFactory, time)),
			new ProviderEntry(Cursor(), new CursorProvider(httpClientFactory, time)),
			new ProviderEntry(Mistral(), new MistralProvider(httpClientFactory, time)),
			new ProviderEntry(Xai(), new XaiProvider(httpClientFactory, time)),
			new ProviderEntry(Kimi(), new KimiProvider(httpClientFactory, time)),
			new ProviderEntry(VercelAiGateway(), new VercelAiGatewayProvider(httpClientFactory, time)),
			new ProviderEntry(MiniMax(), new MiniMaxProvider(httpClientFactory, time)),
			new ProviderEntry(MiniMaxAdmin(), new MiniMaxAdminProvider(httpClientFactory, time)),
			new ProviderEntry(MartLlm(), new MartLlmProvider(httpClientFactory, time)),
			new ProviderEntry(OpenRouter(), new OpenRouterProvider(httpClientFactory, time)),
			new ProviderEntry(DeepSeek(), new DeepSeekProvider(httpClientFactory, time)),
			new ProviderEntry(Synthetic(), new SyntheticProvider(httpClientFactory, time)),
			new ProviderEntry(Groq(), new GroqProvider(httpClientFactory, time)),
			new ProviderEntry(Zai(), new ZaiProvider(httpClientFactory, time, ZaiProvider.GlobalProviderId, ZaiProvider.GlobalBaseUrl)),
			new ProviderEntry(Zhipu(), new ZaiProvider(httpClientFactory, time, ZaiProvider.ChinaProviderId, ZaiProvider.ChinaBaseUrl))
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

	internal static ProviderDescriptor OpenAi()
	{
		return new ProviderDescriptor
		{
			Id = OpenAiProvider.ProviderId,
			DisplayName = Strings.Providers.OpenAi.Name(),
			Description = Strings.Providers.OpenAi.Description(),
			SignInLabel = Strings.Providers.OpenAi.SignIn(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://platform.openai.com/",
			UsageDashboardUrl = "https://platform.openai.com/usage",
			ApiKeysUrl = "https://platform.openai.com/settings/organization/admin-keys",
			StatusPageUrl = "https://status.openai.com/",
			StatusFeedUrl = "https://status.openai.com/api/v2/status.json"
		};
	}

	internal static ProviderDescriptor Anthropic()
	{
		return new ProviderDescriptor
		{
			Id = AnthropicProvider.ProviderId,
			DisplayName = Strings.Providers.Anthropic.Name(),
			Description = Strings.Providers.Anthropic.Description(),
			SignInLabel = Strings.Providers.Anthropic.SignIn(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://platform.claude.com/",
			UsageDashboardUrl = "https://platform.claude.com/spending/api-usage",
			ApiKeysUrl = "https://platform.claude.com/settings/admin-keys",
			StatusPageUrl = "https://status.anthropic.com/",
			StatusFeedUrl = "https://status.anthropic.com/api/v2/status.json"
		};
	}

	internal static ProviderDescriptor ClaudeCode()
	{
		return new ProviderDescriptor
		{
			Id = ClaudeCodeProvider.ProviderId,
			DisplayName = Strings.Providers.ClaudeCode.Name(),
			Description = Strings.Providers.ClaudeCode.Description(),
			SignInLabel = Strings.Providers.ClaudeCode.SignIn(),
			Experimental = true,
			Credential = ProviderCredentialKind.LocalSignIn,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://claude.ai/",
			UsageDashboardUrl = "https://claude.ai/settings/usage",
			StatusPageUrl = "https://status.anthropic.com/",
			StatusFeedUrl = "https://status.anthropic.com/api/v2/status.json"
		};
	}

	internal static ProviderDescriptor Codex()
	{
		return new ProviderDescriptor
		{
			Id = CodexProvider.ProviderId,
			DisplayName = Strings.Providers.Codex.Name(),
			Description = Strings.Providers.Codex.Description(),
			SignInLabel = Strings.Providers.Codex.SignIn(),
			Experimental = true,
			Credential = ProviderCredentialKind.LocalSignIn,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://chatgpt.com/",
			StatusPageUrl = "https://status.openai.com/",
			StatusFeedUrl = "https://status.openai.com/api/v2/status.json"
		};
	}

	internal static ProviderDescriptor GeminiCli()
	{
		return new ProviderDescriptor
		{
			Id = GeminiCliProvider.ProviderId,
			DisplayName = Strings.Providers.GeminiCli.Name(),
			Description = Strings.Providers.GeminiCli.Description(),
			SignInLabel = Strings.Providers.GeminiCli.SignIn(),
			Experimental = true,
			Credential = ProviderCredentialKind.LocalSignIn,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://gemini.google.com/"
		};
	}

	internal static ProviderDescriptor Antigravity()
	{
		return new ProviderDescriptor
		{
			Id = AntigravityProvider.ProviderId,
			DisplayName = Strings.Providers.Antigravity.Name(),
			Description = Strings.Providers.Antigravity.Description(),
			SignInLabel = Strings.Providers.Antigravity.SignIn(),
			Experimental = true,
			Credential = ProviderCredentialKind.LocalSignIn,
			MinimumRefreshSeconds = 120,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://antigravity.google/"
		};
	}

	internal static ProviderDescriptor ClaudeWeb()
	{
		return new ProviderDescriptor
		{
			Id = ClaudeWebProvider.ProviderId,
			DisplayName = Strings.Providers.ClaudeWeb.Name(),
			Description = Strings.Providers.ClaudeWeb.Description(),
			SignInLabel = Strings.Providers.ClaudeWeb.SignIn(),
			Experimental = true,
			Credential = ProviderCredentialKind.SessionCookie,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://claude.ai/",
			UsageDashboardUrl = "https://claude.ai/settings/usage",
			StatusPageUrl = "https://status.anthropic.com/",
			StatusFeedUrl = "https://status.anthropic.com/api/v2/status.json"
		};
	}

	internal static ProviderDescriptor ChatGptWeb()
	{
		return new ProviderDescriptor
		{
			Id = ChatGptWebProvider.ProviderId,
			DisplayName = Strings.Providers.ChatGptWeb.Name(),
			Description = Strings.Providers.ChatGptWeb.Description(),
			SignInLabel = Strings.Providers.ChatGptWeb.SignIn(),
			Experimental = true,
			Credential = ProviderCredentialKind.SessionCookie,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://chatgpt.com/",
			StatusPageUrl = "https://status.openai.com/",
			StatusFeedUrl = "https://status.openai.com/api/v2/status.json"
		};
	}

	internal static ProviderDescriptor GitHubCopilot()
	{
		return new ProviderDescriptor
		{
			Id = GitHubCopilotProvider.ProviderId,
			DisplayName = Strings.Providers.GitHubCopilot.Name(),
			Description = Strings.Providers.GitHubCopilot.Description(),
			Experimental = true,
			Credential = ProviderCredentialKind.LocalSignIn,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://github.com/settings/copilot",
			UsageDashboardUrl = "https://github.com/settings/copilot",
			StatusPageUrl = "https://www.githubstatus.com/",
			StatusFeedUrl = "https://www.githubstatus.com/api/v2/status.json"
		};
	}

	internal static ProviderDescriptor Cursor()
	{
		return new ProviderDescriptor
		{
			Id = CursorProvider.ProviderId,
			DisplayName = Strings.Providers.Cursor.Name(),
			Description = Strings.Providers.Cursor.Description(),
			Experimental = true,
			Credential = ProviderCredentialKind.SessionCookie,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://cursor.com/dashboard/usage",
			UsageDashboardUrl = "https://cursor.com/dashboard/usage"
		};
	}

	internal static ProviderDescriptor Mistral()
	{
		return new ProviderDescriptor
		{
			Id = MistralProvider.ProviderId,
			DisplayName = Strings.Providers.Mistral.Name(),
			Description = Strings.Providers.Mistral.Description(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://console.mistral.ai/",
			StatusPageUrl = "https://status.mistral.ai/",
			StatusFeedUrl = "https://status.mistral.ai/api/v2/status.json"
		};
	}

	internal static ProviderDescriptor Xai()
	{
		return new ProviderDescriptor
		{
			Id = XaiProvider.ProviderId,
			DisplayName = Strings.Providers.Xai.Name(),
			Description = Strings.Providers.Xai.Description(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://console.x.ai/",
			UsageDashboardUrl = "https://console.x.ai/team/default/billing"
		};
	}

	internal static ProviderDescriptor Kimi()
	{
		return new ProviderDescriptor
		{
			Id = KimiProvider.ProviderId,
			DisplayName = Strings.Providers.Kimi.Name(),
			Description = Strings.Providers.Kimi.Description(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://platform.kimi.ai/",
			ApiKeysUrl = "https://platform.kimi.ai/console/api-keys"
		};
	}

	internal static ProviderDescriptor VercelAiGateway()
	{
		return new ProviderDescriptor
		{
			Id = VercelAiGatewayProvider.ProviderId,
			DisplayName = Strings.Providers.VercelAiGateway.Name(),
			Description = Strings.Providers.VercelAiGateway.Description(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://vercel.com/dashboard",
			StatusPageUrl = "https://www.vercel-status.com/",
			StatusFeedUrl = "https://www.vercel-status.com/api/v2/status.json",
			SupportsModels = true
		};
	}

	internal static ProviderDescriptor Synthetic()
	{
		return new ProviderDescriptor
		{
			Id = SyntheticProvider.ProviderId,
			DisplayName = Strings.Providers.Synthetic.Name(),
			Description = Strings.Providers.Synthetic.Description(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://synthetic.new/",
			UsageDashboardUrl = "https://synthetic.new/billing/"
		};
	}

	internal static ProviderDescriptor Zai()
	{
		return new ProviderDescriptor
		{
			Id = ZaiProvider.GlobalProviderId,
			DisplayName = Strings.Providers.Zai.Name(),
			Description = Strings.Providers.Zai.Description(),
			SignInLabel = Strings.Providers.Zai.SignIn(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://z.ai/"
		};
	}

	internal static ProviderDescriptor Zhipu()
	{
		return new ProviderDescriptor
		{
			Id = ZaiProvider.ChinaProviderId,
			DisplayName = Strings.Providers.Zhipu.Name(),
			Description = Strings.Providers.Zhipu.Description(),
			SignInLabel = Strings.Providers.Zhipu.SignIn(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://open.bigmodel.cn/"
		};
	}

	internal static ProviderDescriptor Groq()
	{
		return new ProviderDescriptor
		{
			Id = GroqProvider.ProviderId,
			DisplayName = Strings.Providers.Groq.Name(),
			Description = Strings.Providers.Groq.Description(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 180,
			ConsoleUrl = "https://console.groq.com/",
			UsageDashboardUrl = "https://console.groq.com/settings/limits",
			ApiKeysUrl = "https://console.groq.com/keys",
			StatusPageUrl = "https://groqstatus.com/",
			StatusFeedUrl = "https://groqstatus.com/api/v2/status.json",
			SupportsModels = true
		};
	}

	internal static ProviderDescriptor MiniMax()
	{
		return new ProviderDescriptor
		{
			Id = MiniMaxProvider.ProviderId,
			DisplayName = Strings.Providers.MiniMax.Name(),
			Description = Strings.Providers.MiniMax.Description(),
			SignInLabel = Strings.Providers.MiniMax.SignIn(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://platform.minimax.io/",
			UsageDashboardUrl = "https://platform.minimax.io/console/usage"
		};
	}

	internal static ProviderDescriptor MiniMaxAdmin()
	{
		return new ProviderDescriptor
		{
			Id = MiniMaxAdminProvider.ProviderId,
			DisplayName = Strings.Providers.MiniMaxAdmin.Name(),
			Description = Strings.Providers.MiniMaxAdmin.Description(),
			SignInLabel = Strings.Providers.MiniMaxAdmin.SignIn(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://platform.minimax.io/"
		};
	}

	internal static ProviderDescriptor MartLlm()
	{
		return new ProviderDescriptor
		{
			Id = MartLlmProvider.ProviderId,
			DisplayName = Strings.Providers.MartLlm.Name(),
			Description = Strings.Providers.MartLlm.Description(),
			Experimental = true,
			MinimumRefreshSeconds = 60,
			DefaultRefreshSeconds = 300,
			ConsoleUrl = "https://martllm.com/",
			UsageDashboardUrl = "https://martllm.com/dashboard"
		};
	}
}
