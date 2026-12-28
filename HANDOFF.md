# Handoff: AI Usage Hub (Macro Deck 3 plugin)

Last updated: 2026-12-29

## Current state

- Version **1.8.0** is implemented under `src/ItaiMarom.AiUsagePlugin` with unit, contract-harness and
  integration tests under `tests/ItaiMarom.AiUsagePlugin.Tests`, plus README, PRIVACY, AGENTS,
  [VERIFICATION.md](VERIFICATION.md), NOTICE and CI/release workflows.
- Identity: package id `com.itaimarom.ai-usage-hub`, display name **AI Usage Hub**, publisher
  `ItaiMarom`, license Apache-2.0, repository `https://github.com/dominic25/ItaiMarom.AiUsagePlugin`.
- Verified after the 1.8.0 changes: `dotnet build -c Release -warnaserror`, `dotnet test -c Release`
  (298 tests), `macrodeck-plugin test --project src/ItaiMarom.AiUsagePlugin` (required checks pass),
  `macrodeck-plugin build`, `inspect` and `validate --level publication` (0 errors, 0 warnings).
  Creator Guidelines re-fetched: **version 8**; SDK dependency policy: minimum SDK 3.0.0, all used
  Macro Deck packages allowed; blocked packages: empty.
- **Live in Macro Deck on this machine:** 1.8.0 is installed and active (unsigned local build,
  user-confirmed; 1.4.0–1.7.1 remain beside it). The log shows "Activated plugin ... version 1.8.0,
  replacing 1.7.1", `Loaded 1 connection(s)` and **10 provided variables** for the existing OpenCode Go
  connection (`98a2969e-f521-4999-8502-ca90482262db`, named "OpenCode Go"), with no plugin errors.
- **New in 1.8.0 (widget refresh and two new widgets, 4 widget types total):**
  - All widget display names now start with **AI Usage Hub ·** so they are easy to find in the picker:
    `AI Usage Hub · Tile` (`usage-tile`), `AI Usage Hub · Board` (`usage-board`), `AI Usage Hub · Meter`
    (`usage-meter`, new) and `AI Usage Hub · Gauges` (`usage-gauges`, new). Type ids and stored data
    keys are unchanged for existing widgets.
  - Tile polish: status badge with alert icon, footer icon (refresh/info), separate context line in
    wide layout, error pill status, alert icon state colors; existing node ids (`gauge`, `bar`,
    `value`, `status`, `layout`, `wide`, etc.) and truthfulness rules preserved.
  - Board polish: alert icon on stale/exhausted/error rows, chart icon on the total row and empty
    state, adaptive typography scale for >2 rows and >5 rows; totals logic unchanged.
  - `AI Usage Hub · Meter` (`UsageMeterWidget.cs`): one metric as a horizontal meter card with heading,
    status badge with icon, big value + qualifier, slim range bar (only with a percentage), footer with
    icon, responsive compact/wide layouts, static sample preview and picker config.
  - `AI Usage Hub · Gauges` (`UsageGaugesWidget.cs`): up to four connection+metric pairs (`row1..row4`)
    as compact rings in a one-column / two-column grid with per-cell value, qualifier, label, alert
    icon, footer/context and truthful stale/error/missing states; static sample preview and picker
    config.
  - `PluginIntegration` registers and builds sessions/configuration for all four widgets; tests cover
    all four registrations, default refresh action, sample previews, config views and new widget
    states (298 tests total). `WidgetTests.cs`/`NewWidgetTests.cs` cover the new views.
- **1.7.1 independent review fixes (four parallel read-only reviewer subagents):**
  - Poll loop busy-spin fixed: when a scheduled poll becomes due while a manual fetch is still in flight,
    the loop now awaits that in-flight fetch instead of spinning; in-flight fetches cancelled by removal
    are not applied; retired states are cleaned up and awaited before disposing the concurrency gate.
    Snapshot/model/status stores now isolate throwing subscribers so a UI fault cannot kill polling.
  - Cross-platform contract harness: the Antigravity `agy` fixture is a `.cmd` on Windows and an
    executable `#!/bin/sh` script on Unix; scenarios seed the real provider group id, assert unique ids
    and check key semantics (direction/unit/percent/duration/window) for the local, session and core API
    providers.
  - Local CLI hardening: bounded stdout/stderr capture (1 MiB per stream, kills the process on overflow),
    bounded credential-file reads on the opened stream, PATH-resolved executables (no current-directory
    lookup), absolute `/usr/bin/security` on macOS.
  - HTTP/connector hardening: only `x-ratelimit-*` response headers are retained; control characters in
    generic header values, secrets and extra headers/query are rejected; validation exceptions in the
    config flow become field errors; `PendingImport`/draft secrets are cleared after completion.
  - Provider correctness: Copilot zero remaining without entitlement marks reached; Cursor marks any
    supplied 100% pool reached and only prefixes bare `WorkosCursorSessionToken` tokens; Gemini token and
    project caches are keyed per credential and a transient `loadCodeAssist` failure is preserved when
    quota fails; Claude Code/Gemini token endpoint 400/401/403 maps to sign-in required; Claude scoped
    limits key ids from `scope.model.id`; Codex extra limits use their own `limit_reached`; Antigravity
    uses the bucket `window` as its window label and only statically declares the live-confirmed
    `gemini-weekly` bucket id (other buckets remain live-only catalog entries).
  - Lifecycle/UI: HistoryStore forgets are serialized and observed; PluginIntegration detaches store
    subscriptions on dispose; export view tolerates missing surface data; reset countdowns and widget
    recalculation use the injected `TimeProvider`; provider-status "any connection" evaluation no
    longer returns early; config-flow placeholders moved into `Strings.resx`.
  - Docs: PRIVACY lists the Claude Code token-refresh endpoint; README says all eight (not six) no-key
    providers; VERIFICATION uses `--required-only`; AGENTS documents inherited vendor status feeds and
    the Claude Code description no longer claims the plugin never refreshes a token.
- **New in 1.7.0 (verification before publishing):**
  - [VERIFICATION.md](VERIFICATION.md): per-provider matrix (sign-in method, endpoint/command, contract
    source, automated tests, live status), recorded live checks, policy for testing providers without
    an account/key (contract fixtures, free/trial access where available, community testers, local
    probe), and the release checklist. Only OpenCode Go and Generic HTTP/JSON are presented as tested;
    everything else stays labelled experimental.
  - `ProviderContractHarnessTests.cs`: runs all **25 descriptors** through the real plugin pipeline
    (`PluginTestHarness` config entry → `UsageService` → provider registry → `SnapshotStore`) against
    recorded fixtures with no network/account; fails if a descriptor lacks a fixture scenario or maps
    fewer metrics than expected. Antigravity's `agy` process is exercised through a temporary `.cmd`
    fixture via `AGY_BIN`; Claude Code/Codex/Gemini CLI/Copilot use temporary credential files or
    `GH_TOKEN`; HTTP adapters use a stub handler.
  - Session-cookie account steps (Claude web, ChatGPT web, Cursor) now include step-by-step copy-cookie
    instructions and an **"Open the provider dashboard in your browser"** link (`ConfigFlowStep.Links`),
    plus the already-existing live validation on save. (No embedded browser or cookie-database access is
    used; `ConfigFlowResult.External`/`IOAuthSession` OAuth handoff only works for real OAuth providers,
    which these consumer dashboards are not.)
  - Test suite now 288 tests; the full run takes ~42 s because the contract harness spins up one
    harness per provider.
- **1.6.1 fix:** the host rendered parameterized choice-option labels literally (`{label} (experimental)`).
  Sign-in option labels are now composed as resolved literal text (`<method label> (experimental)`) and
  the sign-in step description is resolved the same way; a ConfigFlow test asserts no `{label}`/`{provider}`
  template text reaches the picker.
- **New in 1.6.0 (organized setup flow):** the first setup step now selects the **provider group**
  (18 groups over the 25 descriptors), then a **sign-in** step selects how to sign in when the provider
  has several methods; single-method groups go straight to their sign-in form. Groups: OpenCode Go,
  Generic HTTP/JSON, Claude (Anthropic: API key / Claude Code sign-in / web session), OpenAI / ChatGPT
  (API key / Codex sign-in / web session), Google Gemini (Gemini CLI sign-in / Antigravity CLI),
  GitHub Copilot, Cursor, xAI, Mistral AI, MiniMax (M Plan / pay-as-you-go), Moonshot Kimi, Z.AI /
  BigModel (international / China), OpenRouter, DeepSeek, Vercel AI Gateway, Synthetic, Groq, MartLLM.
  The stored `provider` value is still the adapter id; a plain `providerGroup` setting is also written
  so editing a connection prefills the first step. Connections saved before 1.6.0 have no
  `providerGroup` and ask for the provider group once when edited. Experimental sign-in options carry
  the localized "(experimental)" suffix.
- **New in 1.5.0 (more subscription coverage, 25 descriptors total):**
  - **GitHub Copilot** (`github-copilot`, `ProviderCredentialKind.LocalSignIn`): runs
    `gh auth token --hostname github.com` (or uses `GH_TOKEN` / `GITHUB_TOKEN` when set), holds the
    token in memory only for the request and reads `GET https://api.github.com/copilot_internal/user`.
    Maps the plan and the supplied remaining premium-request, chat and completion quotas; pools with
    `has_quota: false` and unlimited pools are omitted. Verified built-in Statuspage feed:
    `https://www.githubstatus.com/api/v2/status.json`.
  - **Cursor** (`cursor`, `ProviderCredentialKind.SessionCookie`): pasted cursor.com
    `WorkosCursorSessionToken` cookie (full Cookie header, cURL or bare token value) →
    `GET https://cursor.com/api/usage-summary`; maps supplied `totalPercentUsed`, `autoPercentUsed` and
    `apiPercentUsed` plus billing-cycle reset and membership type.
  - **Claude Code sign-in** now refreshes an expired or empty access token in memory using Claude
    Code's public OAuth client (`platform.claude.com/v1/oauth/token`, client id
    `9d1c250a-e61b-44d9-88ed-5944d1962f5e`), never rewriting the credential file; a rejected/expired
    refresh token reports sign-in required. This makes Claude Pro usage work without re-running Claude
    Code while the refresh token is valid.
- **Live probe on 2026-12-28 for 1.5.0:** GitHub Copilot succeeded with the publisher's real `gh` CLI
  login: plan `individual`, `chat` 200/200 and `completions` 2000/2000 remaining (reset 2027-01-01),
  `premium_interactions` omitted because `has_quota: false` under token-based billing. Cursor could not
  be live-checked: the local Cursor state database token returned HTTP 401 on `/api/usage-summary`.
- **New in 1.4.0:** six experimental no-API-key providers:
  - Local CLI sign-in (`ProviderCredentialKind.LocalSignIn`): **Claude Code sign-in** (`claude-code`),
    **Codex sign-in** (`codex`), **Gemini CLI sign-in** (`gemini-cli`), **Antigravity CLI**
    (`antigravity`). No secret is stored by the plugin.
  - Browser session cookie (`ProviderCredentialKind.SessionCookie`): **Claude web session**
    (`claude-web`), **ChatGPT web session** (`chatgpt-web`). The normalized Cookie header (or the
    Cookie extracted from a pasted cURL in memory) is stored in the existing encrypted `apiKey` field.
  - Setup flow asks for an API key, a session cookie or nothing depending on the descriptor; local
    sign-in validates with one read-only fetch; session cookies validate against the provider.
  - `LocalSignIn` helper reads CLI credential/state files read-only and runs bounded argument-list
    subprocesses; `SessionCookie` normalizes cookie headers/cURL pastes; `CurlImportParser.TryExtractCookie`
    extracts only the cookie.
- **Live probe on 2026-12-28 with the publisher's local setup (read-only, no secrets printed):**
  - **Antigravity CLI:** succeeded through `~/.gemini/bin/agy.exe` (not on PATH; the `usage --json`
    subcommand is unsupported on this build, the `--print /usage --print-timeout 20s --output-format
    json` fallback returned `SUCCESS`), one bucket `gemini-weekly` = 100 % remaining, reset
    2027-04-01. `agy.exe` lives at `%USERPROFILE%\.gemini\bin\agy.exe`.
  - **Gemini CLI:** the stored token was expired; the in-memory refresh returned HTTP 200 and
    `loadCodeAssist` returned HTTP 200 with `allowedTiers`/`ineligibleTiers`/`isWorkspaceUser`, but
    `retrieveUserQuota` returned HTTP 403 "You do not have a valid license of this product" because
    the account is not eligible for Gemini Code Assist quota. The adapter reports Not entitled (HTTP
    403); the happy-path quota read still needs an eligible account.
  - **Claude Code:** `~/.claude/.credentials.json` exists but its `accessToken` is empty (and
    `expiresAt` is 0), so the adapter reports Sign-in failed with `claude-code-sign-in-required`; no
    request was sent. Needs a real signed-in Claude Code token for an endpoint live check.
  - **Codex:** no `~/.codex/auth.json` on this machine; not live-checked.
  - **Claude web / ChatGPT web:** no browser cookies were captured for testing; not live-checked.
- **Test profile created via the `macro-deck` MCP tools:** profile **AI Usage Hub Demo**
  (`27743520-76c4-479d-a8c6-752f570b2bb1`, 4 rows x 5 columns, order 5), default folder **AI Usage**
  (`8a0c5311-3f21-4d57-8bcd-fce878bba489`, 7 widgets bound to the live OpenCode Go connection): 2x2
  tiles for rolling and weekly, a 1x2 tall monthly tile, a 3x2 Usage Board with the three meters, two
  1x1 tiles with accent colours, and a 2x1 wide monthly tile. Ready for screenshots/marketing material.
- **Not yet done:** live checks of the experimental adapters with real credentials/eligible accounts
  (OpenAI, Anthropic, Mistral, xAI, Kimi, Vercel AI Gateway, MiniMax M Plan, MiniMax pay-as-you-go,
  MartLLM, OpenRouter, DeepSeek, Synthetic, Groq, Z.AI, BigModel; Claude Code with a real Pro token,
  Codex, Gemini CLI quota, Claude web, ChatGPT web, Cursor; Copilot beyond the `individual` plan), Store
  screenshots/listing, Creator Portal project link, first tagged release. No credentials were needed
  for the automated tests.

## What ships

- **Providers (25 descriptors):** OpenCode Go (reference adapter, live-tested: usage + models), Generic
  HTTP/JSON connector (bearer/header/query/basic/cookie/custom auth, cURL-assisted setup with in-memory
  parsing only, JSON-path mapping, preview, optional models mapping, optional Statuspage status feed),
  and **experimental** adapters clearly labelled in picker, descriptor and README: OpenAI (Admin API
  daily cost buckets + today's usage; no summed monthly total), Anthropic (Analytics API month
  aggregate, cents normalized to USD), Mistral AI (`/v1/billing/budget` percentages), xAI (team-scoped
  Management key prepaid balance, inverted cents ledger normalized to USD), Moonshot Kimi, Vercel AI
  Gateway, MiniMax M Plan, MiniMax pay-as-you-go (Admin key), MartLLM, OpenRouter, DeepSeek, Synthetic,
  Groq (rate-limit headers + models), Z.AI and Z.AI BigModel China (coding-plan quota monitor), Claude
  Code sign-in (`/api/oauth/usage`, local credential file / macOS Keychain, in-memory refresh), Codex
  sign-in (`chatgpt.com/backend-api/wham/usage`, `~/.codex/auth.json`), Gemini CLI sign-in (Cloud Code
  Assist `loadCodeAssist` + `retrieveUserQuota`, `~/.gemini/oauth_creds.json`, in-memory token
  refresh), Antigravity CLI (`agy` read-only usage command), Claude web session
  (`claude.ai/api/organizations` + `/usage` with pasted cookie), ChatGPT web session
  (`chatgpt.com/api/auth/session` + `wham/usage` with pasted cookie), GitHub Copilot (`gh auth token` /
  `GH_TOKEN` + `api.github.com/copilot_internal/user`), Cursor (`cursor.com/api/usage-summary` with
  pasted cookie). Provider adapters never sum buckets or convert currency.
- **Widgets:** `usage-tile` (theme-aware ring gauge, value/qualifier inside the ring, reset countdown
  footer, safe-area padding, responsive wide layout, amber from 80% used / red at 100% or limit
  reached) and `usage-board` (up to 8 compact rows with slim percentage bars, reset countdowns,
  threshold colours, optional guarded computed total), standard appearance, flows, default short-press
  `refresh-usage`, sample previews that read nothing live.
- **Provider status feeds:** verified built-in Statuspage JSON feeds for OpenAI, Anthropic, Mistral AI,
  Groq, Vercel AI Gateway and GitHub, plus the generic connector's explicit `statusFeedUrl`. Claude Code
  / Claude web inherit the Anthropic feed; Codex / ChatGPT web inherit the OpenAI feed; GitHub Copilot
  uses the GitHub feed.
- **Hub page** (`hub`): status, usage, provider status, models, quick links, read-only credential
  inventory, recorded history with JSON export window.
- **Variables:** eager variables per configured connection and static/documented metric
  (`ai_usage_<connectionSlug>_<metricSlug>`, `..._text`, `..._reset`, `..._status`; declaration ids
  `ai-usage-<connectionGuidN>-<metricSlug>[-text|-reset]`, `...-status`, capped at 256) usable directly
  in any widget/template, plus the **AI Usage** catalog with stable resource ids
  (`<connectionGuid>/<metricId>`, `.../text`, `.../reset`, `<connectionGuid>/status`) for live-only
  metrics (for example Gemini CLI per-model quota buckets). Reset variables refresh every 60 seconds.
  `InitializeAsync` notifies declaration changes; snapshot changes request an early variable read.
  Antigravity declares its four documented bucket ids statically; Claude Code/Claude web and
  Codex/ChatGPT web declare `five_hour` and `weekly`; GitHub Copilot declares `premium_interactions`,
  `chat` and `completions`; Cursor declares `total`, `auto` and `api`.
- **Events:** `usage-threshold`, `quota-reached`, `limit-reset`, `credit-expiry`, `auth-failure`,
  `stale-data`, `provider-status` (push, optional notification).
- **Actions:** `refresh-usage`, `export-history`, `open-quick-link`, `show-hub`. No prompt, inference,
  generation or account-writing actions.
- **Issues:** per-connection diagnosis (authentication, entitlement, endpoint, network, rate limit,
  provider error, rejected, invalid response, configuration) with **Retry now**.
- **Feature 3 status:** read-only inventory only. No verified provider management API was available, so
  no budget/key write controls are offered; the hub says so explicitly.

## Before the first release

1. **Live-check the experimental adapters** with real keys entered in the encrypted API key field or
   real signed-in CLIs/cookies, and record results in release notes. OpenCode Go has already been
   live-tested by the publisher; Antigravity CLI has a recorded local live check (Gemini weekly bucket
   only). Keep the rest labelled experimental and out of any Store listing's tested claims until then.
2. **Store assets:** capture real screenshots from the running plugin using the **AI Usage Hub Demo**
   profile (tiles, board, hub page, generic setup preview, history export) into `store/` and write the
   listing. Assets must not be AI-generated; the icon is hand-drawn.
3. **Creator Portal:** create/link the project for `com.itaimarom.ai-usage-hub` to this GitHub repo,
   confirm `publisher.name` matches the portal owner, then push a tag/release to trigger
   `.github/workflows/release.yaml`.
4. Re-fetch Creator Guidelines, SDK policy and blocked-packages documents again before releasing.

## Environment notes

- The project lives at `C:\Users\itaim\Projects\MacroDeck.AiUsageHub`, next to the other local Macro
  Deck plugin folders (`MacroDeck.IpCam`, `MacroDeck.OpenRGB`, `MacroDeck.AmbientTest`). The GitHub
  repository is `https://github.com/dominic25/ItaiMarom.AiUsagePlugin`.
- Installing an unsigned local build into the running app needs the user to confirm Macro Deck's
  install prompt after `Start-Process <artifact>.macroDeckPlugin` (or `macrodeck-plugin run`).
- .NET SDK 10 is available; the Macro Deck CLI is pinned to 3.0.5 to match `Directory.Packages.props`.
  Do not leave `DOTNET_ROOT` pointing at `C:\Users\itaim\.dotnet` on this machine; the CLI runs with the
  default `C:\Program Files\dotnet`.
- Local CLI state on this machine: `~/.gemini/bin/agy.exe` exists (not on PATH; `agy --print /usage
  --output-format json` works, `agy usage --json` is rejected by this build); `~/.gemini/oauth_creds.json`
  exists (refresh works, quota returns 403 for the current account); `~/.claude/.credentials.json`
  exists with an empty access token and no refresh token; no `~/.codex/auth.json` and no
  `claude`/`codex`/`gemini` commands on PATH; `gh` CLI is signed in (token works for the Copilot
  endpoint); Cursor IDE is installed with `%APPDATA%\Cursor\User\globalStorage\state.vscdb` present
  (its stored token returned 401 on the dashboard summary); no `grok` CLI or `~/.grok/auth.json`.
- Commands:

```powershell
dotnet build ItaiMarom.AiUsagePlugin.slnx -c Release -warnaserror
dotnet test ItaiMarom.AiUsagePlugin.slnx -c Release
macrodeck-plugin test --project src/ItaiMarom.AiUsagePlugin --required-only
macrodeck-plugin build --source src/ItaiMarom.AiUsagePlugin --output ./artifacts
macrodeck-plugin validate --level publication --artifact ./artifacts/com.itaimarom.ai-usage-hub-1.8.0.macroDeckPlugin
```
