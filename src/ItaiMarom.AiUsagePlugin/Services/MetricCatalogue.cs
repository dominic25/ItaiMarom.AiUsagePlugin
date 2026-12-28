using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Providers;

namespace ItaiMarom.AiUsagePlugin.Services;

internal sealed record KnownMetric(string Id, string Label, string Unit, bool LimitReached);

/// <summary>
/// The metric ids a connection can offer before (or without) a snapshot: live snapshot metrics first,
/// then the provider's documented meters or the generic mapping's metric ids.
/// </summary>
internal static class MetricCatalogue
{
	private static readonly string[] _deepSeekCurrencies = ["USD", "CNY"];

	public static IReadOnlyList<KnownMetric> Known(ProviderConnection connection, ConnectionSnapshot? snapshot)
	{
		if (snapshot is { Metrics.Count: > 0 })
		{
			return
			[
				.. snapshot.Metrics.Select(metric => new KnownMetric(metric.Id, metric.Label, UsageText.UnitOf(metric), metric.LimitReached))
			];
		}

		return Static(connection);
	}

	/// <summary>
	/// The provider's documented meters, used for eager variable declarations before a snapshot exists.
	/// Only metrics an adapter can actually map are listed, so a declared variable never invents a meter.
	/// </summary>
	public static IReadOnlyList<KnownMetric> Static(ProviderConnection connection)
	{
		switch (connection.ProviderId)
		{
			case OpenCodeGoProvider.ProviderId:
				return
				[
					new KnownMetric("rolling", LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.RollingLabel()), "%", false),
					new KnownMetric("weekly", LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.WeeklyLabel()), "%", false),
					new KnownMetric("monthly", LocalizedTexts.Resolve(Strings.Providers.OpenCodeGo.MonthlyLabel()), "%", false)
				];

			case GenericJsonProvider.ProviderId:
				var mapping = GenericMapping.TryParse(connection.Setting(GenericKeys.MappingJson), out _);
				return mapping is not null
					? [.. mapping.Metrics.Select(metric => new KnownMetric(metric.Id, metric.Label, !string.IsNullOrEmpty(metric.Currency) ? metric.Currency : metric.Unit, false))]
					: [];

			case OpenAiProvider.ProviderId:
				return
				[
					new KnownMetric("cost.today", LocalizedTexts.Resolve(Strings.Providers.OpenAi.SpendToday()), "USD", false),
					new KnownMetric("cost.yesterday", LocalizedTexts.Resolve(Strings.Providers.OpenAi.SpendYesterday()), "USD", false),
					new KnownMetric("tokens.input.today", LocalizedTexts.Resolve(Strings.Providers.OpenAi.InputTokensToday()), "tokens", false),
					new KnownMetric("tokens.output.today", LocalizedTexts.Resolve(Strings.Providers.OpenAi.OutputTokensToday()), "tokens", false),
					new KnownMetric("requests.today", LocalizedTexts.Resolve(Strings.Providers.OpenAi.RequestsToday()), "requests", false)
				];

			case AnthropicProvider.ProviderId:
				return
				[
					new KnownMetric("cost.month", LocalizedTexts.Resolve(Strings.Providers.Anthropic.SpendThisMonth()), "USD", false),
					new KnownMetric("tokens.month", LocalizedTexts.Resolve(Strings.Providers.Anthropic.TokensThisMonth()), "tokens", false),
					new KnownMetric("requests.month", LocalizedTexts.Resolve(Strings.Providers.Anthropic.RequestsThisMonth()), "requests", false)
				];

			case ClaudeCodeProvider.ProviderId:
			case ClaudeWebProvider.ProviderId:
				return
				[
					new KnownMetric("five_hour", LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.FiveHour()), "%", false),
					new KnownMetric("weekly", LocalizedTexts.Resolve(Strings.Providers.ClaudeCode.Weekly()), "%", false)
				];

			case CodexProvider.ProviderId:
			case ChatGptWebProvider.ProviderId:
				return
				[
					new KnownMetric("five_hour", LocalizedTexts.Resolve(Strings.Providers.Codex.FiveHour()), "%", false),
					new KnownMetric("weekly", LocalizedTexts.Resolve(Strings.Providers.Codex.Weekly()), "%", false)
				];

			case GitHubCopilotProvider.ProviderId:
				return
				[
					new KnownMetric("premium_interactions", LocalizedTexts.Resolve(Strings.Providers.GitHubCopilot.PremiumRequestsRemaining()), "requests", false),
					new KnownMetric("chat", LocalizedTexts.Resolve(Strings.Providers.GitHubCopilot.ChatRequestsRemaining()), "requests", false),
					new KnownMetric("completions", LocalizedTexts.Resolve(Strings.Providers.GitHubCopilot.CompletionsRemaining()), "requests", false)
				];

			case CursorProvider.ProviderId:
				return
				[
					new KnownMetric("total", LocalizedTexts.Resolve(Strings.Providers.Cursor.TotalUsage()), "%", false),
					new KnownMetric("auto", LocalizedTexts.Resolve(Strings.Providers.Cursor.AutoUsage()), "%", false),
					new KnownMetric("api", LocalizedTexts.Resolve(Strings.Providers.Cursor.ApiUsage()), "%", false)
				];

			case AntigravityProvider.ProviderId:
				return
				[
					new KnownMetric("gemini-5h", LocalizedTexts.Resolve(Strings.Providers.Antigravity.GeminiFiveHour()), "%", false),
					new KnownMetric("gemini-weekly", LocalizedTexts.Resolve(Strings.Providers.Antigravity.GeminiWeekly()), "%", false),
					new KnownMetric("3p-5h", LocalizedTexts.Resolve(Strings.Providers.Antigravity.ThirdPartyFiveHour()), "%", false),
					new KnownMetric("3p-weekly", LocalizedTexts.Resolve(Strings.Providers.Antigravity.ThirdPartyWeekly()), "%", false)
				];

			case MistralProvider.ProviderId:
				return
				[
					new KnownMetric("api.budget", LocalizedTexts.Resolve(Strings.Providers.Mistral.ApiBudgetUsed()), "%", false),
					new KnownMetric("vibe.budget", LocalizedTexts.Resolve(Strings.Providers.Mistral.VibeBudgetUsed()), "%", false)
				];

			case XaiProvider.ProviderId:
				return
				[
					new KnownMetric("prepaid.balance", LocalizedTexts.Resolve(Strings.Providers.Xai.PrepaidBalance()), "USD", false)
				];

			case OpenRouterProvider.ProviderId:
				return
				[
					new KnownMetric("usage.daily", LocalizedTexts.Resolve(Strings.Providers.OpenRouter.UsageDaily()), "USD", false),
					new KnownMetric("usage.weekly", LocalizedTexts.Resolve(Strings.Providers.OpenRouter.UsageWeekly()), "USD", false),
					new KnownMetric("usage.monthly", LocalizedTexts.Resolve(Strings.Providers.OpenRouter.UsageMonthly()), "USD", false),
					new KnownMetric("usage.all_time", LocalizedTexts.Resolve(Strings.Providers.OpenRouter.UsageAllTime()), "USD", false),
					new KnownMetric("key.limit", LocalizedTexts.Resolve(Strings.Providers.OpenRouter.KeyLimitRemaining()), "USD", false),
					new KnownMetric("free.daily", LocalizedTexts.Resolve(Strings.Providers.OpenRouter.FreeModelsToday()), "requests", false),
					new KnownMetric("budget.remaining", LocalizedTexts.Resolve(Strings.Providers.OpenRouter.BudgetRemaining()), "USD", false)
				];

			case DeepSeekProvider.ProviderId:
				return
				[
					.. _deepSeekCurrencies.SelectMany(currency => new[]
					{
						new KnownMetric($"balance.{currency.ToLowerInvariant()}.total", DeepSeekLabel(Strings.Providers.DeepSeek.TotalBalance(), currency), currency, false),
						new KnownMetric($"balance.{currency.ToLowerInvariant()}.granted", DeepSeekLabel(Strings.Providers.DeepSeek.GrantedBalance(), currency), currency, false),
						new KnownMetric($"balance.{currency.ToLowerInvariant()}.topped_up", DeepSeekLabel(Strings.Providers.DeepSeek.ToppedUpBalance(), currency), currency, false)
					})
				];

			case KimiProvider.ProviderId:
				return
				[
					new KnownMetric("balance.available", LocalizedTexts.Resolve(Strings.Providers.Kimi.AvailableBalance()), "USD", false),
					new KnownMetric("balance.voucher", LocalizedTexts.Resolve(Strings.Providers.Kimi.VoucherBalance()), "USD", false),
					new KnownMetric("balance.cash", LocalizedTexts.Resolve(Strings.Providers.Kimi.CashBalance()), "USD", false)
				];

			case VercelAiGatewayProvider.ProviderId:
				return
				[
					new KnownMetric("credits.balance", LocalizedTexts.Resolve(Strings.Providers.VercelAiGateway.CreditBalance()), "USD", false),
					new KnownMetric("credits.used", LocalizedTexts.Resolve(Strings.Providers.VercelAiGateway.TotalUsed()), "USD", false),
					new KnownMetric("tokenpass.remaining", LocalizedTexts.Resolve(Strings.Providers.VercelAiGateway.TokenPassRemaining()), "USD", false),
					new KnownMetric("tokenpass.window", LocalizedTexts.Resolve(Strings.Providers.VercelAiGateway.TokenPassWindowUsed()), "USD", false)
				];

			case SyntheticProvider.ProviderId:
				return
				[
					new KnownMetric("subscription.requests", LocalizedTexts.Resolve(Strings.Providers.Synthetic.SubscriptionRequests()), "requests", false),
					new KnownMetric("search.hourly", LocalizedTexts.Resolve(Strings.Providers.Synthetic.SearchHourly()), "requests", false),
					new KnownMetric("tool_calls.daily", LocalizedTexts.Resolve(Strings.Providers.Synthetic.FreeToolCalls()), "requests", false),
					new KnownMetric("rolling.requests", LocalizedTexts.Resolve(Strings.Providers.Synthetic.RollingRequests()), "requests", false),
					new KnownMetric("weekly.credits", LocalizedTexts.Resolve(Strings.Providers.Synthetic.WeeklyCredits()), "credits", false),
					new KnownMetric("weekly.percent", LocalizedTexts.Resolve(Strings.Providers.Synthetic.WeeklyPercentRemaining()), "%", false)
				];

			case ZaiProvider.GlobalProviderId:
			case ZaiProvider.ChinaProviderId:
				return
				[
					new KnownMetric("five_hour", LocalizedTexts.Resolve(Strings.Providers.Zai.FiveHour()), "%", false),
					new KnownMetric("weekly", LocalizedTexts.Resolve(Strings.Providers.Zai.Weekly()), "%", false),
					new KnownMetric("tools", LocalizedTexts.Resolve(Strings.Providers.Zai.ToolCalls()), "requests", false)
				];

			case GroqProvider.ProviderId:
				return
				[
					new KnownMetric("requests.daily", LocalizedTexts.Resolve(Strings.Providers.Groq.RequestsRemaining()), "requests", false),
					new KnownMetric("tokens.minute", LocalizedTexts.Resolve(Strings.Providers.Groq.TokensRemaining()), "tokens", false)
				];

			case MiniMaxProvider.ProviderId:
				return
				[
					new KnownMetric("five_hour", LocalizedTexts.Resolve(Strings.Providers.MiniMax.FiveHour()), "%", false),
					new KnownMetric("weekly", LocalizedTexts.Resolve(Strings.Providers.MiniMax.Weekly()), "%", false)
				];

			case MiniMaxAdminProvider.ProviderId:
				return
				[
					new KnownMetric("balance.available", LocalizedTexts.Resolve(Strings.Providers.MiniMaxAdmin.Available()), "USD", false),
					new KnownMetric("balance.cash", LocalizedTexts.Resolve(Strings.Providers.MiniMaxAdmin.Cash()), "USD", false),
					new KnownMetric("balance.voucher", LocalizedTexts.Resolve(Strings.Providers.MiniMaxAdmin.Voucher()), "USD", false)
				];

			case MartLlmProvider.ProviderId:
				return
				[
					new KnownMetric("balance.available", LocalizedTexts.Resolve(Strings.Providers.MartLlm.AvailableBalance()), "USD", false),
					new KnownMetric("balance.total", LocalizedTexts.Resolve(Strings.Providers.MartLlm.TotalBalance()), "USD", false)
				];

			default:
				return [];
		}
	}

	private static string DeepSeekLabel(MacroDeck.Localization.LocalizedString label, string currency)
	{
		return $"{LocalizedTexts.Resolve(label)} ({currency})";
	}
}
