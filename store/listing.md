# Store listing copy

Ready to paste into the Creator Portal.

## Name

AI Usage Hub

## Short description

Track quotas, credits and rate limits from 17 providers on your Macro Deck with two widgets and five layouts: ring, bar, rows, rings and a usage graph with projection.

## Long description

Put your AI limits on your deck. AI Usage Hub tracks quota, credit and rate-limit usage from 17 AI
providers (22 API-key and CLI methods) in one Macro Deck 3 plugin, as deck widgets, variables,
automation events and a hub page with recorded history.

**Two widgets, five layouts**

Both names start with **AI Usage Hub ·** in the picker, with a short description and a sample preview
on the integration page:

- **AI Usage Hub · Metric** - one connection and metric as either a **Ring** (a thin ring gauge with
  the value and qualifier inside, reset countdown and alert marker, switching to a side-by-side layout
  on wide tiles) or a **Bar** (a dashboard meter card with heading, big value, slim bar and reset
  countdown). Choose Ring or Bar in the widget settings.
- **AI Usage Hub · Overview** - up to eight connection and metric items in one tile, as **Rows**
  (compact rows with slim bars, reset countdowns, alert icons, rows that share the tile height and an
  optional computed total), **Rings** (one to eight compact ring gauges with values, qualifiers,
  labels and countdowns) or **Graph** (one combined chart of recorded usage over time for any mix of
  5-hour, daily, weekly and monthly limits across providers, with a 0-100% usage scale, a real
  date/time axis spanning the current window from start to reset, gridlines, each series in its own
  colour and a dashed linear projection from now to that metric's reset). Choose Rows, Rings or Graph
  in the widget settings.

Rings and bars are drawn only when the provider supplies a percentage or a used value with a limit.
Numbers that are not supplied show "Not supplied" instead of zero.

**A graph that tells you what is an estimate**

The Graph layout combines up to eight metrics in one shared chart with a 0-100% usage scale,
horizontal gridlines at 25% steps and a real date/time axis spanning each metric's current reset
window from start to reset (local clock times for spans under a day, dates for longer spans; a single
rolling limit shows its 5-hour window, a weekly limit its current week and a monthly limit its current
month). Only history inside the current window is plotted. Each series has its own colour on the line,
legend dot and legend row. For used-direction metrics with a supplied percentage, a future reset time and a
documented window, a **dashed** segment runs from now to that metric's reset and the legend labels it
"Projected X% at reset" (amber from 80%, red at 100% or above). It is an estimate computed locally
from the supplied percentage and window length, never provider data, never stored, hidden on stale
or failed data, and never shown for remaining-direction metrics. Remaining metrics stay in the legend
with their supplied remaining value, reset and context; they are never turned into a chart percentage
and get no usage line or projection.

**Only what the provider actually reports**

- The only projection is the labelled dashed Graph line, computed locally from the supplied percentage
  and documented window length; no other estimates, burn rate, pace, runway, currency conversion or
  plan allowances are shown.
- Countdowns are clock differences to the provider's reset time.
- Amber from 80% used; red at 100% or when the provider reports the limit reached.
- A transient failure keeps the last successful values only with a clear **Stale** marker and their
  timestamp. A hard error never shows an old number.
- The Overview total row appears only in the Rows layout, and only when fresh amounts share unit,
  currency, window, scope and direction. Percentages are never added or averaged, and provider buckets
  are never summed into a total the provider did not return.

**Providers and methods**

- **OpenCode Go** (live-tested): API key. **Generic HTTP/JSON** connector (tested against a local
  mock server): custom headers or query parameters, a pasted cURL helper, JSON-path mapping,
  preview, optional model list and status feed, HTTPS only unless you explicitly allow HTTP for a
  local endpoint. Cookie auth and `Cookie` header names are rejected.
- **15 experimental providers with 20 methods**, clearly labelled "(experimental)" in the picker
  and listing until verified. Provider matrix (API key and/or local CLI method):
  - **Claude (Anthropic):** Anthropic API key; Claude Code CLI usage (Claude Pro/Max, no API key)
  - **OpenAI:** OpenAI Admin API key; Codex CLI usage (ChatGPT Plus/Pro/Business, no API key)
  - **Google Gemini:** Antigravity CLI (no API key)
  - **xAI / Grok:** xAI Team Management API key; Grok CLI usage (Grok plan, no API key)
  - **Mistral AI:** API key
  - **Moonshot Kimi:** API key
  - **Vercel AI Gateway:** API key
  - **MiniMax:** M Plan key; pay-as-you-go Admin API key
  - **MartLLM:** API key
  - **OpenRouter:** API key
  - **DeepSeek:** API key
  - **Synthetic:** API key
  - **Groq:** API key
  - **Z.AI / BigModel:** API key for Z.AI international or BigModel China
  - **Cursor:** Team Admin API key
- Setup picks the provider first, then the method: API key or a local CLI usage cache/command already
  on your computer. Single-method providers skip the second step. Local CLI usage providers are
  opt-in and require confirming a consent checkbox that states what is read and why; nothing is read
  before you confirm, and no OAuth tokens are read or refreshed. Browser session cookies are never
  requested.
- Experimental providers and methods ask you to report results: tell us on the Macro Deck Discord if
  it works, or open a GitHub issue if it does not. Setup explains what to include in the issue and
  where the newest Macro Deck log file lives on Windows, macOS and Linux so you can attach it. Failed
  fetches are logged locally with the provider, failure category and safe detail, never credentials.

**Variables, events and the hub**

- Eager variables for every configured connection and documented metric, plus a browsable variable
  catalog for live-only metrics.
- Events for usage thresholds, quota reached, limit reset, approaching credit or key expiry,
  authentication failure, stale data and provider status changes.
- Actions: refresh usage, export recorded history, open quick links and show the hub.
- The hub page shows connection status, usage, provider status, model inventory, quick links,
  connection details (whatever the provider reports, never secrets) and recorded history. **Show AI
  usage hub** opens a live summary dialog with quick-link buttons; **Export recorded history** opens
  the JSON as selectable text.

**Requirements**

- Macro Deck 3.0 or newer.
- No third-party runtime, helper process or account login beyond the providers you choose to connect.
- Local CLI usage providers need the matching provider CLI installed and signed in on the computer
  running Macro Deck. Cursor needs a Team API key with usage read access created in the Cursor
  dashboard.

**Network and privacy**

The plugin connects only to the provider hosts you configure and, for local CLI usage providers, runs
the provider's own read-only usage command or reads its local usage cache without modifying it.
API keys are stored in Macro Deck's secret store. Local CLI usage providers exist because some
consumer plans expose usage only through the provider's own CLI cache or command; you opt in per
connection and confirm the consent step. They never read or refresh OAuth tokens, never call private
endpoints directly with CLI credentials, never write credential files, never log credentials, CLI
output or response bodies, never request or read browser session cookies, send nothing to the
publisher or any other party, never make inference requests, never read conversation logs or browser
cookie databases, and send no telemetry.

## Screenshots

`01-hero.png`, `02-widgets.png`, `03-board-gauges.png`, `04-graph.png`, `05-names.png` in the `store/`
folder, in that order. Each one is 1920x1080 and under the 1 MB upload limit. Captures are from Macro
Deck 3.1.2 with version 1.11.0 installed on the publisher's OpenCode Go connection.

## Tags

ai usage, quota, token usage, api usage, opencode, openai, anthropic, claude, gemini, cursor,
deepseek, groq, mistral, openrouter, rate limit, credits, dashboard, monitoring, macro deck

## Links

- Repository: https://github.com/dominic25/ItaiMarom.AiUsagePlugin
- Support: https://github.com/dominic25/ItaiMarom.AiUsagePlugin/issues
- Store: https://macro-deck.app/store/com.itaimarom.ai-usage-hub
