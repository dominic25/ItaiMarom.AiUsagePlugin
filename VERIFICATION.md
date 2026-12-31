# Provider verification

This matrix records how each provider integration is verified and how confident the publisher can
honestly be before a release. **Experimental** means the integration is built from provider
documentation, provider CLI/API tooling or observed responses and has not been live-verified by the
publisher (or only on a limited plan). Experimental providers must stay labelled `(experimental)` in
descriptors, picker labels and the README, and must not appear under "live-tested" claims in the
Store listing until a live check for that provider is recorded here.

The matrix lists **22 provider methods across 17 providers**: 2 tested providers (OpenCode Go and
Generic HTTP/JSON) and 15 experimental providers with 20 methods.

## What the automated checks prove — and what they don't

| Check | Command | Proves | Cannot prove |
| --- | --- | --- | --- |
| Unit/contract tests | `dotnet test ItaiMarom.AiUsagePlugin.slnx -c Release` | Request URL, method, headers, query and body; response parsing; truthfulness rules; error mapping; config flow; variables/widgets; 401/403/429 handling | That the live provider still uses that contract |
| All-provider contract harness (`ProviderContractHarnessTests`) | included in `dotnet test` | Every built-in descriptor completes a read through the real plugin pipeline (config entry → `UsageService` → registry → snapshot) using recorded fixtures; adding a provider without a fixture scenario fails the test | Real network/auth/plan behavior |
| Conformance suite | `macrodeck-plugin test --project src/ItaiMarom.AiUsagePlugin` | Macro Deck protocol, UI DSL, variable declarations, lifecycle | Provider endpoints |
| Package validation | `macrodeck-plugin validate --level publication --artifact ...` | Store policy, manifest, packages, localization rules | Provider endpoints |
| Local live probe (optional, manual) | add the connection in Macro Deck setup, or run a throwaway probe | Real credential/sign-in, real endpoint, real plan | Other plans/regions |

Without an account for a provider, the honest maximum is: contract tests + recorded fixtures + official
documentation / provider tooling as source, and an `(experimental)` label. Never record a provider as
live-verified without a real result.

## Recorded live checks

| Provider | Date | Result |
| --- | --- | --- |
| OpenCode Go | publisher live-tested | Usage + models returned real values on the publisher's account (reference provider). |
| Generic HTTP/JSON | automated | Exercised against the test suite's local stub server; no real third-party account needed because the user supplies the endpoint. |
| Antigravity CLI (`antigravity`) | 2026-12-28 | `agy --print /usage --print-timeout 20s --output-format json` returned `gemini-weekly` = 100 % remaining (reset 2027-04-01) on Windows. `usage --json` was rejected by the installed build. |

## Provider matrix

| Provider (id) | Sign-in method | Endpoint / command | Source of contract | Automated tests | Live status |
| --- | --- | --- | --- | --- | --- |
| OpenCode Go (`opencode-go`) | API key | `GET https://opencode.ai/inference/go/v1/usage`, `/models` | Provider docs / live account | `OpenCodeGoProviderTests`, harness, conformance | **Live-tested** |
| Generic HTTP/JSON (`generic`) | User-configured (none/bearer/header/query/basic/custom; no cookies) | User URL | User request + mapping | `GenericConnectorTests`, `ConfigFlowTests`, harness | **Tested against stub server** |
| OpenAI (`openai`) | Organization Admin API key | `GET /v1/organization/costs`, `/v1/organization/usage/completions` | OpenAI API docs | `AdditionalProviderTests`, harness | Not live-verified |
| Codex CLI usage (`codex`) | Local Codex CLI app-server (ChatGPT Plus/Pro/Business sign-in, no token read) | `codex app-server` stdio JSON-RPC: `initialize`, `initialized`, `account/rateLimits/read` | OpenAI Codex app-server docs (account rate limits) | `LocalSignInProviderTests`, harness | Not live-verified |
| Anthropic (`anthropic`) | Admin or `read:analytics` key | `GET /v1/organizations/analytics/cost`, `/analytics/usage` | Anthropic API docs (beta) | `AdditionalProviderTests`, harness | Not live-verified |
| Claude Code CLI usage (`claude-code-cli`) | Local Claude Code usage cache (`cachedUsageUtilization`) + `claude -p /usage --no-session-persistence --output-format json` refresh | Claude Code's own usage cache/command (no OAuth token read, no Anthropic call by the plugin) | Claude Code cache/CLI pattern used by Store plugins; no token files read | `LocalSignInProviderTests`, harness | Not live-verified |
| Antigravity CLI (`antigravity`) | Local `agy` CLI sign-in | `agy --print /usage --print-timeout 20s --output-format json` (fallback `agy usage --json`) | Provider CLI output (observed) | `LocalSignInProviderTests`, harness | **Live-checked** (one bucket, free/individual plan) |
| Cursor (`cursor`) | Team API key (Basic auth) | `POST https://api.cursor.com/teams/spend` | Cursor Admin API docs | `CursorProviderTests`, harness | Not live-verified |
| Mistral AI (`mistral`) | API key | `GET https://api.mistral.ai/v1/billing/budget` | Mistral billing docs | `AdditionalProviderTests`, harness | Not live-verified |
| xAI (`xai`) | Team-scoped Management API key | `GET https://management-api.x.ai/auth/management-keys/validation`, `/v1/billing/teams/{team}/prepaid/balance` | xAI Management API docs | `AdditionalProviderTests`, harness | Not live-verified |
| Grok CLI usage (`grok`) | Local Grok Build CLI 2.x sign-in | `grok --version` (requires major 2+) then `grok usage --json` | Grok Build CLI docs and observed command output | `GrokCliProviderTests`, harness | Not live-verified |
| Moonshot Kimi (`kimi`) | API key | `GET https://api.moonshot.ai/v1/users/me/balance` | Moonshot API docs | `AdditionalProviderTests`, harness | Not live-verified |
| Vercel AI Gateway (`vercel-ai-gateway`) | API key | `GET https://ai-gateway.vercel.sh/v1/credits`, `/v1/models` | Vercel AI Gateway docs | `AdditionalProviderTests`, harness | Not live-verified |
| MiniMax M Plan (`minimax`) | M Plan key | `GET https://api.minimax.io/backend/account/token_plan/remains_percent` | MiniMax coding-plan tooling / observed | `AdditionalProviderTests`, harness | Not live-verified |
| MiniMax pay-as-you-go (`minimax-admin`) | Admin API key | `GET https://api.minimax.io/v1/admin/balance` | MiniMax docs | `AdditionalProviderTests`, harness | Not live-verified |
| MartLLM (`martllm`) | API key | `GET https://api.martllm.com/v1/balance` | MartLLM API docs | `AdditionalProviderTests`, harness | Not live-verified |
| OpenRouter (`openrouter`) | API key | `GET https://openrouter.ai/api/v1/key`, `/api/v1/models` | OpenRouter API docs | `HistoryAndExperimentalTests`, harness | Not live-verified |
| DeepSeek (`deepseek`) | API key | `GET https://api.deepseek.com/user/balance`, `/models` | DeepSeek API docs | `HistoryAndExperimentalTests`, harness | Not live-verified |
| Synthetic (`synthetic`) | API key | `GET https://api.synthetic.new/v2/quotas` | Synthetic docs + observed responses | `AdditionalProviderTests`, harness | Not live-verified |
| Groq (`groq`) | API key | `GET https://api.groq.com/openai/v1/models` (rate-limit response headers) | Groq rate-limit docs | `AdditionalProviderTests`, harness | Not live-verified |
| Z.AI (`zai`) | API key (raw, no Bearer) | `GET https://api.z.ai/api/monitor/usage/quota/limit` | Z.AI coding-plan usage tooling | `AdditionalProviderTests`, harness | Not live-verified |
| Z.AI BigModel China (`zhipu`) | API key (raw, no Bearer) | `GET https://open.bigmodel.cn/api/monitor/usage/quota/limit` | BigModel coding-plan docs / tooling | `AdditionalProviderTests`, harness | Not live-verified |

## Testing providers without an account or API key

1. **Contract harness (always runs in CI and before publishing):** add or update the provider's fixture
   scenario in `tests/ItaiMarom.AiUsagePlugin.Tests/ProviderContractHarnessTests.cs`. The test fails if
   any descriptor lacks a scenario, so wiring gaps cannot slip through unnoticed.
2. **Contract tests from official docs / provider tooling:** every fixture should come from a citable
   source (official docs, provider CLI source, or a real response recorded without secrets). Record the
   source in this table when adding or changing a fixture.
3. **Mock server / local stub:** the HTTP layer is fully stubbed in tests, so request shape (URL,
   headers, query, body) is asserted without network access. Generic HTTP/JSON is additionally tested
   against a local mock.
4. **Free/trial access where available:** some providers commonly offer free credits or free tiers
   (for example Groq, OpenRouter, DeepSeek, Mistral, Google AI Studio/Gemini free tiers, Synthetic
   trials). Check the provider's current terms before signing up; never publish keys or account details.
   If a provider has no free path, leave it experimental rather than paying just to verify.
5. **Community testers:** when a user reports a working account, record the date, plan/region and the
   metric ids that returned (never tokens, cookies or account identifiers). Only then can a provider
   be described as live-verified.
6. **Local live probe:** the setup flow validates every connection with one read-only call before
   saving. For local CLI usage methods, sign in with the provider CLI first (Claude Code, Codex CLI,
   Grok Build CLI 2.x or `agy login`), confirm the consent checkbox and add the connection; API-key
   providers are validated with one read-only request. No provider integration reads OAuth tokens or
   asks for a browser session cookie.

## Release checklist

- [ ] `dotnet build ItaiMarom.AiUsagePlugin.slnx -c Release -warnaserror`
- [ ] `dotnet test ItaiMarom.AiUsagePlugin.slnx -c Release` (includes the all-provider contract harness)
- [ ] `macrodeck-plugin test --project src/ItaiMarom.AiUsagePlugin --required-only` (required checks pass; run the full suite too before release)
- [ ] `macrodeck-plugin build --source src/ItaiMarom.AiUsagePlugin --output ./artifacts`
- [ ] `macrodeck-plugin validate --level publication --artifact ...` (0 errors, 0 warnings)
- [ ] Re-fetch Creator Guidelines, SDK dependency policy and blocked-packages documents
- [ ] Update the matrix above for any provider whose source, fixture or live status changed
- [ ] Store listing says "live-tested: OpenCode Go, Generic HTTP/JSON"; everything else is labelled
      experimental and not claimed as live-verified
