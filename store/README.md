# Store slides

Ready-to-render artwork for the Creator Portal listing. The slides are plain HTML at 1920x1080;
`build.ps1` renders each one with headless Edge into `01-hero.png` and friends and compresses any slide
over the Store's 1 MB upload limit.

```powershell
powershell -ExecutionPolicy Bypass -File store/build.ps1
powershell -ExecutionPolicy Bypass -File store/validate.ps1
```

| Slide | Subject |
| --- | --- |
| `01-hero.png` | The 5 x 4 demo deck at a glance: Metric Bar, Metric Ring, Overview Rows and Overview Rings on the publisher's real OpenCode Go connection. |
| `02-widgets.png` | The Metric widget in Ring and Bar styles, with the ring-or-bar-only-when-a-percentage rule. |
| `03-board-gauges.png` | The Overview widget in Rows and Rings layouts, with the guarded total and state colours. |
| `04-names.png` | The AI Usage Hub integration page listing both widgets with their descriptions and sample previews. |

## Captures in `src/img/`

All six images are real captures from Macro Deck 3.1.2 on Windows with AI Usage Hub **1.9.3**
installed, the **AI Usage Hub Demo** profile open on its default **AI Usage** folder (5 x 4 cells) and
the publisher's live OpenCode Go connection (3% rolling, 11% weekly, 46% monthly at capture time).
`deck.png` is the full folder grid; `meter.png` (Metric, Bar style), `tile.png` (Metric, Ring style),
`board.png` (Overview, Rows layout) and `gauges.png` (Overview, Rings layout) are the four widget
tiles cut from the same capture. `plugin-widgets.png` is the Widgets tab of the plugin's integration
page in the same session, showing the two widget cards.

The page background, headline, pills and panel frames are presentation, not plugin UI. The only
generated asset is the icon, which is hand-drawn and lives in `src/ItaiMarom.AiUsagePlugin/Assets/icon.svg`.

Recapture the deck after a visible widget change or when the live values in the slides go stale:

1. Open the **AI Usage Hub Demo** profile in Macro Deck on this machine.
2. Move the pointer off the tiles so no hover overlay or Edit label shows, then capture the window.
3. On the 3840 x 2160 content capture used for 1.9.3 the tiles occupy `x 778..3076`, `y 237..2067`;
   crop with a 14 px app-background margin (`x 764..3091`, `y 223..2082`). The four tiles are
   `meter` `x 764..2154, y 223..1145`, `tile` `x 2169..3091, y 223..1145`, `board`
   `x 764..2154, y 1160..2082` and `gauges` `x 2169..3091, y 1160..2082`.
4. For `plugin-widgets.png`, open Integrations -> AI Usage Hub -> Widgets and crop the two cards.
5. Replace the images in `src/img/` and run `store/build.ps1` and `store/validate.ps1`.
