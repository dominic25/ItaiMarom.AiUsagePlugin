# Privacy

AI Usage Hub runs entirely on your machine inside Macro Deck. There is no backend, no analytics, no
telemetry and no crash reporting.

## What leaves your machine

The plugin sends HTTP requests only to endpoints you configure or that belong to the provider of a
connection you added:

- **OpenCode Go:** `https://opencode.ai/inference/go/v1/usage` and
  `https://opencode.ai/inference/go/v1/models`, with your key in the `Authorization` header.
- **Generic HTTP/JSON:** the URL you entered in the connection's setup flow, with the authentication you
  selected.
- **OpenAI (experimental):** `https://api.openai.com/v1/organization/costs` and
  `https://api.openai.com/v1/organization/usage/completions` with an organization Admin API key.
- **Anthropic (experimental):** `https://api.anthropic.com/v1/organizations/analytics/cost` and
  `https://api.anthropic.com/v1/organizations/analytics/usage`.
- **Mistral AI (experimental):** `https://api.mistral.ai/v1/billing/budget`.
- **xAI (experimental):** `https://management-api.x.ai/auth/management-keys/validation` and
  `https://management-api.x.ai/v1/billing/teams/{team_id}/prepaid/balance` with a team-scoped
  Management API key.
- **Moonshot Kimi (experimental):** `https://api.moonshot.ai/v1/users/me/balance`.
- **Vercel AI Gateway (experimental):** `https://ai-gateway.vercel.sh/v1/credits` and
  `https://ai-gateway.vercel.sh/v1/models`.
- **MiniMax M Plan (experimental):** `https://api.minimax.io/backend/account/token_plan/remains_percent`.
- **MiniMax pay-as-you-go (experimental):** `https://api.minimax.io/v1/admin/balance`.
- **MartLLM (experimental):** `https://api.martllm.com/v1/balance`.
- **OpenRouter (experimental):** `https://openrouter.ai/api/v1/key` and
  `https://openrouter.ai/api/v1/models`.
- **DeepSeek (experimental):** `https://api.deepseek.com/user/balance` and
  `https://api.deepseek.com/models`.
- **Synthetic (experimental):** `https://api.synthetic.new/v2/quotas`.
- **Groq (experimental):** `https://api.groq.com/openai/v1/models`.
- **Z.AI (experimental):** `https://api.z.ai/api/monitor/usage/quota/limit`.
- **Z.AI BigModel China (experimental):** `https://open.bigmodel.cn/api/monitor/usage/quota/limit`.
- **Claude Code sign-in (experimental, no API key):** `https://api.anthropic.com/api/oauth/usage`, with
  the OAuth access token Claude Code already stores in `~/.claude/.credentials.json` (or
  `$CLAUDE_CONFIG_DIR/.credentials.json`), or the read-only macOS Keychain item `Claude Code-credentials`
  when `CLAUDE_CONFIG_DIR` is not set.
  When that access token is expired or empty, the plugin refreshes it in memory via
  `https://platform.claude.com/v1/oauth/token` using Claude Code's public OAuth client id and the stored
  refresh token; the refreshed token stays in memory and the credential file is never rewritten.
- **Codex sign-in (experimental, no API key):** `https://chatgpt.com/backend-api/wham/usage`, with the
  OAuth access token and account id the Codex CLI stores in `~/.codex/auth.json` (or
  `$CODEX_HOME/auth.json`).
- **Gemini CLI sign-in (experimental, no API key):** `https://oauth2.googleapis.com/token` (only when
  the stored access token has expired; the refreshed token is kept in memory), then
  `https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist` and
  `https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuota`, with the Google OAuth credentials
  the Gemini CLI stores in `~/.gemini/oauth_creds.json` (or `$GEMINI_CONFIG_DIR/oauth_creds.json`).
- **Antigravity CLI (experimental, no API key):** the plugin makes no network request itself. It runs
  the locally installed `agy --print /usage --print-timeout 20s --output-format json` (or
  `agy usage --json`) command with `AGY_CLI_DISABLE_AUTO_UPDATE=true`; the Antigravity CLI then contacts
  its own provider using the sign-in it already holds.
- **Claude web session (experimental, no API key):** `https://claude.ai/api/organizations` and
  `https://claude.ai/api/organizations/{organizationId}/usage`, with the claude.ai session cookie you
  paste into the encrypted secret field.
- **ChatGPT web session (experimental, no API key):** `https://chatgpt.com/api/auth/session`,
  `https://chatgpt.com/backend-api/wham/usage` and, when the session token carries no account claim,
  `https://chatgpt.com/backend-api/accounts/check/v4-2023-04-27`, with the chatgpt.com session cookie
  you paste into the encrypted secret field.
- **GitHub Copilot (experimental, no AI API key):** the plugin runs the locally installed
  `gh auth token --hostname github.com` command (or uses `GH_TOKEN` / `GITHUB_TOKEN` from the
  environment when set) and sends `GET https://api.github.com/copilot_internal/user` with that token.
  The token is held in memory only for the request.
- **Cursor (experimental, no API key):** `https://cursor.com/api/usage-summary`, with the cursor.com
  `WorkosCursorSessionToken` cookie you paste into the encrypted secret field.
- **Status feeds (optional):** the Statuspage-compatible URL you entered for the generic connector, or
  the built-in verified Statuspage JSON feeds for OpenAI (`status.openai.com`), Anthropic
  (`status.anthropic.com`), Mistral AI (`status.mistral.ai`), Groq (`groqstatus.com`), Vercel
  (`www.vercel-status.com`) and GitHub (`www.githubstatus.com`).
- **Quick links:** opened in your browser only when you press a link or run the quick-link action.

Requests carry a `User-Agent: AI-Usage-Hub/1.12` header. The plugin never makes inference requests and
never follows HTTP redirects with credentials attached. Every built-in adapter key is read from the
same encrypted `apiKey` secret field; the OpenAI, Anthropic and MiniMax pay-as-you-go adapters expect
their Admin API keys in that field, and xAI expects a team-scoped Management API key rather than an
inference key. For the browser-session providers (Claude web session, ChatGPT web session, Cursor) that
same encrypted `apiKey` field holds the cookie you pasted; for the local CLI sign-in providers (Claude
Code, Codex, Gemini CLI, Antigravity, GitHub Copilot) it is unused. The local CLI sign-in providers read
only the CLI-owned credential/state files named above (or run the CLI's read-only usage/token command)
and never read conversation logs, prompts, history files or browser cookie databases.

## Why existing sign-ins are used (legitimate purpose)

Macro Deck's Creator Guidelines (§8) allow credentials, tokens or other sensitive information to be
collected only for a **legitimate and clearly communicated purpose**, and ask plugins to request only the
access they actually need. This plugin's stated purpose is to show your own AI usage and quota on your
Macro Deck. For several consumer subscription plans there is no official public usage API, and the plan
quota is only visible through the sign-in that the provider's own app already holds:

- **Local CLI sign-ins** (Claude Code, Codex, Gemini CLI, GitHub CLI for Copilot): the provider's own CLI
  is signed in on your computer. The plugin reads only the minimum fields needed to call the provider's
  own read-only usage endpoint (and, where that flow requires it, refreshes an expired access token in
  memory directly with the provider). It never writes, modifies, rotates or deletes credential files,
  never copies tokens into its own configuration, never reads conversation logs, prompts or history
  files, and never logs credential contents or process output.
- **Browser session sign-ins** (Claude web, ChatGPT web, Cursor): the provider has no API key for plan
  usage, so the plugin calls the same read-only usage endpoint your signed-in dashboard calls, using a
  session cookie you choose to paste. The cookie is kept only in Macro Deck's encrypted secret field,
  sent only to that provider's fixed host, never logged, never written back to your browser, and a raw
  cURL paste is parsed in memory and discarded.

**Opt-in and user control:** no credential or cookie is read until you add a specific connection for
that provider and confirm the explicit consent checkbox on its setup step, which states what will be
read and why. Removing the connection stops all use immediately; signing out of the CLI or letting the
browser session expire revokes the provider-side access as usual.

**Data minimisation and no onward sharing:** the plugin has no backend, no telemetry and no analytics.
Credential material is held in memory only for the duration of a read-only request to the provider it
belongs to; it is never sent to the plugin author or any other party. Setup instructions and provider
descriptions name the exact source and endpoint, and the plugin's source code is public.

## Logs

The plugin writes to Macro Deck's own local host log file
(`%APPDATA%\MacroDeck\logs\host-YYYYMMDD.log` on Windows,
`~/Library/Application Support/MacroDeck/logs/host-YYYYMMDD.log` on macOS and
`~/.local/share/MacroDeck/logs/host-YYYYMMDD.log` on Linux). When a usage fetch fails it logs one warning
per failure episode (and again if the failure category changes) with the connection id, connection
name, provider id, whether the adapter is experimental, the failure category, the short safe failure
detail already shown in Macro Deck, and the consecutive failure count; a later success logs one
information line. It does not log credentials, request headers, query strings, response bodies or file
contents. Nothing is uploaded automatically: the log file stays on your computer and is only shared if
you choose to attach it to a GitHub issue. The Graph layout's end-of-period projection is computed
locally from the supplied percentage and documented window length and is never sent anywhere.

## Credentials

- API keys, tokens, cookies, basic-auth passwords and credentials extracted from a pasted cURL command
  are stored only in Macro Deck's encrypted configuration secret fields (`apiKey` for the built-in
  key-based providers and the pasted session cookie of the browser-session providers; `secret`,
  `extraSecretHeaders` and `extraQueryParams` for the generic connector).
- Credentials are read into memory only for the duration of a request. They are never written to logs,
  widget data, variables, history, events or issues.
- Local CLI sign-in credentials (Claude Code credential file or Keychain item, Codex auth file, Gemini
  CLI OAuth credentials, GitHub CLI token or `GH_TOKEN`/`GITHUB_TOKEN`) are read in memory only for the
  duration of a fetch. The plugin never copies them into its configuration, never writes, refreshes or
  rotates the CLI's credential files, and never logs them. Refreshed Claude Code or Gemini CLI access
  tokens are cached in memory only, for at most their stated lifetime, and are discarded when the
  plugin stops; the credential files on disk are left unchanged. The Antigravity provider runs the
  user's `agy` executable with fixed read-only usage arguments and does not read or write its
  credentials. The Copilot provider runs `gh auth token --hostname github.com` (or uses the environment
  token) with a fixed argument list and never logs the command output.
- The raw text of a pasted cURL command is parsed in memory during setup and never stored or logged.
  For the browser-session providers only the normalized Cookie header value is kept, in the encrypted
  `apiKey` field.
- Plain configuration fields (URL, method, header names, mapping JSON, request body, extra plain
  headers, quick links, status feed URL) are visible to anyone who can read Macro Deck's configuration.
  Do not put secrets in the request body, plain headers or URL; the setup flow rejects credential
  headers and URL credentials.

## What is stored locally

- **Configuration** (through Macro Deck): provider group id, provider id, connection name, refresh
  interval, plain request and mapping settings, quick links, status feed URL and the encrypted secrets
  above.
- **Integration storage** (through Macro Deck's integration storage only): for each connection, a
  bounded history of extracted values with fetch timestamps (up to 120 samples per metric and 600 per
  connection). Entries contain only the metric id, label, unit, supplied value/limit/percentage and
  whether the provider reported the limit as reached. Raw responses are never stored.

## What is never stored or shown

- Raw provider responses.
- Request headers, cookies or credentials in logs, errors or issues.
- Local CLI credential contents: they are read only from where the CLI keeps them, never copied into
  Macro Deck configuration, history or variables, and never written back.
- Inferred, estimated or interpolated values, with one exception: the Graph layout shows a locally
  computed linear end-of-period **projection** ("Projected X% at reset") derived from the supplied used
  percentage and documented window length. It is displayed only as an estimate, is never stored in
  configuration, history, variables or events, is never shown for remaining-direction metrics and is
  hidden when data is stale or failed. Missing metrics are shown as "Not supplied"; stale values are
  shown only with an explicit stale marker and timestamp; hard errors show the error state instead of an
  old number.

## Removing your data

Removing a connection in Macro Deck's integration settings deletes its stored history key and stops
all polling for it. Removing the plugin from Macro Deck removes its configuration; Macro Deck clears
plugin storage according to its own uninstall behaviour. No data exists anywhere else.
