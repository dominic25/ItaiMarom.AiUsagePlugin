# Handoff: AI Usage Hub (Macro Deck 3 plugin)

Last updated: 2026-12-28

## Current state

- Version **1.3.0** is implemented under `src/ItaiMarom.AiUsagePlugin` with unit and harness tests under
  `tests/ItaiMarom.AiUsagePlugin.Tests`, plus README, PRIVACY, AGENTS, NOTICE and CI/release workflows.
- Identity: package id `com.itaimarom.ai-usage-hub`, display name **AI Usage Hub**, publisher
  `ItaiMarom`, license Apache-2.0, repository `https://github.com/dominic25/ItaiMarom.AiUsagePlugin`.
- Verified: `dotnet build -c Release -warnaserror`, `dotnet test -c Release` (240 tests),
  `macrodeck-plugin test --project src/ItaiMarom.AiUsagePlugin --required-only` (passes; full project
  suite also passes), `macrodeck-plugin build`, `inspect` and `validate --level publication` (0 errors,
  0 warnings). Creator Guidelines re-fetched: **version 8**; SDK dependency policy: minimum SDK 3.0.0,
  CLI 3.0.0, all used MacroDeck packages allowed; blocked packages: empty.
- **Installed and live in Macro Deck:** unsigned local build 1.3.0 is active (1.0.0–1.2.0 remain
  beside it). The OpenCode Go connection (`98a2969e-f521-4999-8502-ca90482262db`, named "OpenCode Go")
  loaded and the host registered **10 provided variables** on 1.3.0: `ai_usage_opencode_go_status`,
  `_rolling`, `_rolling_text`, `_rolling_reset`, `_weekly`, `_weekly_text`, `_weekly_reset`, `_monthly`,
  `_monthly_text`, `_monthly_reset`, with live values and countdowns (e.g. rolling 7% resets in 3h 16m,
  weekly 4% resets in 6d 5h, monthly 43% resets in 22d 21h, status OK at last check).
- **Test profile created via the `macro-deck` MCP tools:** profile **AI Usage Hub Demo**
  (`27743520-76c4-479d-a8c6-752f570b2bb1`, 4 rows x 5 columns, order 5), default folder **AI Usage**
  (`8a0c5311-3f21-4d57-8bcd-fce878bba489`, 7 widgets bound to the live OpenCode Go connection):
  2x2 tiles for rolling and weekly, a 1x2 tall monthly tile, a 3x2 Usage Board with the three meters,
  two 1x1 tiles with accent colours, and a 2x1 wide monthly tile. Ready for screenshots/marketing
  material; live values depend on the user's account.
- **Not yet done:** live checks of the experimental adapters (OpenAI, Anthropic, Mistral, xAI, Kimi,
  Vercel AI Gateway, MiniMax M Plan, MiniMax pay-as-you-go, MartLLM, OpenRouter, DeepSeek, Synthetic,
  Groq, Z.AI, BigModel), Store screenshots/listing, Creator Portal project link, first tagged release.
  No credentials were entered or needed for the automated tests.

## What ships

- **Providers (17 descriptors):** OpenCode Go (reference adapter, live-tested by the publisher: usage
  + models), Generic HTTP/JSON connector (bearer/header/query/basic/cookie/custom auth, cURL-assisted
  setup with in-memory parsing only, JSON-path mapping, preview, optional models mapping, optional
  Statuspage status feed), and **experimental** adapters clearly labelled in picker, descriptor and
  README: OpenAI (Admin API daily cost buckets + today's usage; no summed monthly total), Anthropic
  (Analytics API month aggregate, cents normalized to USD), Mistral AI (`/v1/billing/budget`
  percentages), xAI (team-scoped Management key prepaid balance, inverted cents ledger normalized to
  USD), Moonshot Kimi, Vercel AI Gateway, MiniMax M Plan, MiniMax pay-as-you-go (Admin key), MartLLM,
  OpenRouter, DeepSeek, Synthetic, Groq (rate-limit headers + models), Z.AI and Z.AI BigModel China
  (coding-plan quota monitor). Provider adapters never sum buckets or convert currency.
- **Widgets:** `usage-tile` (theme-aware ring gauge, value/qualifier inside the ring, reset countdown
  footer, safe-area padding, responsive wide layout, amber from 80% used / red at 100% or limit
  reached) and `usage-board` (up to 8 compact rows with slim percentage bars, reset countdowns,
  threshold colours, optional guarded computed total), standard appearance, flows, default short-press
  `refresh-usage`, sample previews that read nothing live.
- **Provider status feeds:** verified built-in Statuspage JSON feeds for OpenAI, Anthropic, Mistral AI,
  Groq and Vercel AI Gateway, plus the generic connector's explicit `statusFeedUrl`.
- **Hub page** (`hub`): status, usage, provider status, models, quick links, read-only credential
  inventory, recorded history with JSON export window.
- **Variables:** eager variables per configured connection and documented metric
  (`ai_usage_<connectionSlug>_<metricSlug>`, `..._text`, `..._reset`, `..._status`; declaration ids
  `ai-usage-<connectionGuidN>-<metricSlug>[-text|-reset]`, `...-status`, capped at 256) usable directly
  in any widget/template, plus the **AI Usage** catalog with stable resource ids
  (`<connectionGuid>/<metricId>`, `.../text`, `.../reset`, `<connectionGuid>/status`) for live-only
  metrics. Reset variables refresh every 60 seconds. `InitializeAsync` notifies declaration changes;
  snapshot changes request an early variable read.
- **Events:** `usage-threshold`, `quota-reached`, `limit-reset`, `credit-expiry`, `auth-failure`,
  `stale-data`, `provider-status` (push, optional notification).
- **Actions:** `refresh-usage`, `export-history`, `open-quick-link`, `show-hub`. No prompt, inference,
  generation or account-writing actions.
- **Issues:** per-connection diagnosis (authentication, entitlement, endpoint, network, rate limit,
  provider error, rejected, invalid response, configuration) with **Retry now**.
- **Feature 3 status:** read-only inventory only. No verified provider management API was available, so
  no budget/key write controls are offered; the hub says so explicitly.

## Before the first release

1. **Live-check the experimental adapters** with real keys entered in the encrypted API key field, or
   keep them labelled experimental and excluded from the Store listing's tested claims. Record results
   in release notes. OpenCode Go has already been live-tested by the publisher.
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
- .NET SDK 10 is available; the Macro Deck CLI was pinned back to 3.0.5 (`dotnet tool uninstall
  --global MacroDeck.Plugin.Cli` then `dotnet tool install --global MacroDeck.Plugin.Cli --version
  3.0.5`) to match `Directory.Packages.props`. Do not leave `DOTNET_ROOT` pointing at
  `C:\Users\itaim\.dotnet` on this machine; the CLI runs with the default `C:\Program Files\dotnet`.
- Commands:

```powershell
dotnet build ItaiMarom.AiUsagePlugin.slnx -c Release -warnaserror
dotnet test ItaiMarom.AiUsagePlugin.slnx -c Release
macrodeck-plugin test --project src/ItaiMarom.AiUsagePlugin --required-only
macrodeck-plugin build --source src/ItaiMarom.AiUsagePlugin --output ./artifacts
macrodeck-plugin validate --level publication --artifact ./artifacts/com.itaimarom.ai-usage-hub-1.3.0.macroDeckPlugin
```
