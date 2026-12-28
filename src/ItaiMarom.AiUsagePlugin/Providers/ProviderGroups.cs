using MacroDeck.Localization;

namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>A provider brand/service the user picks first, with the sign-in methods (adapter ids) it offers.</summary>
internal sealed record ProviderGroup(string Id, LocalizedText Name, LocalizedText Description, IReadOnlyList<string> ProviderIds);

/// <summary>
/// The first setup step lists providers, not adapters: each group collects the ways to sign in to one
/// provider (API key, subscription/CLI sign-in, browser session cookie). Groups are UI-only; the stored
/// <c>provider</c> value stays the adapter id so existing connections and snapshots keep working.
/// </summary>
internal static class ProviderGroups
{
	public const string ClaudeId = "claude";
	public const string OpenAiId = "openai-chatgpt";
	public const string GoogleGeminiId = "google-gemini";
	public const string MiniMaxId = "minimax";
	public const string ZaiId = "zai";

	public static IReadOnlyList<ProviderGroup> Build(IReadOnlyList<ProviderDescriptor> descriptors)
	{
		var byId = descriptors.ToDictionary(descriptor => descriptor.Id, StringComparer.Ordinal);
		var groups = new List<ProviderGroup>();

		void Single(string providerId)
		{
			if (byId.TryGetValue(providerId, out var descriptor))
			{
				groups.Add(new ProviderGroup(providerId, descriptor.DisplayName, descriptor.Description, [providerId]));
			}
		}

		void Multi(string id, LocalizedText name, LocalizedText description, params string[] providerIds)
		{
			var present = providerIds.Where(byId.ContainsKey).ToList();
			if (present.Count > 0)
			{
				groups.Add(new ProviderGroup(id, name, description, present));
			}
		}

		Single(OpenCodeGoProvider.ProviderId);
		Single(GenericJsonProvider.ProviderId);
		Multi(
			ClaudeId,
			Strings.ProviderGroups.Claude.Name(),
			Strings.ProviderGroups.Claude.Description(),
			AnthropicProvider.ProviderId,
			ClaudeCodeProvider.ProviderId,
			ClaudeWebProvider.ProviderId);
		Multi(
			OpenAiId,
			Strings.ProviderGroups.OpenAi.Name(),
			Strings.ProviderGroups.OpenAi.Description(),
			OpenAiProvider.ProviderId,
			CodexProvider.ProviderId,
			ChatGptWebProvider.ProviderId);
		Multi(
			GoogleGeminiId,
			Strings.ProviderGroups.GoogleGemini.Name(),
			Strings.ProviderGroups.GoogleGemini.Description(),
			GeminiCliProvider.ProviderId,
			AntigravityProvider.ProviderId);
		Single(GitHubCopilotProvider.ProviderId);
		Single(CursorProvider.ProviderId);
		Single(XaiProvider.ProviderId);
		Single(MistralProvider.ProviderId);
		Multi(
			MiniMaxId,
			Strings.ProviderGroups.MiniMax.Name(),
			Strings.ProviderGroups.MiniMax.Description(),
			MiniMaxProvider.ProviderId,
			MiniMaxAdminProvider.ProviderId);
		Single(KimiProvider.ProviderId);
		Multi(
			ZaiId,
			Strings.ProviderGroups.Zai.Name(),
			Strings.ProviderGroups.Zai.Description(),
			ZaiProvider.GlobalProviderId,
			ZaiProvider.ChinaProviderId);
		Single(OpenRouterProvider.ProviderId);
		Single(DeepSeekProvider.ProviderId);
		Single(VercelAiGatewayProvider.ProviderId);
		Single(SyntheticProvider.ProviderId);
		Single(GroqProvider.ProviderId);
		Single(MartLlmProvider.ProviderId);

		// Never hide a descriptor that was added to the registry without being placed in a named group:
		// it still gets its own single-method group until someone groups it intentionally.
		var grouped = groups.SelectMany(group => group.ProviderIds).ToHashSet(StringComparer.Ordinal);
		foreach (var descriptor in descriptors)
		{
			if (grouped.Add(descriptor.Id))
			{
				groups.Add(new ProviderGroup(descriptor.Id, descriptor.DisplayName, descriptor.Description, [descriptor.Id]));
			}
		}

		return groups;
	}
}
