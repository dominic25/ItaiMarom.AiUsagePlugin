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
- **Claude Code CLI usage (experimental, no API key):** the plugin makes no Anthropic network request
  itself. It reads only the `cachedUsageUtilization` key from Claude Code's own config file
  (`~/.claude.json`, or `$CLAUDE_CONFIG_DIR/.claude.json` when that variable is set) and, when that
  snapshot is older than 5 minutes, runs Claude Code's own read-only
  `claude -p /usage --no-session-persistence --output-format json` command to refresh that cache. The
  Claude Code CLI then contacts Anthropic using the sign-in it already holds. The plugin never reads
  or refreshes Claude Code's OAuth tokens or credential files.
- **Codex CLI usage (experimental, no API key):** the plugin makes no OpenAI network request itself.
  It starts the locally installed `codex app-server` (stdio JSONL, neutral temporary working
  directory, 30 s timeout) and sends only the documented read-only `initialize`, `initialized` and
  `account/rateLimits/read` JSON-RPC messages. The Codex CLI then contacts OpenAI using the sign-in
  it already holds. The plugin never reads `~/.codex/auth.json`, OAuth tokens or other Codex
  credential files and never logs app-server output.
- **Grok CLI usage (experimental, no API key):** the plugin makes no Grok/xAI network request itself.
  It checks `grok --version` and requires Grok Build CLI 2.x, then runs the CLI's documented
  read-only `grok usage --json` command (closed stdin, neutral temporary working directory, 30 s
  timeout). The Grok CLI then contacts its own service using the sign-in it already holds. The
  plugin never reads Grok tokens or credential files, never calls a Grok/xAI endpoint itself and
  never logs CLI output.
- **Antigravity CLI (experimental, no API key):** the plugin makes no network request itself. It runs
  the locally installed `agy --print /usage --print-timeout 20s --output-format json` (or
  `agy usage --json`) command with `AGY_CLI_DISABLE_AUTO_UPDATE=true`; the Antigravity CLI then contacts
  its own provider using the sign-in it already holds. The plugin never reads or writes Antigravity
  credentials.
- **Cursor (experimental, API key):** `https://api.cursor.com/teams/spend`, with the Cursor Team API
  key you enter in the encrypted secret field (Basic auth).
- **Status feeds (optional):** the Statuspage-compatible URL you entered for the generic connector, or
  the built-in verified Statuspage JSON feeds for OpenAI (`status.openai.com`), Anthropic
  (`status.anthropic.com`), Mistral AI (`status.mistral.ai`), Groq (`groqstatus.com`) and Vercel
  (`www.vercel-status.com`).
- **Quick links:** opened in your browser only when you press a link or run the quick-link action.

Requests carry a `User-Agent: AI-Usage-Hub/1.13` header. The plugin never makes inference requests and
never follows HTTP redirects with credentials attached. Every built-in provider key is read from the
same encrypted `apiKey` secret field; the OpenAI, Anthropic and MiniMax pay-as-you-go providers expect
their Admin API keys in that field, and xAI expects a team-scoped Management API key rather than an
inference key. The Cursor provider expects a Team API key in that field. For the local CLI usage
providers (Claude Code CLI usage, Codex CLI usage, Grok CLI usage, Antigravity CLI) it is unused. Those providers
read only the CLI-owned usage cache named above or use the CLI's own read-only usage command or
interface, and never read OAuth tokens, credential files, conversation logs, prompts, history files
or browser cookie databases.
Browser session cookies are never requested, read or transmitted.

## Why CLI usage caches/commands are used (legitimate purpose)

Macro Deck's Creator Guidelines (§8) allow credentials, tokens or other sensitive information to be
collected only for a **legitimate and clearly communicated purpose**, and ask plugins to request only
the access they actually need. This plugin's stated purpose is to show your own AI usage and quota on
your Macro Deck. For several consumer subscription plans there is no official public usage API, and
the plan quota is exposed only by the provider's own CLI (its usage cache or its read-only usage
command):

- **Local CLI usage providers** (Claude Code CLI usage, Codex CLI usage, Grok CLI usage and
  Antigravity CLI): the provider's own CLI is installed and signed in on your computer. The plugin
  reads only Claude Code's own usage cache key (`cachedUsageUtilization`), uses Codex CLI's own
  documented read-only `account/rateLimits/read` app-server interface, or runs the CLI's own
  read-only usage command (`grok usage --json`; `agy ...`) with fixed arguments. It never reads or
  refreshes OAuth tokens or credential files, never calls a private provider endpoint directly with
  CLI credentials, never writes, modifies, rotates or deletes credential files, never copies tokens
  into its own configuration, never reads conversation logs, prompts or history files, and never
  logs credential contents or process output.

**Opt-in and user control:** nothing local is read and no CLI is run until you add a specific local
CLI connection for that provider and confirm the explicit consent checkbox on its setup step, which
states what will be read and why. Removing the connection stops all use immediately; signing out of
the CLI revokes the provider-side access as usual. Browser session cookies are never requested or
read.

**Data minimisation and no onward sharing:** the plugin has no backend, no telemetry and no analytics.
Usage data read from the local CLI cache or process is used only to display your usage in Macro Deck;
it is never sent to the plugin author or any other party. Setup instructions and provider descriptions
name the exact source and command, and the plugin's source code is public.

## Logs

The plugin writes to Macro Deck's own local host log file
(`%APPDATA%\MacroDeck\logs\host-YYYYMMDD.log` on Windows,
`~/Library/Application Support/MacroDeck/logs/host-YYYYMMDD.log` on macOS and
`~/.local/share/MacroDeck/logs/host-YYYYMMDD.log` on Linux). When a usage fetch fails it logs one warning
per failure episode (and again if the failure category changes) with the connection id, connection
name, provider id, whether the provider is experimental, the failure category, the short safe failure
detail already shown in Macro Deck, and the consecutive failure count; a later success logs one
information line. It does not log credentials, OAuth tokens, CLI command output, request headers, query
strings, response bodies, usage cache contents or file contents. Nothing is uploaded automatically:
the log file stays on your computer and is only shared if you choose to attach it to a GitHub issue.
The Graph layout's end-of-period projection is computed locally from the supplied percentage and
documented window length and is never sent anywhere.

## Credentials

- API keys, tokens, basic-auth passwords and API-key style credentials extracted from a pasted cURL
  command are stored only in Macro Deck's encrypted configuration secret fields (`apiKey` for the
  built-in key-based providers; `secret`, `extraSecretHeaders` and `extraQueryParams` for the generic
  connector). Cookie headers and flags are never stored or sent, and `Cookie` is rejected as an
  authentication header name.
- Credentials are read into memory only for the duration of a request. They are never written to logs,
  widget data, variables, history, events or issues.
- Local CLI usage providers store no credential in Macro Deck and do not read OAuth tokens or
  credential files. The Claude Code CLI usage provider reads only `cachedUsageUtilization` from
  Claude Code's `.claude.json` and, when stale, runs `claude -p /usage --no-session-persistence
  --output-format json` with closed standard input, a 60 s timeout and a fresh private empty working
  directory created for the run. The Codex CLI usage provider runs `codex app-server` and exchanges
  only `initialize`, `initialized` and `account/rateLimits/read` over stdio with a 30 s timeout in the
  same kind of private working directory. The Grok CLI usage provider checks `grok --version` and
  runs `grok usage --json` with closed standard input, a 30 s timeout and a fresh private empty
  working directory per command. Those private directories are removed after each run; no CLI starts
  in the shared temp folder. The Antigravity CLI provider runs the user's `agy`
  executable with fixed read-only usage arguments. All run without a shell and never log command
  output. Each provider CLI performs any authenticated request using the sign-in it already holds.
- The raw text of a pasted cURL command is parsed in memory during setup and never stored or logged.
  Cookie headers, cookie flags and auth header names are rejected or ignored; only API-key style
  credentials are kept, in the encrypted generic connector secret fields.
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

- Raw provider responses, raw usage cache contents and CLI command output.
- Request headers, cookies, OAuth tokens or credentials in logs, errors or issues.
- Local CLI credentials: the plugin never reads them from where the CLI keeps them, never copies them
  into Macro Deck configuration, history or variables, and never writes them back.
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
