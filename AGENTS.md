# Agent guidance

This file must be kept up to date. When a rule here stops matching reality, or a new rule emerges from
work in this repository, update this file as part of that change rather than leaving it to drift.

This repository is a **Macro Deck 3 out-of-process plugin** that tracks AI service usage across
providers: two widget types with five layouts, a hub page, config flows, variables, events, issues, actions and recorded
history. The user-facing guide is [README.md](README.md), the provider verification matrix is
[VERIFICATION.md](VERIFICATION.md), and this file is the rule set for changing the code.

## Orientation

```
src/ItaiMarom.AiUsagePlugin/
  Program.cs                 builder chain - a few lines and RunAsync
  Composition.cs             DI wiring for the stores and services
  manifest.json              identity, icon, per-platform entrypoints, ai declaration
  macrodeck-build.json       one publish target per declared entrypoint
  PluginIntegration.cs       lifecycle and every capability opt-in
  Domain/                    MetricSnapshot, ConnectionSnapshot, models, status, inventory
  Providers/                 adapter contracts, HTTP, OpenCode Go, generic JSON connector, cURL parser,
                             experimental OpenAI, Anthropic, Mistral, xAI, Kimi, Vercel AI Gateway,
                             MiniMax M Plan / pay-as-you-go, MartLLM, OpenRouter, DeepSeek, Synthetic,
                             Groq, Z.AI / BigModel adapters, local CLI usage adapters (Claude Code
                             CLI cache/command, Codex CLI app-server, Grok CLI command, Antigravity
                             CLI command), LocalSignIn helper, API-key Cursor adapter, Statuspage
                             status feed
  Services/                  snapshot stores, UsageService scheduler, history, status polls, formatting
  ConfigFlow/                provider group picker, sign-in method picker, account flow (API key /
                             local CLI usage cache or command), generic import/preview flow
  Widgets/                   AI Usage Hub Metric (ring/bar) and Overview (rows/rings) views, configuration and session adapter
  Variables/                 eager variables + variable catalog provider
  Events/                    event definitions, dynamic options and transition evaluator
  Actions/                   refresh, export history, quick links, show hub
  Pages/                     hub page, quick-links modal, export modal, link-aware session
  Localization/Strings.resx  every user-facing string
  Assets/icon.svg            AI-assisted icon the manifest declares
store/                       Store screenshots, listing copy and their build scripts
  src/img/                   real Macro Deck captures used by the HTML slides
tests/ItaiMarom.AiUsagePlugin.Tests/  unit tests, provider fixtures and the harness integration tests
```

## Store gate

A plugin is published through the Macro Deck Store, and the Creator Portal refuses a build that breaks
its policy. The policy changes over time, so never rely on a copy, on memory or on an earlier fetch in
the same session. **Fetch every document below again before you start a change and again before you call
it done.** If one cannot be fetched, say so and stop rather than assuming it still says what it said last
time.

| What | Where |
| --- | --- |
| Creator Guidelines (Markdown) | <https://api.macro-deck.app/api/v1/public/creator-guidelines> |
| Blocked packages (JSON) | <https://api.macro-deck.app/api/v1/public/dependency-policy/blocked-packages> |
| Minimum SDK version and allowed Macro Deck packages (JSON) | <https://api.macro-deck.app/api/v1/public/dependency-policy/sdk> |

A change is not done until all six hold:

1. The plugin follows the Creator Guidelines, in full.
2. No blocked package is in the dependency graph (`dotnet list package --include-transitive`).
3. The Macro Deck SDK is at least `minimumSdkVersion`.
4. Every package whose id starts with `MacroDeck.` is in `allowedMacroDeckPackages`.
5. The manifest names its author, licence and repository. `publisher.name` must match the Creator
   Portal owner, `license` is an SPDX identifier and `repository` is the GitHub repository the plugin
   is released from.
6. `macrodeck-plugin test` passes on every platform in `entrypoints`, with no Required failure.

Report which version of the guidelines was checked (the `X-Creator-Guidelines-Version` header) and
whether each point holds.

Creator Guidelines §8 allows credentials to be collected only with a legitimate and clearly
communicated purpose and only the access actually needed. The plugin's local CLI usage adapters rest
on that basis: they are opt-in per connection, gated by the `consent` checkbox on the setup step
before any local file or CLI is read, limited to provider CLI usage cache/command patterns (never
reading, copying or refreshing OAuth tokens, and never calling private endpoints with CLI
credentials), and explained in `PRIVACY.md` ("Why CLI usage caches/commands are used (legitimate
purpose)") plus the `Why:` instructions in setup. Browser session cookies are not used at all. Any
change touching those flows must keep the consent gate, the purpose text and the privacy section in
sync; do not weaken them without checking the current guidelines again.

## Versions and dependencies

- Macro Deck packages are pinned to one version in `Directory.Packages.props` (`MacroDeckSdkVersion`,
  currently 3.0.5). The CLI in `README.md` and the workflows must be the same version. Bump them
  together, and only to a stable release unless no stable exists.
- No third-party NuGet package beyond the Macro Deck SDK and the test packages. JSON paths, mapping,
  cURL parsing and status parsing are implemented in-house on the BCL; do not add a package for them.

## Identity and contracts

- Identity is `manifest.json` only: package id `com.itaimarom.ai-usage-hub`, publisher `ItaiMarom`,
  Apache-2.0, repository `https://github.com/dominic25/ItaiMarom.AiUsagePlugin`.
- The manifest `ai` declaration is `interaction: false`, `generatedContent: false`,
  `generatedAssets: true`: the plugin runs no inference and generates no content at runtime, while
  the package contains AI-assisted assets (the icon, Store slide layouts and documentation). Keep the
  Creator Portal AI declaration at the same values and README honest about AI assistance; do not
  change one side alone.
- Ids written in source are stored in user data. **Never rename them:**
  - Widget type ids: `usage-tile` (**AI Usage Hub · Metric**) and `usage-board` (**AI Usage Hub ·
    Overview**). Every widget display name starts with `AI Usage Hub · ` so it is identifiable in the
    picker; rename display names only, never these ids. The short-lived local ids `usage-meter` and
    `usage-gauges` were merged into the `style` and `layout` keys below before the first release and
    must not return as widget types.
  - Widget data keys: `connection`, `metric`, `style` (`ring` default, `bar`), `row1Connection`..
    `row8Connection`, `row1Metric`..`row8Metric`, `layout` (`rows` default, `rings` or `graph`; both
    use the same eight row keys), `showTotal`, `flows` and the standard appearance keys. Missing or
    unknown `style` / `layout` values fall back to `ring` / `rows` so existing stored widgets keep
    working.
  - Action ids: `refresh-usage`, `export-history`, `open-quick-link`, `show-hub`.
  - Event ids: `usage-threshold`, `quota-reached`, `limit-reset`, `credit-expiry`, `auth-failure`,
    `stale-data`, `provider-status`.
  - Variable resource ids (catalog): `<connectionGuid:N>`, `<connectionGuid:N>/<metricId>`,
    `<connectionGuid:N>/<metricId>/text`, `<connectionGuid:N>/<metricId>/reset`,
    `<connectionGuid:N>/status`.
  - Eager variable definition ids: `ai-usage-<connectionGuid:N>-<metricSlug>` with `-text` and
    `-reset` suffixes (metric slug truncated to fit the 64-character declared id bound) and
    `ai-usage-<connectionGuid:N>-status`; names are `ai_usage_<connectionSlug>_<metricSlug>`,
    `..._text`, `..._reset`, `..._status` with `_2`, `_3` suffixes for collisions. Both the definition
    ids and the names can be stored in user profiles and templates.
  - Modal/dialog view ids: `hub`, `quick-links`, `history-export`; page id `hub`.
  - Config entry keys: `providerGroup`, `provider`, `refreshSeconds`, `apiKey` (an API key); generic
    keys in `GenericKeys`
    (`url`, `method`, `auth`, `headerName`, `queryParam`, `username`, `allowInsecureHttp`,
    `headersJson`, `body`, `mappingJson`, `metricId`.., `moreMetricsJson`, `modelsJson`, `linksJson`,
    `statusFeedUrl`; secrets `secret`, `extraSecretHeaders`, `extraQueryParams`).
  - Storage keys: `history-<connectionGuid:N>`.
- Connection ids are config entry GUIDs, so widgets, variables and history keep pointing at the same
  account when its settings change.

## Truthfulness rules (non-negotiable)

- Show only provider-supplied values. The allowed arithmetic is: a percentage from a supplied used
  value and supplied limit (`MetricSnapshot.PercentFrom` / `WithDerivedPercent`), preferring a
  provider-supplied percentage; the clearly labelled computed total of selected board rows; and exact
  unit normalization where the provider documents the representation (Anthropic cost cents → currency
  units by dividing by 100; xAI's inverted prepaid USD-cents ledger by negating and dividing by 100;
  Antigravity `remainingFraction`/`remaining_fraction` 0..1 → remaining percent by
  multiplying by 100). Never derive a percentage for a `remaining` metric, never invert a remaining
  fraction into a used percentage, and never sum provider buckets.
- The one estimate allowed is the Graph layout's clearly labelled end-of-period projection
  (`UsageForecast.Project`): `percentUsed * totalWindow / elapsedWindow` from a supplied or derived
  used percentage, a future `ResetsAt` and a documented `MetricPeriod` (hourly, rolling 5 hours,
  daily, weekly or monthly). It is shown only as "Projected X% at reset", never stored in snapshots,
  variables, history or events, never shown for remaining-direction metrics, and hidden when the
  snapshot is stale or failed. No other burn rate, pace or runway is estimated.
- Never infer plan allowances from tier names or pricing, never read conversation logs or browser
  cookie databases, never count tokens, never convert currency, never make inference requests. Local
  CLI usage adapters may read only a provider CLI's own usage cache or run its own read-only usage
  command; they never read credential/OAuth files or tokens, never call private endpoints directly
  with CLI credentials, and never write or refresh CLI credentials. Browser session cookies are never
  requested or read. Local CLI usage adapters are allowed only under Creator
  Guidelines §8's legitimate-and-clearly-communicated-purpose standard: opt-in per connection, an
  explicit `consent` checkbox on the setup step before anything is read, and purpose, scope and
  safeguards documented in `PRIVACY.md` ("Why CLI usage caches/commands are used") and the setup
  instructions.
- Preserve unit, currency, window, scope and direction (`Used`/`Remaining`).
- A metric missing from a response is omitted (shown as "Not supplied"), never `0`. On the next
  successful fetch the metrics list is replaced wholesale, so removed metrics disappear.
- Transient failures (`Network`, `RateLimited`, `ProviderError`) may keep the last successful metrics
  only as `ConnectionStatus.Stale` with `FetchedAt`. Hard failures (`Authentication`, `Entitlement`,
  `EndpointChanged`, `Rejected`, `InvalidResponse`, `Configuration`) are `ConnectionStatus.Error` with
  no metrics. Variables read Unavailable unless the snapshot is `Ok`.
- The Usage Board total appears only for two or more fresh `Ok` amount rows sharing unit, currency,
  window, scope and direction; percent-only rows never have a total.

## Provider rules

- Adapters that expose reset-based usage percentages set `MetricSnapshot.Period` to the documented
  `MetricPeriod` (OpenCode Go rolling/weekly/monthly, Claude Code CLI and Codex CLI 5-hour/weekly,
  Grok CLI weekly/monthly, Mistral monthly where a reset is supplied, MiniMax 5-hour/weekly,
  Synthetic hourly/daily/weekly/monthly, Z.AI and Vercel Token Pass windows). Leave
  `MetricPeriod.None` when the window is not documented; the
  graph then shows no line for that metric and reports "No reset window to graph".
- Experimental providers and methods must invite feedback in the setup flow (`UsageConfigFlow` adds
  `Strings.Setup.Experimental.*` instructions covering what to include in a GitHub issue and the log
  file locations per OS, plus Discord/GitHub links whenever the chosen provider or method is
  experimental), on integration issues (`HelpUrl = CommunityLinks.ExperimentalIssueUrl` and the
  experimental hint), and in README. The Discord link is the official Macro Deck invite
  (`CommunityLinks.DiscordUrl` = `https://discord.gg/FNndKDN8py`), never the old misspelt host.
  Failed fetches are logged at Warning once per failure episode and on category change, recoveries
  at Information, with connection id/name, provider id, experimental flag, failure category, safe
  failure detail and failure count; never log credentials, headers,
  response bodies or file contents. The issue template lives at
  `.github/ISSUE_TEMPLATE/experimental-provider.yml`.
- Only **OpenCode Go** (live-tested by the publisher) and the **Generic HTTP/JSON** connector (tested
  against a local mock server) are presented as tested. OpenAI, Anthropic, Mistral, xAI, OpenRouter,
  DeepSeek, Moonshot Kimi, Vercel AI Gateway, MiniMax M Plan, MiniMax pay-as-you-go, MartLLM, Synthetic,
  Groq, Z.AI, Z.AI BigModel China, Claude Code CLI, Codex CLI, Grok CLI, Antigravity CLI and Cursor
  are **experimental**: labelled in descriptor names, descriptions and README, built from published
  API docs, provider CLI tooling or observed requests (and, for Z.AI / the local adapters, the usage
  endpoints those tools call), and must not be advertised as live-verified until someone records a
  live test. Antigravity CLI has a publisher live check with the publisher's real local setup on
  2026-12-28 (`agy`, Gemini weekly remaining bucket), recorded in VERIFICATION.md, and stays labelled
  experimental until verified across plans. The plugin ships 17 providers with 22 adapters/methods:
  2 tested providers and 15 experimental providers (20 experimental methods).
- Gemini CLI sign-in and Claude Code OAuth-token sign-in were removed at Store review because Google
  and Anthropic do not permit third-party software to use those sign-ins; do not add them back.
  Anthropic remains available through its API-key adapter, and Claude Pro/Max plan usage is exposed
  only through Claude Code's own usage cache and read-only CLI command (no OAuth token read, no
  private endpoint call). OpenAI/ChatGPT plan usage is exposed only through Codex CLI's documented
  read-only app-server method `account/rateLimits/read` (no `auth.json`/OAuth token read, no private
  ChatGPT endpoint call). Grok/SuperGrok plan usage is exposed only through Grok Build CLI 2.x's
  documented `grok usage --json` command (no token/credential read, no xAI endpoint call). Never add
  an adapter that reads or refreshes CLI OAuth tokens or calls a private endpoint with them.
- Local CLI usage providers (Claude Code CLI, Codex CLI, Grok CLI, Antigravity CLI) are
  `ProviderCredentialKind.LocalSignIn`: no secret field, no key stored by the plugin, and the setup
  flow validates by running one read-only usage fetch. The account step requires the `consent`
  checkbox (`Setup.Consent.*`) before validating or reading anything, and the setup instructions start
  with a `Why:` explanation of the legitimate purpose. They read only provider-owned usage cache
  (`cachedUsageUtilization` in `~/.claude.json` or `$CLAUDE_CONFIG_DIR/.claude.json`) or use the
  provider's own read-only usage interface/command (`claude -p /usage --no-session-persistence
  --output-format json` with closed stdin and a 60 s timeout; the literal `codex app-server` over
  stdio JSONL exchanging only `initialize`, `initialized` and `account/rateLimits/read` with a 30 s
  timeout; `grok --version` requiring major 2+ then the fixed `grok usage --json` command with a
  30 s timeout; `agy --print /usage --print-timeout 20s --output-format json`, alternate
  `agy usage --json`, with `AGY_CLI_DISABLE_AUTO_UPDATE=true`) with bounded timeouts, no shell, and
  fixed argument lists. Claude, Codex and Grok are started with `LocalSignIn.CreatePrivateWorkingDirectory()`
  (a fresh owner-only empty directory per run, deleted afterwards), never the shared temp folder. Grok non-ok statuses (`apiKey`,
  `managedByTeam`, `modelEndpoint`, `selfMetered`, `noBillingData`) are configuration failures, never
  zero, and `payAsYouGo` is ignored. They never read credential/OAuth files, never write, rotate or
  refresh credential files on disk, never copy CLI tokens into plugin configuration, never log file
  contents or process output, and never read conversation logs/history. Environment overrides
  `CLAUDE_CONFIG_DIR`, `CLAUDE_BIN`, `CODEX_BIN`, `CODEX_INSTALL_DIR`, `GROK_BIN`, `GROK_BIN_DIR`,
  `GROK_HOME` and `AGY_BIN` are honoured; `CLAUDE_BIN`/`CODEX_BIN`/`GROK_BIN`/`AGY_BIN` only accept
  existing executable paths while lookup also checks PATH and standard install locations for the CLI.
- There is no browser-session sign-in: Claude web and ChatGPT web adapters were removed, and no adapter
  or helper may ask for, parse or send a browser session cookie. Cursor uses only its official Admin
  API with a Team API key the user enters.
- Every built-in descriptor must have a fixture scenario in
  `ProviderContractHarnessTests.cs` (runs config entry → `UsageService` → registry → snapshot with no
  network/account) and a row in [VERIFICATION.md](VERIFICATION.md). Adding or changing a provider means
  updating its fixture, contract tests, matrix row and source note in the same change. Contract fixtures
  come from official docs, provider CLI source or recorded responses without secrets; fixtures alone
  never justify removing the experimental label — only a recorded live result does.
- Provider adapters never sum buckets, invent totals or convert currency. Antigravity reports quota
  buckets as supplied `remaining` percentages (fraction × 100) and never inverts them into used
  percentages; Claude Code CLI reports the supplied 5-hour, weekly and per-model weekly percentages
  from Claude Code's cache (refreshing by running the CLI's `/usage` command when stale), never
  deriving its own percentages; Codex CLI reports the supplied rate-limit windows from Codex
  app-server's `account/rateLimits/read` (primary/secondary and per-limit buckets), never deriving
  its own percentages; Grok CLI reports the supplied `usedPercent`, period and reset time from
  `grok usage --json` (ignoring `payAsYouGo` and never turning non-ok statuses into zero); Cursor
  calls `POST https://api.cursor.com/teams/spend` with the Team API key the
  user enters (Basic auth) and follows the reported pages up to `MaxPages`; each team member's supplied
  `overallSpendCents` (normalized exactly from cents to USD) and `fastPremiumRequests` are separate
  metrics, never summed across members, with no invented percentage. OpenAI reads single supplied
  daily cost buckets (today and yesterday) and today's completions usage bucket, and omits a bucket
  with more than one result instead of adding results; it shows no monthly total. Anthropic uses the
  Analytics API without `group_by`/`time_bucket_width` so the provider returns one aggregate
  month-to-date row (cents are normalized exactly to the supplied currency unit); multiple rows are
  refused. Mistral reads `/v1/billing/budget` percentages and sends the key in `x-api-key` (and
  bearer). xAI uses a team-scoped Management API key: validation resolves the team id, an
  organization-scoped key without a legacy team id is refused, and the inverted prepaid USD-cents
  ledger total is negated and divided by 100. Providers whose usage/cost data needs OAuth outside a CLI
  usage cache/command (Gemini API via Cloud Monitoring, Azure OpenAI via Cost Management) or summing paginated line
  items (Together, Fireworks) have no API-key adapter; Gemini plan quota is covered by the Antigravity
  CLI adapter, and the generic connector covers any single endpoint field.
- Groq reads only documented rate-limit response headers from `GET /openai/v1/models` (requests/day,
  tokens/minute) and never shows spend. Z.AI/BigModel send the raw API key in `Authorization` (no
  `Bearer` prefix, as that endpoint requires). MiniMax pay-as-you-go and OpenAI use the encrypted
  `apiKey` field for their Admin API keys; MiniMax M Plan uses an M Plan key; Anthropic accepts an
  Admin API key or a `read:analytics` key. Vercel AI Gateway and Groq also read models.
- Built-in provider status feeds are only the verified Statuspage JSON feeds declared in descriptors:
  OpenAI, Anthropic, Mistral AI, Groq and Vercel AI Gateway (`StatusFeedUrl`). Local CLI adapters of a
  vendor inherit that vendor's verified feed (Claude Code CLI uses the Anthropic feed; Codex CLI
  uses the OpenAI feed). Other providers stay Unknown
  unless the generic connector's explicit `statusFeedUrl` is set; never probe unverified status hosts.
- Never invent management APIs. No key deletion, reveal or secret-display features. The hub shows
  read-only credential inventory (whatever the usage response exposes) and states that no write
  controls are offered while no verified management API exists.
- Built-in error messages may surface only a documented, sanitized `error.message` through
  `ProviderHttp.SafeProviderMessage`; the generic connector never surfaces a response body and reports
  only `HTTP <status>`.
- The named HTTP client `ai-usage-provider` has `AllowAutoRedirect = false` and no client timeout;
  `ProviderHttp` applies a 15 s per-request timeout, a 1 MiB response cap and maps status codes
  (401 Authentication, 403 Entitlement, 404/410 EndpointChanged, 3xx EndpointChanged, 429 RateLimited
  with `Retry-After`, 408/5xx ProviderError transient, other 4xx Rejected).
- Setup flow provider selection is two levels: the first step (`provider`, field `providerGroup`)
  lists provider groups from `ProviderGroups.Build` (Claude, OpenAI, Google Gemini, xAI / Grok,
  MiniMax, Z.AI / BigModel and single-method groups), and the `sign-in` step (field `provider`) lists the
  sign-in methods of the chosen group. Single-method groups skip the `sign-in` step. The stored
  `provider` value stays the adapter id so widgets, variables, history and existing connections keep
  working; `providerGroup` is stored as a plain setting only so the host can prefill the first step
  when editing. Every descriptor must belong to exactly one group; multi-method groups give every
  method a `SignInLabel`; experimental method labels get the localized "(experimental)" suffix.
- Generic connector: HTTPS only, except HTTP for loopback or with explicit `allowInsecureHttp`; URLs
  with user info are rejected; plain `headersJson` must not contain credential header names; secrets
  live only in secret fields (`secret`, `extraSecretHeaders`, `extraQueryParams`); POST bodies are
  capped at 64 KiB. Cookie authentication is not offered (no `cookie` auth option in setup) and
  `Cookie` is rejected as an auth header name; a cURL paste is parsed in memory only and never
  stored or logged, cookie headers and cookie flags are ignored, and a legacy `extraSecretHeaders`
  entry named `Cookie` is never sent.
- Do not log credentials, request bodies, response bodies or URLs carrying query secrets. Log messages
  and exception messages stay English literals.

## Scheduling, storage and lifecycle

- `UsageService` is the one fetch path: one loop per connection, single-flight coalescing, manual
  refresh throttled to 5 s per connection (`force` skips the throttle for issue retry), global
  concurrency cap of 4, jittered intervals clamped to the provider minimum, exponential backoff up to
  30 minutes, and `Retry-After` honoured. Never add a second fetch path from a widget, variable or page.
- Models refresh at most every 6 hours after a successful usage fetch; status feeds poll every 5 minutes.
- `InitializeAsync` reads entries through `ConnectionLoader` with `HostCalls` pacing, reconfigures the
  usage and status services (unchanged connections keep snapshots and loops), attaches the event
  evaluator and starts the 15 s event tick. `ShutdownAsync` detaches events, stops the tick and the
  status service; usage loops stay until the service is disposed so a quick reconnect resumes them.
- Events are evaluated on store changes and timer ticks, never block, and keep transition state per
  binding and connection so an alert does not repeat every poll. Stale-data events wait for at least
  the larger of `afterMinutes` and 2.5 poll intervals of the connection, so slow healthy connections
  do not alert between polls.
- History is bounded (120 samples per metric, 600 per connection, 32 metrics) and persisted only through
  `IIntegrationStorage`. Never write files anywhere else. Export keeps each metric's direction, window,
  scope and currency alongside its samples so remaining values stay distinguishable from used values.

## Async and concurrency

- Forward the cancellation token into everything you await.
- No blocking calls (`.Result`, `.Wait()`, `Thread.Sleep`, `GetAwaiter().GetResult()`) in SDK contract
  types or anything reachable from them.
- No `async void` except event handlers.
- Raise store events outside locks; views subscribe to store `Changed` events and dispose their
  subscriptions in the session's `DisposeAsync`.

## Localization and UI

- Every user-facing string is a key in `Localization/Strings.resx`, reached through `Strings.*` (or
  `LocalizedTexts.Resolve` where plain text is needed). Placeholders are named `{name}` and must not
  repeat within one template; a key path segment must not equal the method name below it
  (for example avoid `X.Y.Y`). Log and exception messages stay English literals.
- The manifest `languages` array is generated by `build`/`pack`; never hand-edit it.
- Views use the Macro Deck UI DSL (`UiStack`, `UiGauge`, `UiRangeBar`, `UiWhen`, `UiResponsive`,
  `UiState`, `UiConfigButton`, ...). Widget roots use `UiWidgetSafeArea.For(surface)` padding and paint
  a background only when the appearance sets one. Text uses theme roles (`UiComponentTextRoles`);
  literal `#rrggbb` colours are only for data states (amber stale, red limit reached/failure), an
  explicit user accent/fallback range-bar colour (`WidgetChrome.DefaultAccent` when a range bar has no
  accent or state colour; `UiRangeBar` has no reader-accent default), the Graph's categorical series palette
  (`UsageGraphWidget.Palette`) and its neutral chart scaffolding (`UsageGraphWidget.GridColor` and
  `UsageGraphWidget.AxisColor` for gridlines and the baseline only) - the accent override is the only
  colour painted on a healthy gauge when set, otherwise `UiGauge.LevelColor` stays unset so the
  reader's accent shows.
- A usage visualization is drawn only with a `UiGauge` whose `Level` is the 0..1 percentage fraction
  (falling back to a `UiRangeBar` with the same 0..1 `End`) or a `UiRangeBar` whose `End` is that
  fraction, and is wrapped in `UiWhen` so it is absent when no percentage exists. Widget metric pickers
  merge the latest snapshot's metrics (including live-only metric ids) with the static catalogue by id
  and keep a saved metric visible as "not currently supplied" when its provider stops returning it.
  Waiting/error/not-supplied rows, rings and graph legends keep the metric label and show the
  connection/error in their sub-line instead of replacing the label. The Graph layout uses
  `UiShape` path leaves in one combined chart instead of `UiChart`: each series is filtered to its
  current documented reset window (`PeriodStart(ResetsAt, Period)` to `ResetsAt`) and plotted at its
  actual recorded timestamps (normalized over the shared real date/time x-axis from the earliest
  current window start to the latest current reset, clamped 0..1) with percent y from recorded
  `HistoryStore` samples (0..1) on a fixed 0–100% y scale with labels at 100/75/50/25/0% and
  horizontal gridlines at those steps. For one metric the domain is exactly its current window (for
  example 5 hours for OpenCode Go rolling, the current week or month). Five dynamic tick labels come
  from `UsageText.FormatGraphAxis` (local clock time for spans under a day, month/day for multi-day
  spans, short date for a year or more) with the caption "Local time (window start to reset)". The
  axes, grid and plot are hidden while a placeholder message is shown. Series use a distinct
  `UsageGraphWidget.Palette` colour (never the reserved amber/red state colours). History/live
  samples outside the current window are not plotted; history is a solid `M/L` path. The single
  `UsageForecast` projection (used metrics only, fresh data only) is a separate **dashed** `M/L` path
  from now to that metric's own reset time (projected/100), ending exactly at its reset. No
  smoothing, resampling, interpolation or invented points. Only used-direction metrics are charted
  (supplied used percentage, or derived from supplied used value + limit); remaining-direction
  metrics are never turned into a percentage and appear only in the legend. A stale snapshot's last
  point sits at its `FetchedAt`, never at now. A series path is omitted when no usage percentage
  exists, the window is undocumented, or fewer than two points are available; the legend row carries
  current value, reset/context and projection text with a readable minimum legend font size
  (17 CSS px cap for a single series).
- Data-state colour thresholds (`WidgetChrome.StateColor`) use only supplied values: amber/stale or at
  `WarningPercent` (80%), red at 100% or when the provider reports the limit reached; a user accent
  paints healthy readings. Reset text is a clock difference to the provider-supplied `ResetsAt`
  (`UsageText.ResetsInLine`/`Countdown`). The only pace-derived value is the labelled Graph projection
  above; never add other burn-rate, pace or runway estimates.
- Dialog (modal) surfaces render only the generic `ui.*` components (`UiStack`, `UiTextRun`, `UiButton`,
  `UiList`, `UiIcon`, `UiWhen`, `UiGauge`, ...). Config-only components (`UiSplit`, `UiConfigStack`,
  `UiHeading`, `UiConfigButton`, `UiCodeInput`, `UiCopyValue`, `UiEmptyState`) render on config and page
  surfaces and show nothing inside a modal, leaving the dialog blank. Keep a dialog root a non-filling
  stack (`ModalChrome.Wrap`) so a tall view keeps its height and the modal scrolls instead of squeezing
  children to zero. Use generic components for `HubDialogController`, `QuickLinksView` and
  `ExportViews`.
- Variables: `IVariableProvider.Variables` returns the eager declarations built from configured
  connections and `MetricCatalogue.Static` (status plus numeric, text and reset variables per metric,
  capped at `VariableLimits.MaxEagerVariablesPerProvider`); `DeclaredVariables` returns name templates
  for an unconfigured integration; the catalog keeps its resource ids for live-only metrics.
  `PluginIntegration.InitializeAsync` calls `context.Variables.NotifyDeclarationsChangedAsync()` after
  loading connections and snapshot changes request a best-effort `RequestRefreshAsync()`. Eager
  variable ids must be valid declared local ids (lowercase kebab case, at most 64 characters); names
  must be canonical `^[a-z][a-z0-9_]*$` and unique. Reset variables use a 60-second refresh interval so
  the countdown stays useful; metric/status variables use the connection interval.
- In tests, static localized text appears as `{"$localized": ...}`; dynamic text states are plain
  strings resolved through `LocalizedTexts`.
- Store slides live in `store/` (HTML/CSS in `store/src`, built with `store/build.ps1` and checked with
  `store/validate.ps1`: 1920x1080, 16:9, at most 1 MB). Every UI panel must be a real capture from
  Macro Deck with the plugin installed, and slide claims must stay within [README.md](README.md).
  Recapture the deck after a visible widget change; never draw fake plugin UI into a slide.

## Verifying a change

Run, in this order:

```powershell
dotnet build ItaiMarom.AiUsagePlugin.slnx -c Release -warnaserror
dotnet test ItaiMarom.AiUsagePlugin.slnx -c Release
macrodeck-plugin test --project src/ItaiMarom.AiUsagePlugin --required-only
```

Before packing a release:

```powershell
macrodeck-plugin build --source src/ItaiMarom.AiUsagePlugin --output ./artifacts
macrodeck-plugin inspect --artifact ./artifacts/com.itaimarom.ai-usage-hub-1.13.1.macroDeckPlugin
macrodeck-plugin validate --level publication --artifact ./artifacts/com.itaimarom.ai-usage-hub-1.13.1.macroDeckPlugin
```

The tests need no network and no real provider account: HTTP is a stub handler and the provider
fixtures are recorded response shapes. `ProviderContractHarnessTests` must keep passing for every
descriptor. Do not claim a live provider check was done unless it was done with a real API key or a
real local CLI usage cache/command held by the publisher, and record it in [VERIFICATION.md](VERIFICATION.md)
with the date and the observed result.

## Workflow

- Work on a branch, not directly on `main`: `feature/`, `fix/`, `refactor/`, `chore/`, `docs/` or
  `ci/`, with a short kebab-case description.
- Keep changes focused; no unrelated reformatting.
- Do not push, tag or create a GitHub release unless asked. Creating a release starts a build upload to
  the Creator Portal.
- Do not add AI attribution or co-author trailers.
- Update `README.md` when behaviour, setup or provider coverage changes. Update this file when a rule
  stops being true. Update `PRIVACY.md` when what is stored or sent changes.
