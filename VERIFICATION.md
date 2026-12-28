# Provider verification

This matrix records how each provider adapter is verified and how confident the publisher can honestly
be before a release. **Experimental** means the adapter is built from provider documentation, provider
CLI/API tooling or observed responses and has not been live-verified by the publisher (or only on a
limited plan). Experimental adapters must stay labelled `(experimental)` in descriptors, picker labels
and the README, and must not appear under "live-tested" claims in the Store listing until a live check
for that adapter is recorded here.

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
| OpenCode Go | publisher live-tested | Usage + models returned real values on the publisher's account (reference adapter). |
| Generic HTTP/JSON | automated | Exercised against the test suite's local stub server; no real third-party account needed because the user supplies the endpoint. |
| Antigravity CLI (`antigravity`) | 2026-12-28 | `agy --print /usage --print-timeout 20s --output-format json` returned `gemini-weekly` = 100 % remaining (reset 2027-04-01) on Windows. `usage --json` was rejected by the installed build. |
| GitHub Copilot (`github-copilot`) | 2026-12-28 | `gh auth token` + `GET https://api.github.com/copilot_internal/user` returned plan `individual`, `chat` 200/200 and `completions` 2000/2000 remaining (`premium_interactions` omitted because `has_quota: false` under token-based billing). |
| Gemini CLI (`gemini-cli`) | 2026-12-28 (partial) | OAuth refresh returned 200 and `loadCodeAssist` returned 200, but `retrieveUserQuota` returned 403 "You do not have a valid license of this product" for the publisher's account. The happy path still needs an eligible account. |
| Claude Code (`claude-code`) | 2026-12-28 (no token) | The local `~/.claude/.credentials.json` has an empty access token and no refresh token, so the adapter correctly reported sign-in required. No live request was made. |

## Provider matrix

| Provider (adapter id) | Sign-in method | Endpoint / command | Source of contract | Automated tests | Live status |
| --- | --- | --- | --- | --- | --- |
| OpenCode Go (`opencode-go`) | API key | `GET https://opencode.ai/inference/go/v1/usage`, `/models` | Provider docs / live account | `OpenCodeGoProviderTests`, harness, conformance | **Live-tested** |
| Generic HTTP/JSON (`generic`) | User-configured (none/bearer/header/query/basic/cookie/custom) | User URL | User request + mapping | `GenericConnectorTests`, `ConfigFlowTests`, harness | **Tested against stub server** |
| OpenAI (`openai`) | Organization Admin API key | `GET /v1/organization/costs`, `/v1/organization/usage/completions` | OpenAI API docs | `AdditionalProviderTests`, harness | Not live-verified |
| Anthropic (`anthropic`) | Admin or `read:analytics` key | `GET /v1/organizations/analytics/cost`, `/analytics/usage` | Anthropic API docs (beta) | `AdditionalProviderTests`, harness | Not live-verified |
| Claude Code sign-in (`claude-code`) | Local Claude Code OAuth credential (file or macOS Keychain); in-memory refresh | `GET https://api.anthropic.com/api/oauth/usage`; refresh `POST https://platform.claude.com/v1/oauth/token` | Claude Code OAuth tooling / observed usage endpoint | `LocalSignInAndSessionProviderTests`, harness | Not live-verified (no active token) |
| Claude web session (`claude-web`) | Pasted `sessionKey` cookie / cURL | `GET https://claude.ai/api/organizations`, `/api/organizations/{id}/usage` | Observed claude.ai dashboard requests (open-source trackers) | `LocalSignInAndSessionProviderTests`, harness | Not live-verified |
| Codex sign-in (`codex`) | Local `~/.codex/auth.json` token | `GET https://chatgpt.com/backend-api/wham/usage` | Codex CLI usage endpoint | `LocalSignInAndSessionProviderTests`, harness | Not live-verified (no auth file) |
| ChatGPT web session (`chatgpt-web`) | Pasted chatgpt.com cookie / cURL | `GET /api/auth/session`, `/backend-api/wham/usage`, `/backend-api/accounts/check/v4-2023-04-27` (fallback) | Observed chatgpt.com/Codex tooling | `LocalSignInAndSessionProviderTests`, harness | Not live-verified |
| Gemini CLI sign-in (`gemini-cli`) | Local `~/.gemini/oauth_creds.json`; in-memory token refresh | `POST https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist`, `:retrieveUserQuota` | Gemini CLI source (`code_assist`) | `LocalSignInAndSessionProviderTests`, harness | Partial (refresh/project OK; account returned 403 not entitled) |
| Antigravity CLI (`antigravity`) | Local `agy` CLI sign-in | `agy --print /usage --print-timeout 20s --output-format json` (fallback `agy usage --json`) | Provider CLI output (observed) | `LocalSignInAndSessionProviderTests`, harness | **Live-checked** (one bucket, free/individual plan) |
| GitHub Copilot (`github-copilot`) | Local `gh auth token` or `GH_TOKEN`/`GITHUB_TOKEN` | `GET https://api.github.com/copilot_internal/user` | Copilot client endpoint (observed) | `SubscriptionProviderTests`, harness | **Live-checked** (`individual` plan, token-based billing) |
| Cursor (`cursor`) | Pasted `WorkosCursorSessionToken` cookie / cURL | `GET https://cursor.com/api/usage-summary` | Reverse-engineered dashboard endpoint (community docs) | `SubscriptionProviderTests`, harness | Not live-verified (local token returned 401) |
| Mistral AI (`mistral`) | API key | `GET https://api.mistral.ai/v1/billing/budget` | Mistral billing docs | `AdditionalProviderTests`, harness | Not live-verified |
| xAI (`xai`) | Team-scoped Management API key | `GET https://management-api.x.ai/auth/management-keys/validation`, `/v1/billing/teams/{team}/prepaid/balance` | xAI Management API docs | `AdditionalProviderTests`, harness | Not live-verified |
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
   metric ids that returned (never tokens, cookies or account identifiers). Only then can an adapter be
   described as live-verified.
6. **Local live probe:** the setup flow validates every connection with one read-only request before
   saving. For local CLI methods, sign in with the provider CLI first (`claude`, `codex login`,
   `gemini`, `agy login`, `gh auth login`) and add the connection; for cookie methods paste a fresh
   cookie from the provider dashboard.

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
