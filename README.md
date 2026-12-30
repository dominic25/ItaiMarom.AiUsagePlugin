<img width="1920" height="1080" alt="AI Usage Hub for Macro Deck 3" src="store/01-hero.png">

# AI Usage Hub for Macro Deck

Track AI service usage across providers in one Macro Deck 3 plugin: widgets for the deck, a hub page
for the details, variables, alerts and events for automations, model lists, quick links and recorded
history. One plugin, one integration, as many saved connections as you need.

<a href="https://macro-deck.app/store/com.itaimarom.ai-usage-hub">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://assets.macro-deck.app/branding/Open%20in%20the%20Macro%20Deck%20Store%20Badge%20Dark.png">
    <img alt="Open in the Macro Deck Store" src="https://assets.macro-deck.app/branding/Open%20in%20the%20Macro%20Deck%20Store%20Badge%20Light.png" height="56">
  </picture>
</a>

The icon in `Assets/icon.svg` is an original hand-drawn asset. The screenshots and the Store listing
copy in `store/` were captured from a real Macro Deck session running the plugin's demo profile. The
hub is read-only: it never runs prompts, inference or generation, and it never changes a provider
account.

## What it does

Two widgets cover five looks, and both names start with **AI Usage Hub ·** so they are easy to find in
the picker:

- **AI Usage Hub · Metric** (`usage-tile`) - one metric from one connection. Choose **Ring** (a
  theme-aware ring gauge tile with the value and qualifier inside, status icon badge, reset countdown,
  adaptive compact/wide layouts and a context line in wide tiles) or **Bar** (a horizontal meter card
  with a heading, status badge, big value, qualifier, slim progress bar, reset countdown and a wide
  side-by-side layout). A ring or bar is drawn only when the provider supplies a percentage or a used
  value with a limit.
- **AI Usage Hub · Overview** (`usage-board`) - up to eight connection + metric items in one tile.
  Choose **Rows** (compact rows with a title, sub-line, reset countdown, slim bar when a percentage
  exists, alert icons on problem rows, adaptive density and an optional "Selected total (computed)"
  row), **Rings** (the same items as one to eight compact ring gauges with value, qualifier, label,
  alert icon and reset countdown) or **Graph** (one combined chart of recorded usage progress for all
  selected items with a 0–100% scale, gridlines, each series in its own colour, and a dashed linear
  projection to period end when the window is documented). The computed total
  appears only in Rows, and only when every selected row is a fresh supplied amount in the same unit,
  currency, window, scope and direction. Percentages are never added or averaged.
- **Hub page** - per-connection status, usage meters, provider status, model list, quick links,
  connection details (whatever the provider reports, never secrets) and recorded history with a JSON
  export window.
- **Variables** - ready-to-use eager variables for every connection and documented metric (a number, a
  text form and a status variable), so any Macro Deck widget, template or script can reference them
  directly, plus a browsable catalog for metrics that only appear in a live response. Bound by stable
  resource id (`<connectionGuid>/<metricId>`, `.../text`, `<connectionGuid>/status`).
- **Alerts and events** - usage threshold, quota reached, limit window reset, credit/key expiry
  approaching, authentication/entitlement failure, stale data and provider status changed. Stale-data
  alerts wait for at least the configured minutes and 2.5 poll intervals of the connection. Events can
  publish to Macro Deck automations and optionally raise a Macro Deck notification.
- **Actions** - refresh usage (the default short-press action of every widget), export recorded history,
  open quick links and show the hub. There are no prompt, inference, chat or generation actions.
- **History** - bounded samples of extracted values with fetch timestamps, stored through Macro Deck's
  integration storage and clearly labelled as plugin-recorded, not provider-reported, history.

### Truthfulness rules

- Only provider-supplied values are shown. The only arithmetic allowed is a percentage derived from a
  supplied used value and a supplied limit (a percentage supplied by the provider is always preferred);
  the clearly labelled computed sum of selected board rows; and exact unit normalization where a
  provider reports a figure in another documented representation (Anthropic cents → USD, xAI inverted
  prepaid cents → USD, Gemini CLI / Antigravity remaining fractions 0..1 → remaining percentage, which
  is never turned into a used percentage), which the adapter documents. Provider buckets are never
  summed into a total that the provider did not return.
- Plan allowances are never inferred from tier names or prices, tokens are never counted locally,
  conversation logs are never read and browser cookie databases are never accessed. Local CLI
  credentials and pasted session cookies are read only when you add such a connection and confirm the
  consent checkbox, only for that fetch, and only to call the provider's own read-only usage endpoint;
  they are never written, logged, refreshed to disk or sent anywhere else. See
  [PRIVACY.md](PRIVACY.md#why-existing-sign-ins-are-used-legitimate-purpose) for the legitimate purpose
  under Macro Deck Creator Guidelines §8. No billable inference request is ever made to obtain
  rate-limit data.
- Provider units, currency, window, scope and direction (`used` vs `remaining`) are preserved as
  supplied. Currency is never converted.
- Countdowns ("Resets in 2h 15m") are clock differences to a provider-supplied reset time. Warning
  colours come only from supplied percentages (amber from 80%, red at 100% or when the provider reports
  the limit reached). The one estimate the plugin shows is the Graph layout's **"Projected X% at
  reset"**: a linear end-of-period projection computed locally from the supplied used percentage and
  the documented window length (`UsageForecast`). It is labelled as a projection, never presented as
  provider data, only computed for used-direction metrics with a supplied or derived percentage, a
  future reset time and a documented window, and hidden on stale or failed data; remaining metrics get
  no usage line and no usage projection. No other burn rate, pace or runway is estimated.
- A missing metric is shown as **"Not supplied"**, never as `0`, an empty bar or a made-up percentage.
  A metric removed from a successful response stops being shown.
- A transient failure (network, rate limit, provider error) keeps the last successful values only with
  an explicit **Stale** marker and their timestamp. Authentication, entitlement, endpoint and other hard
  errors show the error state instead of an old number.

## Screenshots

These are real captures from Macro Deck 3.1.2 with version 1.11.0 installed, composed into Store
slides (sources and rebuild scripts live in [`store/`](store/README.md)). The deck is the **AI Usage
Hub Demo** profile on its **AI Usage** and **Usage Graph** folders, reading the publisher's live
OpenCode Go connection (7% rolling, 13% weekly and 47% monthly at capture time).

| | |
| --- | --- |
| ![The Metric widget in Bar and Ring styles](store/02-widgets.png) | ![The Overview widget in Rows and Rings layouts](store/03-board-gauges.png) |
| ![The Overview widget's combined Graph layout with coloured series and dashed projections](store/04-graph.png) | ![The two AI Usage Hub widgets listed on the integration page](store/05-names.png) |
| ![The 5 by 4 demo deck at a glance](store/01-hero.png) | |

## Providers

| Provider | Endpoints read | Status |
| --- | --- | --- |
| **OpenCode Go** | `GET /inference/go/v1/usage`, `GET /inference/go/v1/models` | Reference adapter, live-tested by the publisher against an OpenCode Go account. |
| **Generic HTTP/JSON** | Any provider's own endpoint or dashboard request | Configurable read-only request with a JSON mapping, tested against a local mock HTTP server. |
| **OpenAI** | `GET https://api.openai.com/v1/organization/costs`, `GET /v1/organization/usage/completions` | **Experimental.** Requires an organization Admin API key. Today's and yesterday's supplied daily cost buckets, plus today's input/output tokens and requests; daily buckets are never summed into a monthly total. Built from published API docs; not yet live-verified. |
| **Anthropic** | `GET https://api.anthropic.com/v1/organizations/analytics/cost`, `GET /v1/organizations/analytics/usage` | **Experimental.** Requires an Admin API key or a key with the `read:analytics` scope for a Claude Console or Enterprise organization. Month-to-date cost, tokens and requests from the provider's aggregate row (cost normalized from cents to USD). Built from published API docs; not yet live-verified. |
| **Mistral AI** | `GET https://api.mistral.ai/v1/billing/budget` | **Experimental.** Requires a Mistral API key that can see organization inference usage. Provider-supplied monthly API and Vibe budget used percentages and reset times. Built from published API docs; not yet live-verified. |
| **xAI** | `GET https://management-api.x.ai/auth/management-keys/validation`, `GET /v1/billing/teams/{team_id}/prepaid/balance` | **Experimental.** Requires a team-scoped xAI Management API key (not an inference key). Prepaid credit balance in USD, normalized from the inverted USD-cents ledger. Built from published API docs; not yet live-verified. |
| **Moonshot Kimi** | `GET https://api.moonshot.ai/v1/users/me/balance` | **Experimental.** Available, voucher and cash balances in USD. Built from published API docs; not yet live-verified by the publisher. |
| **Vercel AI Gateway** | `GET https://ai-gateway.vercel.sh/v1/credits`, `GET /v1/models` | **Experimental.** Credit balance, total credits used, Token Pass credit and 5-hour window, and the model catalogue. Built from published API docs; not yet live-verified. |
| **MiniMax M Plan** | `GET https://api.minimax.io/backend/account/token_plan/remains_percent` | **Experimental.** 5-hour and weekly used percentages and reset times from an M Plan key. Built from published API docs; not yet live-verified. |
| **MiniMax pay-as-you-go** | `GET https://api.minimax.io/v1/admin/balance` | **Experimental.** Pay-as-you-go wallet available, cash and voucher balances. Requires a MiniMax Admin API key, not an inference key. Built from published API docs; not yet live-verified. |
| **MartLLM** | `GET https://api.martllm.com/v1/balance` | **Experimental.** Available and total balance in USD. Built from published API docs; not yet live-verified. |
| **OpenRouter** | `GET https://openrouter.ai/api/v1/key`, `GET /api/v1/models` | **Experimental.** Key spend windows, remaining key cap, free-model requests, budget and inventory. Built from published API docs; not yet live-verified. |
| **DeepSeek** | `GET https://api.deepseek.com/user/balance`, `GET /models` | **Experimental.** Total, granted and topped-up balances per supplied currency. Built from published API docs; not yet live-verified. |
| **Synthetic** | `GET https://api.synthetic.new/v2/quotas` | **Experimental.** Documented subscription counter plus the newer weekly credits/percentage, rolling 5-hour requests, hourly search and free tool-call fields when the endpoint returns them. Built from published docs and observed responses; not yet live-verified. |
| **Groq** | `GET https://api.groq.com/openai/v1/models` (response headers and model list) | **Experimental.** Requests-per-day and tokens-per-minute remaining/limit from Groq's documented rate-limit headers; API keys expose no spend or balance. Built from published API docs; not yet live-verified. |
| **Z.AI** | `GET https://api.z.ai/api/monitor/usage/quota/limit` | **Experimental.** Coding-plan 5-hour and weekly quota percentages and tool-call quota, using the endpoint Z.AI's own coding-plan usage tools call. Built from Z.AI coding-plan usage documentation; not yet live-verified. |
| **Z.AI BigModel China** | `GET https://open.bigmodel.cn/api/monitor/usage/quota/limit` | **Experimental.** Same coding-plan quota fields on the China region host, using a BigModel API key. Built from published documentation; not yet live-verified. |
| **Claude Code sign-in** | `GET https://api.anthropic.com/api/oauth/usage` (token from Claude Code's own credential file or macOS Keychain; expired tokens refreshed in memory via `platform.claude.com/v1/oauth/token`) | **Experimental, no API key.** Reads the OAuth sign-in Claude Code already stores on this computer (read only; the credential file is never rewritten by the plugin) and shows the supplied 5-hour, weekly and per-model weekly limits. An expired or empty access token is refreshed in memory only with Claude Code's public OAuth client. Credential file is never copied, logged or stored by the plugin; conversation logs are never read. Built from the OAuth usage endpoint observed in Claude Code tooling; not yet live-verified by the publisher (the publisher's machine had no active Claude Code token). |
| **Codex sign-in** | `GET https://chatgpt.com/backend-api/wham/usage` (token from `~/.codex/auth.json`) | **Experimental, no API key.** Reads the Codex CLI's stored sign-in (read only) and shows the supplied 5-hour and weekly windows, extra rate limits and plan. Credentials are never refreshed, written, logged or copied; conversation logs are never read. Built from the endpoint the Codex CLI uses; not yet live-verified. |
| **Gemini CLI sign-in** | `POST https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist`, `POST ...:retrieveUserQuota` (token from `~/.gemini/oauth_creds.json`; expired tokens refreshed in memory via `oauth2.googleapis.com/token`) | **Experimental, no API key.** Reads the Google sign-in the Gemini CLI already stores (read only, file never rewritten) and shows the supplied remaining quota per model from Gemini Code Assist. Requires an account eligible for Gemini CLI / Code Assist quota; an ineligible account reports Not entitled (HTTP 403). Built from the endpoint the Gemini CLI uses; token refresh and project lookup were live-checked by the publisher, but the quota read could not be verified with an eligible account. |
| **Antigravity CLI** | Local command `agy --print /usage --print-timeout 20s --output-format json` (alternate `agy usage --json`); no plugin HTTP request | **Experimental, no API key.** Runs the read-only usage command of the Antigravity CLI installed and signed in on this computer and maps the supplied remaining quota buckets. The plugin never reads or writes credentials. Live-checked by the publisher on Windows on 2026-12-28 with the installed CLI: it returned the Gemini weekly quota (100 % remaining). Still labelled experimental until verified across plans. |
| **Claude web session** | `GET https://claude.ai/api/organizations`, `GET https://claude.ai/api/organizations/{id}/usage` (pasted browser session cookie) | **Experimental, no API key.** Paste the claude.ai `Cookie` header (or a cURL copied from the dashboard). The cookie is stored encrypted in Macro Deck's secret field and sent only to claude.ai. Shows the supplied 5-hour, weekly and per-model weekly limits. The endpoint is unofficial, sessions expire after a few weeks and bot-check cookies may be required; not yet live-verified. |
| **ChatGPT web session** | `GET https://chatgpt.com/api/auth/session`, `GET /backend-api/wham/usage` (optional `GET /backend-api/accounts/check/v4-2023-04-27`) with a pasted browser session cookie | **Experimental, no API key.** Paste the chatgpt.com `Cookie` header (or a cURL copied from the dashboard). The cookie is stored encrypted and sent only to chatgpt.com; the session token is kept in memory for the fetch. Shows the supplied 5-hour and weekly windows, extra rate limits and plan. The endpoints are unofficial; the session expires and the site may answer non-browser clients with a bot challenge; not yet live-verified. |
| **GitHub Copilot** | `GET https://api.github.com/copilot_internal/user` (token from `gh auth token`, or `GH_TOKEN` / `GITHUB_TOKEN` when set) | **Experimental, no AI API key.** Reads the GitHub CLI (`gh`) sign-in on this computer (read only; token kept in memory only for the request, never stored, copied or logged) and shows the plan plus the supplied remaining premium request, chat and completion quotas. Pools the plan does not include (`has_quota: false`) are omitted rather than shown as zero. Requires GitHub CLI signed in with an account that has Copilot. Live-checked by the publisher on 2026-12-28 with `gh` CLI: plan `individual`, chat 200/200 and completions 2000/2000 remaining. Still labelled experimental until verified across plans. |
| **Cursor** | `GET https://cursor.com/api/usage-summary` (pasted cursor.com session cookie) | **Experimental, no API key.** Paste the cursor.com `Cookie` header (`WorkosCursorSessionToken=...`) or a cURL copied from the dashboard; a bare `WorkosCursorSessionToken` value is accepted too. The cookie is stored encrypted and sent only to cursor.com. Shows the supplied total, auto-model and API-model usage percentages and the billing-cycle reset. The dashboard endpoint is unofficial and may change; not yet live-verified. |

Setup is organized in two choices: first pick the **provider** (for example Claude (Anthropic),
OpenAI / ChatGPT, Google Gemini, GitHub Copilot, Cursor, MiniMax, Z.AI / BigModel or a single-method
provider such as OpenCode Go), then pick **how to sign in** to that provider (API key, subscription /
local CLI sign-in, or browser session cookie). Single-method providers go straight to their sign-in
form. The provider list and sign-in choices are grouped from the adapters below; experimental methods
are marked experimental.

Experimental providers are labelled "(experimental)" in the picker, descriptor and README. They are
provided as best-effort adapters from published documentation; anything they cannot read is reported as
an error or "Not supplied", never guessed. Until a live verification is recorded for one, treat it as
unsupported by the Store listing's tested scope. The generic connector covers other providers today.

### Reporting experimental providers

Experimental providers and sign-in methods show a feedback note in the setup flow with two links, and
integration issues for experimental connections carry the same report link:

- **If it works on your account**, tell us on the
  [Macro Deck Discord](https://discord.gg/FNndKDN8py) so the result can be recorded.
- **If it does not work**, open a GitHub issue using the
  [experimental provider report](https://github.com/dominic25/ItaiMarom.AiUsagePlugin/issues/new?template=experimental-provider.yml)
  template.

How to write a useful GitHub issue:

1. Keep the template title and fill in the **provider and sign-in method** (for example
   "Mistral AI · API key" or "Claude web session") and the **result**: works, does not work, or
   partially works.
2. Add your **plan and region** and the **Macro Deck version**, then the **AI Usage Hub version**
   shown in Macro Deck's plugin or integration details.
3. Describe **what happened**: the exact message shown in Macro Deck, when it started, and whether
   it ever worked. Do not paste API keys, cookies or full response bodies.
4. **Attach the newest Macro Deck log file.** Macro Deck writes one log per day named
   `host-YYYYMMDD.log` in its logs folder:
   - **Windows:** press Win+R, enter `%APPDATA%\MacroDeck\logs`, press Enter.
   - **macOS:** in Finder choose **Go → Go to Folder** and enter
     `~/Library/Application Support/MacroDeck/logs`.
   - **Linux:** open `~/.local/share/MacroDeck/logs` in your file manager or a terminal.

   Open the log first and remove anything you do not want to share, then drag the newest
   `host-YYYYMMDD.log` into the issue's "Attach files" area (or click "Add files").
5. Submit the issue. Failed fetches are logged at warning level once per failure episode (and again
   if the failure category changes) with the connection id, connection name, provider id, whether
   the adapter is experimental, the failure category, the safe failure detail and the consecutive
   failure count; a recovery is logged at information level. Credentials, request headers, response
   bodies and file contents are never logged. Logs are only attached when you choose to attach the
   file yourself; the plugin sends no telemetry.

**Providers that cannot be read honestly with this integration model are not built in.** A Google
Gemini API key has no public aggregate usage or billing endpoint (Cloud Monitoring needs an OAuth
service account), so Gemini is covered by the **Gemini CLI sign-in** (Cloud Code Assist quota for
eligible accounts) and the **Antigravity CLI** instead of an API-key adapter; the AI Studio web
dashboard has no stable public endpoint. Azure OpenAI usage and cost live in Azure Cost Management with
OAuth credentials; Together and Fireworks return paginated line items or daily buckets that would need
summing. This plugin never sums provider buckets into a total it was not given, so those are left to the
generic connector when a single endpoint field is available; they are not faked by estimation. OpenAI
is the one big provider that only returns daily buckets, so its adapter shows today's and yesterday's
supplied buckets and today's token counts rather than inventing a monthly total.

### OpenCode Go

1. Create a key in the OpenCode Console (personal API key or service account key; on Go Teams any
   member's personal key).
2. In Macro Deck open the **AI Usage Hub** integration setup, choose **OpenCode Go**, enter a
   connection name and paste the key into the API key field. It is stored encrypted by Macro Deck.
3. The setup flow validates the key with one read-only call to
   `https://opencode.ai/inference/go/v1/usage`. A rejected key stays on the form with the provider's
   reason; a temporary network failure still lets you save, and the connection retries later.

The adapter reads the three documented meters (`rolling` 5-hour window, `weekly`, `monthly`), their
`status` (`ok` or `rate-limited`), supplied `percent` (0-100) and `resetsAt`, and the model list from
`https://opencode.ai/inference/go/v1/models` including context/output limits, prices per 1M tokens and
Go/Go Plus/Go Teams monthly usage numbers when supplied.

**Live smoke test for the publisher:** after entering your key in a real Macro Deck session, the tile
for `rolling`, `weekly` and `monthly` should show the same percentages as the OpenCode Console's Go
subscription page, the hub page's model list should list Go models, and the provider status section
should say "Unknown" (OpenCode publishes no status feed this plugin reads).

### Generic HTTP/JSON connector

Use it for any provider that exposes usage, balance or quota through an HTTP request - including
dashboard requests that use a session cookie or bearer token instead of an API key.

1. **Import from cURL (optional).** In the provider's own dashboard open the developer tools, copy the
   request that loads usage (for example "Copy as cURL"), and paste it into the setup flow. The paste is
   parsed in memory only: URL, method, headers, cookies and body are extracted, and credentials are
   moved into the encrypted secret fields. The raw paste is never stored or logged.
2. **Request.** Review the URL, method and authentication:
   - **Authentication:** none, bearer token, API key header (default `X-API-Key`), API key query
     parameter, basic auth, cookie header or a custom header value. All credentials are stored in
     encrypted secret fields. Additional credential-like headers or query parameters found in a cURL
     paste are kept in encrypted fields too (`extraSecretHeaders`, `extraQueryParams`).
   - **URL rules:** HTTPS is required, except plain HTTP for `localhost`/loopback or when "Allow plain
     HTTP" is explicitly enabled for a self-hosted provider on a trusted network. Credentials in the
     URL (`user:pass@host`) are rejected. Redirects are never followed; a redirect is reported as
     "Endpoint changed".
   - **Extra headers / body:** optional JSON object of plain headers (credential headers are rejected
     here) and an optional body for POST (stored as plain configuration - do not put secrets in it).
   - Optional advanced settings: quick links (label to HTTP(S) URL JSON), a Statuspage-compatible
     `status.json` URL for provider status, and the refresh interval.
3. **Metrics mapping.** Map JSON paths from the response to metrics. The guided fields define the first
   metric; add more with the JSON array field. Example mapping document:

```json
{
  "version": 1,
  "metrics": [
    {
      "id": "monthly_spend",
      "label": "Monthly spend",
      "path": "$.data.usage_monthly",
      "aggregate": "first",
      "unit": "USD",
      "currency": "USD",
      "direction": "used",
      "limitPath": "$.data.limit",
      "percentPath": "$.data.used_percent",
      "window": "Monthly",
      "scope": "API key",
      "resetsAtPath": "$.data.resets_at",
      "expiresAtPath": "$.data.expires_at",
      "statusPath": "$.data.status",
      "limitReachedPath": "$.data.exhausted"
    }
  ],
  "models": {
    "path": "$.data.models",
    "id": "id",
    "name": "name",
    "contextLimit": "context_length",
    "outputLimit": "max_output_tokens",
    "inputPrice": "pricing.prompt",
    "outputPrice": "pricing.completion",
    "currency": "USD"
  }
}
```

   - **JSON path subset:** `$`, dotted properties (`$.data.usage`), quoted bracket properties
     (`$['odd-key']`), numeric indexes (`$.items[0]`), wildcard (`$.items[*].cost`, `$.*`) and `[]`
     to flatten an array. It is a selector, not a query language.
   - **Aggregates:** `first`, `sum`, `count`, `min`, `max`. `sum` sums numeric values; `count` counts
     resolved items. A path that does not resolve omits the metric ("Not supplied"); it is never `0`.
     A provider-supplied `0` is kept.
   - **Percentages:** `percentPath` is preferred. Without it, a percentage is derived only for a
     `used` metric that has both a value and a limit. A metric whose unit is `%` treats its value as a
     supplied percentage. `remaining` metrics never gain a derived percentage.
   - **Limit reached:** a truthy `limitReachedPath`, or a percentage of 100 or more.
   - **Timestamps:** ISO 8601 strings or Unix epoch numbers (seconds or milliseconds).
   - **Models mapping:** optional; relative dotted fields inside each item. Only fields the response
     actually supplies are shown.
4. **Preview.** The flow performs the read-only request once and shows the extracted metrics before
   saving. A hard failure (authentication, entitlement, unexpected response) returns to the request
   step with the reason and keeps your draft; a temporary failure lets you save anyway so the
   connection can retry.

### No-API-key providers: local CLI sign-in and browser sessions

These providers avoid API keys entirely. All eight are **experimental** and labelled so in the picker and
descriptions. You opt in by adding a connection for one of them and confirming the consent checkbox on
its setup step; nothing is read until you do. The legitimate purpose under Creator Guidelines §8 is
explained in [PRIVACY.md](PRIVACY.md#why-existing-sign-ins-are-used-legitimate-purpose).

**Local CLI sign-in** (Claude Code, Codex, Gemini CLI, Antigravity, GitHub Copilot):

1. Install and sign in with the provider's own CLI on this computer (Claude Code, Codex CLI, Gemini
   CLI, the Antigravity CLI `agy`, or GitHub CLI `gh auth login` for Copilot). Sign in with your normal
   plan; API-key logins carry no plan limits.
2. In the AI Usage Hub integration setup choose the matching sign-in provider and a connection name.
   No secret field is shown; tick the consent checkbox and the setup flow validates by reading usage
   once.
3. Each poll reads only what is needed from the CLI's own state, read only:
   - **Claude Code:** `~/.claude/.credentials.json` (or `$CLAUDE_CONFIG_DIR/.credentials.json`), with a
     read-only macOS Keychain fallback (`Claude Code-credentials`) when `CLAUDE_CONFIG_DIR` is not set,
     then `GET https://api.anthropic.com/api/oauth/usage`. If the access token is empty or expired and the
     refresh token is still valid, the plugin refreshes it in memory only with Claude Code's public
     OAuth client (`platform.claude.com/v1/oauth/token`) and never writes the credential file. A
     rejected or expired refresh token reports "Sign-in failed" until you sign in with Claude Code
     again.
   - **Codex:** `~/.codex/auth.json` (or `$CODEX_HOME/auth.json`), then
     `GET https://chatgpt.com/backend-api/wham/usage`. The account id comes from the file or the
     token's own claims.
   - **Gemini CLI:** `~/.gemini/oauth_creds.json` (or `$GEMINI_CONFIG_DIR/oauth_creds.json`). An expired
     access token is refreshed with the Gemini CLI's public OAuth client in memory only; the file is
     never rewritten. The project comes from `GOOGLE_CLOUD_PROJECT` / `GOOGLE_CLOUD_PROJECT_ID` or
     `loadCodeAssist`, then `retrieveUserQuota` returns the remaining quota per model. An account
     without a Gemini Code Assist license reports **Not entitled** (HTTP 403), which is the provider's
     answer, not an estimate.
   - **Antigravity CLI:** runs the user's `agy` executable with `--print /usage --print-timeout 20s
     --output-format json` (or `usage --json` on builds that support it) with auto-update disabled
     (`AGY_CLI_DISABLE_AUTO_UPDATE=true`). Lookup order: `%AGY_BIN%` (or `AGY_BIN`), then `agy` on
     `PATH` (with `agy.cmd` as a Windows shim fallback), then `~/.gemini/bin/agy(.exe)`. The plugin
     never reads or writes Antigravity credentials; the CLI performs its own authenticated request.
   - **GitHub Copilot:** runs `gh auth token --hostname github.com` (or uses `GH_TOKEN` /
     `GITHUB_TOKEN` from the environment when set), keeps the token in memory only for the request and
     calls `GET https://api.github.com/copilot_internal/user`. Lookup order for `gh`: `%GH_BIN%` (or
     `GH_BIN`), then `gh` on `PATH`, then the standard GitHub CLI install folders. The token is never
     stored by the plugin, never logged and never copied into configuration.
4. The plugin never writes credential files, never copies CLI tokens into its own configuration, never
   logs them and never reads conversation logs or other CLI history files. Remote endpoints are only
   read when a local sign-in connection exists and the user confirmed the consent checkbox.

**Browser session cookie** (Claude web, ChatGPT web, Cursor, plus the generic connector):

1. Sign in to the provider's own dashboard in your browser.
2. Copy the `Cookie` request header from a dashboard request (developer tools → Network) or use
   **Copy as cURL** on that request.
3. In setup choose **Claude web session**, **ChatGPT web session** or **Cursor**. The account step has
   an **Open the provider dashboard in your browser** link and step-by-step instructions, then paste
   the Cookie header (or cURL) into the **Session cookie** field and tick the consent checkbox. A cURL
   paste is parsed in memory; only the Cookie header value is kept, in Macro Deck's encrypted `apiKey`
   secret field. The raw cURL paste is never stored or logged. For Cursor, a bare
   `WorkosCursorSessionToken` value is also accepted and sent as that cookie.
4. The session cookie is sent only to that provider's host. The plugin never rotates or writes cookies
   back to your browser, and expired sessions report **Sign-in failed** until you paste a fresh cookie.
   - **Claude web session:** discovers one organization from `GET https://claude.ai/api/organizations`
     (preferring a paid-plan capability) and reads `GET
     https://claude.ai/api/organizations/{orgId}/usage` with the
     `anthropic-client-platform: web_claude_ai` header. Never sums across organizations.
   - **ChatGPT web session:** calls `GET https://chatgpt.com/api/auth/session` to obtain the web
     session token, derives the ChatGPT account id from the token (or `GET
     https://chatgpt.com/backend-api/accounts/check/v4-2023-04-27` as a fallback) and reads `GET
     https://chatgpt.com/backend-api/wham/usage`. The site may answer non-browser clients with a bot
     challenge; that is reported as an error rather than retried around.
   - **Cursor:** calls `GET https://cursor.com/api/usage-summary` with the cookie and maps the supplied
     `totalPercentUsed`, `autoPercentUsed` and `apiPercentUsed` percentages and the billing-cycle end.
5. For any other dashboard (or if these fixed adapters stop matching), the **Generic HTTP/JSON**
   connector does the same job with a pasted cURL or `Cookie` header and a JSON mapping; see the
   connector section above.

### Experimental adapters

- **OpenAI (experimental):** reads the organization Costs and Usage Admin APIs with an Admin API key.
  It requests today's UTC cost bucket, today's completions usage bucket (input tokens, output tokens,
  requests) and yesterday's UTC cost bucket, each as the single provider-supplied result for that
  bucket. A bucket carrying more than one result is omitted rather than summed. Monthly totals are not
  shown because OpenAI does not return one. Admin keys are created in the OpenAI platform organization
  settings with usage/costs read access.
- **Anthropic (experimental):** reads the organization Usage and Cost Analytics API (beta) with an
  Admin API key or a `read:analytics` key and the documented `anthropic-version` and
  `anthropic-beta` headers. With no grouping and no time buckets, each endpoint returns one aggregate
  row for month-to-date: cost (reported in cents; normalized exactly to USD by dividing by 100),
  total tokens and requests. Multiple aggregate rows are refused rather than added.
- **Mistral AI (experimental):** reads `GET https://api.mistral.ai/v1/billing/budget` with the API key
  in `x-api-key` (and bearer) and maps the supplied monthly `api_budget` and `vibe_budget`
  `usage_percentage` values, reset times and limits. A zero or missing budget is omitted; nothing is
  converted from the budget currency.
- **xAI (experimental):** reads
  `GET https://management-api.x.ai/auth/management-keys/validation` with a team-scoped Management API
  key to resolve the team id, then reads
  `GET https://management-api.x.ai/v1/billing/teams/{team_id}/prepaid/balance`. The prepaid `total` is
  reported in USD cents in xAI's inverted ledger (credit additions are negative), so the displayed
  prepaid balance is the negated amount divided by 100. An organization-scoped key without a legacy
  team id is refused with a configuration guidance error instead of calling an unrelated route.
- **Moonshot Kimi (experimental):** reads `GET https://api.moonshot.ai/v1/users/me/balance` (global
  host, USD) and maps `available_balance`, `voucher_balance` and `cash_balance` as remaining values; an
  available balance of zero or less marks the limit reached. Keys are region-specific: a Kimi platform
  key for another region or host is rejected by this endpoint.
- **Vercel AI Gateway (experimental):** reads `GET https://ai-gateway.vercel.sh/v1/credits` and maps
  the credit balance, total credits used, Token Pass remaining credit and the Token Pass 5-hour window
  used/limit (a percentage is derived only for that used/limit pair). Models come from
  `GET /v1/models`; per-token prices are shown as supplied notes.
- **MiniMax M Plan (experimental):** reads
  `GET https://api.minimax.io/backend/account/token_plan/remains_percent` with an M Plan key and maps
  the `general` pool's 5-hour and weekly used percentages, reset times and exhausted status. Windows
  with no limit are omitted.
- **MiniMax pay-as-you-go (experimental):** reads `GET https://api.minimax.io/v1/admin/balance` with a
  MiniMax Admin API key and maps available, cash and voucher amounts in the supplied currency, plus the
  workspace id as read-only inventory. It reflects the pay-as-you-go wallet only; M Plan quotas are the
  separate MiniMax M Plan provider.
- **MartLLM (experimental):** reads `GET https://api.martllm.com/v1/balance` and maps available and
  total balance in USD as remaining values with no derived percentage.
- **OpenRouter (experimental):** reads `GET https://openrouter.ai/api/v1/key` with a normal API key and
  maps UTC day/week/month/all-time spend, the key's remaining cap, free-model daily requests and the
  enforced budget; read-only inventory lists the key label, organization, workspace and budgets the
  response exposes. Models come from `GET https://openrouter.ai/api/v1/models` with prices shown as the
  supplied per-token values.
- **DeepSeek (experimental):** reads `GET https://api.deepseek.com/user/balance` and maps total,
  granted and topped-up balances per supplied currency as `remaining` values with no derived
  percentage; `is_available: false` marks the balance as limit reached. Models come from
  `GET https://api.deepseek.com/models`.
- **Synthetic (experimental):** reads `GET https://api.synthetic.new/v2/quotas` and maps the documented
  `subscription` request counter plus the newer `weeklyTokenLimit`, `rollingFiveHourLimit`,
  `search.hourly`, `freeToolCalls`/`toolCallDiscounts` fields when present; when only `planWeeklyLimit`
  is returned, its remaining percentage is shown as a remaining value. A weekly credit budget or
  percentage is shown as remaining, never converted into a used percentage.
- **Groq (experimental):** reads `GET https://api.groq.com/openai/v1/models` and maps the documented
  rate-limit response headers: requests remaining per day and tokens remaining per minute, with limits
  and reset countdowns parsed from the headers. No spend or balance is shown because the API does not
  expose any; a response without rate-limit headers yields no metrics.
- **Z.AI and Z.AI BigModel China (experimental):** read the coding-plan quota monitor endpoint
  (`/api/monitor/usage/quota/limit`, global `api.z.ai` and China `open.bigmodel.cn`) with the raw API
  key (no `Bearer` prefix, as the endpoint requires). The 5-hour token window, weekly token window and
  monthly tool-call quota map to supplied percentages (or used/limit when a percentage is absent);
  unknown window types are ignored. The monitor endpoint is provider-internal and may change without
  notice.

## Using the widgets

All widgets use Macro Deck's standard appearance properties (background, label, label color, font,
accent color) and expose flows. Their default short-press action is **Refresh AI usage**. Metric
pickers include both the provider's documented metrics and any extra metrics discovered in the latest
fetch, such as per-model limits or extra quota buckets, and keep a saved metric selectable if it is
temporarily not supplied.

The visuals are designed to sit on any Macro Deck theme: text uses theme roles (`primary`, `secondary`,
`muted`), no background is painted unless you set one, content keeps the tile's safe area so it stays
clear of rounded corners, and literal colours are reserved for data states (amber for stale, red for
limit reached or failure). An accent you set paints the ring/bars; without one, rings use the reader's
own accent colour and bars use the default blue.

- **AI Usage Hub · Metric:** choose a connection, a metric and a **Display style**.
  - **Ring** (default) renders a ring gauge with the value and qualifier inside ("30%" / "used",
    "25 USD" / "used of 100 USD", "74.5 USD" / "remaining of 100 USD"), the connection name above the
    metric label and a reset countdown with a refresh icon (or the window/scope when the provider gives
    no reset time) underneath; wide tiles switch to a side-by-side ring and details with a separate
    context line. The ring is built only when the provider supplies a percentage or a used value with a
    limit; balances without a percentage show the value without a ring.
  - **Bar** renders a dashboard-style meter card with the heading, status badge, big value and
    qualifier, a horizontal bar when a percentage exists, and the reset countdown/context with an icon.
    On wide tiles the heading/value sit on the left and the bar/footer on the right; on compact tiles
    they stack.
  - Both styles turn amber from 80% used and red at 100% or when the provider reports the limit
    reached, show a small alert icon on stale/limit-reached/error states, keep a stale value with an
    amber **Stale** marker and "Last updated ...", and replace the number with the failure title (for
    example "Sign-in failed") and detail on a hard error.
- **AI Usage Hub · Overview:** choose a **Layout** and configure up to eight connection + metric
  items.
  - **Rows** (default) shows each item as a compact row with the metric label, connection, reset
    countdown and window/scope, the value and a slim bar when a percentage exists; rows share the tile
    height evenly, tighten their typography for long lists and show an alert icon when stale,
    exhausted or failed. **Show selected total (Rows layout)** adds a chart-icon row labelled "Selected
    total (computed)" with "Computed sum of N selected rows" only when at least two rows are selected
    and every selected row is a fresh supplied amount (not percent-only) with the same unit, currency,
    window, scope and direction. Rows that are stale, failed or missing hide the total.
  - **Rings** shows the same items as compact ring gauges: one item fills the tile, two sit side by
    side, three or four use a two-column grid, five or six a three-column grid and seven or eight a
    four-column grid. Each cell shows its value and qualifier inside the ring (or without a ring when
    no percentage exists), the metric label, an alert icon on stale/exhausted/error states and a reset
    countdown/context line. Long labels stay single-line; errors replace the number and stale cells
    keep the amber **Stale** marker with "Last updated ...".
  - **Graph** combines every selected item in **one shared chart** with a 0–100% usage scale on the
    y-axis (labels at 100%, 75%, 50%, 25% and 0% with horizontal gridlines) and window progress from
    **Start** to **Reset** on the x-axis (0 = window start, 1 = reset), so 5-hour, daily, weekly and
    monthly limits compare directly. Each series has its own colour from an eight-colour palette on
    its solid history path and matching legend dot; the legend row lists current value, reset
    countdown/context and projection. History points are the plugin's recorded used percentages mapped
    to the documented window. For used-direction metrics with a documented window (hourly, 5-hour,
    daily, weekly or monthly) and a future reset time, a **dashed** segment marks the linear
    projection to reset and the legend adds "Projected X% at reset" (amber from 80%, red at 100% or
    above). Remaining-direction metrics are never turned into a percentage: they get no line and no
    projection, and their legend row shows the supplied remaining value with reset/context. Stale
    data plots its last fetch at its fetch time, hides projections and marks the series **Stale**;
    hard errors replace that series with the failure title and detail. Metrics without a usage
    percentage show "No usage percentage to chart"; metrics without a documented window show "No
    reset window to graph" and no line; fewer than two history points show "Collecting history…".
    The axes and gridlines are hidden while a placeholder is shown.

Picker samples and previews are static and read nothing live.

## Hub page and actions

The integration page **AI Usage Hub** lists every connection and shows its status, meters, provider
status (from a built-in verified Statuspage feed for OpenAI, Anthropic, Mistral AI, Groq, Vercel AI
Gateway and GitHub, or a configured generic status feed; "Unknown" otherwise), models, quick links, read-only
connection details (whatever the provider reports, never secrets) and recorded history. **Show AI
usage hub** opens a live summary dialog of the
same data with quick-link buttons; **Export recorded history** opens a window with the JSON as
selectable text; **Open quick links** opens the link buttons for one connection.

| Action | What it does |
| --- | --- |
| **Refresh AI usage** | Default short-press action. Refreshes all connections or one chosen connection; coalesces with an in-flight fetch and throttles repeated presses. |
| **Export recorded history** | Opens the history export window for one connection or all connections. |
| **Open quick links** | Opens the quick links window for a connection: console, usage dashboard, API-key page, status page and custom URLs. |
| **Show AI usage hub** | Opens the hub page as a modal from a button. |

There are no actions that send prompts, run inference or modify provider accounts.

## Variables

Every configured connection declares ready-to-use Macro Deck variables, so you do not need to bind a
catalog entry first: pick them in the variable picker of any Macro Deck widget, or reference them in
templates as `{{ vars.<name> }}`.

For a connection named "My Go" the names follow:

- `ai_usage_my_go_rolling` - numeric value in provider units (percent for percent-only meters), with the
  `%` unit and percentage semantic kind when the provider reports a percentage. For remaining-percent
  metrics (Gemini CLI, Antigravity, Copilot percent fallback) the number is the supplied remaining
  percent, never a used percent.
- `ai_usage_my_go_rolling_text` - the formatted value text, for example `30% used`.
- `ai_usage_my_go_rolling_reset` - time until the provider-supplied reset time, for example `2h 15m`
  (refreshed every minute while connected; unavailable when the provider gave no reset time).
- `ai_usage_my_go_status` - connection state text (OK, Stale with timestamp, Error with reason, or not
  fetched yet).

Names are lower-case ASCII with underscores, made unique across same-named connections with a `_2`,
`_3` suffix, and grouped under their connection in the variable picker. The declarations adapt to the
configured connections; at most 256 eager variables are declared (25 connections with the three
OpenCode Go meters fit comfortably). Variables are readable by their stable kebab-case definition ids
(`ai-usage-<connectionGuid>-<metricSlug>` with `-text`/`-reset` suffixes); the catalog keeps its stable
resource ids below.

The **AI Usage** variable catalog additionally reaches metrics that only appear in a live response, one
container per connection:

- `<connectionGuid>/<metricId>` - numeric value in provider units (percent for percent-only meters),
  declared with its unit and the percentage semantic kind when applicable.
- `<connectionGuid>/<metricId>/text` - the formatted value text.
- `<connectionGuid>/<metricId>/reset` - time until the supplied reset time, for example `2h 15m`.
- `<connectionGuid>/status` - connection state text.

A metric reads **Unavailable** while the connection is in error, waiting for its first fetch or showing
stale data (stale values are only shown on widgets with an explicit stale marker). The status variable
always carries the state text. When a fresh snapshot arrives the plugin asks Macro Deck to read the
declared variables on its next poll instead of waiting for their refresh interval.

## Events

| Event | Fires when |
| --- | --- |
| Usage threshold crossed | A supplied metric value crosses a user-defined threshold after an optional dwell, with optional hysteresis. |
| Quota or limit reached | The provider reports a metric's limit as reached. |
| Limit window reset | The provider moves a metric's reset time to a later window. |
| Credit or key expiry approaching | A supplied expiry time enters the configured number of days. |
| Authentication or entitlement failure | A connection is in error with HTTP 401/403 (invalid credential or not covered). |
| Data is stale | A connection's last successful fetch is older than the configured minutes. |
| Provider status changed | An official status feed reports an incident or change. |

Every event can publish to Macro Deck and optionally show a notification while active.

## Issues and diagnosis

A failing connection appears in Macro Deck's issue list with a **Retry now** button. Failures are
diagnosed as authentication, entitlement, endpoint changed (404/410/redirect), network, rate limited
(with `Retry-After` respected), provider error, rejected request, unexpected response or configuration
problem. A transient failure on data that was previously fetched is a warning-level stale issue.

## Privacy and security

See [PRIVACY.md](PRIVACY.md). In short: the plugin talks only to the provider endpoints you configure,
has no backend and no telemetry, keeps API keys and pasted session cookies only in Macro Deck's
encrypted config secret fields, reads local CLI sign-in files read-only without copying or rewriting
them, never logs secrets or response bodies, never follows redirects, caps response size and time, and
persists only extracted values and bounded history through Macro Deck's integration storage. Local CLI
sign-ins and browser session cookies are opt-in, confirmed on the setup step, used only for the
provider's own read-only usage endpoint, and explained with their legitimate purpose under Creator
Guidelines §8 in [PRIVACY.md](PRIVACY.md#why-existing-sign-ins-are-used-legitimate-purpose).

## Requirements

- Macro Deck 3 (3.0.0 or newer).
- .NET 10 runtime (supplied by Macro Deck).
- No browser extension is needed. API-key and generic connections need no separate software. The
  experimental local sign-in providers additionally require the matching CLI (Claude Code, Codex,
  Gemini CLI, Antigravity CLI or GitHub CLI `gh`) installed and signed in on the same computer; the
  Antigravity and Copilot providers run that CLI's read-only token/usage command. Session-cookie
  providers only need a cookie you paste from your browser.

## Verification before publishing

Every provider is checked before release with unit/contract tests and an all-provider harness that
runs each adapter through the real plugin pipeline against recorded fixtures — no accounts or network
needed. The per-provider matrix (endpoint, contract source, tests and live-check status) and the policy
for testing providers without an account live in [VERIFICATION.md](VERIFICATION.md). Only OpenCode Go
(live-tested) and Generic HTTP/JSON (tested against a local mock server) are presented as tested;
everything else is labelled experimental.

## Building and testing

```powershell
dotnet build ItaiMarom.AiUsagePlugin.slnx -c Release -warnaserror
dotnet test ItaiMarom.AiUsagePlugin.slnx -c Release
macrodeck-plugin test --project src/ItaiMarom.AiUsagePlugin --required-only
```

Package and validate before a release:

```powershell
macrodeck-plugin build --source src/ItaiMarom.AiUsagePlugin --output ./artifacts
macrodeck-plugin inspect --artifact ./artifacts/com.itaimarom.ai-usage-hub-1.12.0.macroDeckPlugin
macrodeck-plugin validate --level publication --artifact ./artifacts/com.itaimarom.ai-usage-hub-1.12.0.macroDeckPlugin
```

The CLI is pinned to 3.0.5, the same version as the Macro Deck packages in `Directory.Packages.props`.

### Run against the real Macro Deck app

```powershell
macrodeck-plugin run --project src/ItaiMarom.AiUsagePlugin
```

Approve the pairing prompt in Macro Deck once (the enrollment token is never committed). The plugin then
appears under Integrations as **AI Usage Hub**, ready for connections, widgets and events. The launch
profile in `src/ItaiMarom.AiUsagePlugin/Properties/launchSettings.json` starts the plugin in
self-registering development mode against `http://127.0.0.1:8193` with its state in
`.macrodeck-dev-state` (ignored by git).

## License

Apache-2.0. See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES).
