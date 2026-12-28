# Handoff: AI Usage Hub (Macro Deck 3 plugin)

Last updated: 2026-12-28

## Current state

- The plugin is implemented under `src/ItaiMarom.AiUsagePlugin` with unit and harness tests under
  `tests/ItaiMarom.AiUsagePlugin.Tests`, plus README, PRIVACY, AGENTS, NOTICE and CI/release workflows.
- Identity: package id `com.itaimarom.ai-usage-hub`, display name **AI Usage Hub**, publisher
  `ItaiMarom`, license Apache-2.0, repository `https://github.com/dominic25/ItaiMarom.AiUsagePlugin`.
- Verified in this session: `dotnet build -c Release -warnaserror`, `dotnet test -c Release` (206
  tests), `macrodeck-plugin test --project src/ItaiMarom.AiUsagePlugin --required-only` and the full
  project suite, `macrodeck-plugin build`, `inspect` and `validate --level publication` (0 errors,
  0 warnings). Creator Guidelines re-fetched: **version 8**; SDK dependency policy: minimum SDK 3.0.0,
  CLI 3.0.0, all used MacroDeck packages allowed; blocked packages: empty.
- **Not yet done:** live smoke test of OpenCode Go with a real key, live checks of the experimental
  OpenRouter and DeepSeek adapters, Store screenshots/listing, Creator Portal project link, and the
  first tagged release. No credentials were entered or needed for the automated tests.

## What ships

- **Providers:** OpenCode Go (reference adapter: usage + models), Generic HTTP/JSON connector
  (bearer/header/query/basic/cookie/custom auth, cURL-assisted setup with in-memory parsing only,
  JSON-path mapping, preview, optional models mapping, optional Statuspage status feed), and
  **experimental** OpenRouter and DeepSeek adapters clearly labelled in picker, hub page and README.
- **Widgets:** `usage-tile` and `usage-board` (up to 8 rows, optional guarded computed total), standard
  appearance, flows, default short-press `refresh-usage`, sample previews that read nothing live.
- **Hub page** (`hub`): status, usage, provider status, models, quick links, read-only credential
  inventory, recorded history with JSON export window.
- **Variables:** catalog `AI Usage` with stable resource ids
  (`<connectionGuid>/<metricId>`, `.../text`, `<connectionGuid>/status`).
- **Events:** `usage-threshold`, `quota-reached`, `limit-reset`, `credit-expiry`, `auth-failure`,
  `stale-data`, `provider-status` (push, optional notification).
- **Actions:** `refresh-usage`, `export-history`, `open-quick-link`, `show-hub`. No prompt, inference,
  generation or account-writing actions.
- **Issues:** per-connection diagnosis (authentication, entitlement, endpoint, network, rate limit,
  provider error, rejected, invalid response, configuration) with **Retry now**.
- **Feature 3 status:** read-only inventory only. No verified provider management API was available, so
  no budget/key write controls are offered; the hub says so explicitly.

## Before the first release

1. **Live smoke test OpenCode Go:** in a real Macro Deck session add an OpenCode Go connection and
   enter the key in the encrypted API key field (never in chat or a file). Compare the three tile
   meters with the OpenCode Console, confirm the model list loads, and try a wrong key to see the
   authentication error and issue. Record the result in the release notes or README.
2. **Experimental adapters:** either live-test OpenRouter and DeepSeek with real keys (and then move
   them out of "experimental" in descriptors/README) or keep them labelled experimental and excluded
   from the Store listing's tested claims.
3. **Store assets:** capture real screenshots from the running plugin (tile, board with total, hub page,
   generic setup preview, history export) into `store/` and write the listing. Assets must not be
   AI-generated; the icon is hand-drawn.
4. **Creator Portal:** create/link the project for `com.itaimarom.ai-usage-hub` to this GitHub repo,
   confirm `publisher.name` matches the portal owner, then push a tag/release to trigger
   `.github/workflows/release.yaml`.
5. Re-fetch Creator Guidelines, SDK policy and blocked-packages documents again before releasing.

## Environment notes

- The project lives at `C:\Users\itaim\Projects\MacroDeck.AiUsageHub`, next to the other local Macro
  Deck plugin folders (`MacroDeck.IpCam`, `MacroDeck.OpenRGB`, `MacroDeck.AmbientTest`). The GitHub
  repository is `https://github.com/dominic25/ItaiMarom.AiUsagePlugin`.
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
macrodeck-plugin validate --level publication --artifact ./artifacts/com.itaimarom.ai-usage-hub-1.0.0.macroDeckPlugin
```
