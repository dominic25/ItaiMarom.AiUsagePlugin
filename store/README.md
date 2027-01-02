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
| `04-graph.png` | The Overview Graph layout: one combined chart with a 0-100% scale, gridlines, a real local date/time axis spanning each metric's current reset window (window start to reset) and 5-hour, weekly and monthly series, each in its own colour, with dashed projections to reset. |
| `05-names.png` | The AI Usage Hub integration page listing both widgets with their descriptions and sample previews. |

## Captures in `src/img/`

Most images are real captures from Macro Deck 3.1.2 on Windows with AI Usage Hub **1.11.0** installed,
the **AI Usage Hub Demo** profile open on its **AI Usage** folder (5 x 4 cells), reading the publisher's
live OpenCode Go connection (7% rolling, 13% weekly, 47% monthly at capture time). `deck.png` is the
full AI Usage folder grid; `meter.png` (Metric, Bar style), `tile.png` (Metric, Ring style), `board.png`
(Overview, Rows layout) and `gauges.png` (Overview, Rings layout) are the four widget tiles cut from
the same capture. `plugin-widgets.png` is the Widgets tab of the plugin's integration page in the same
session, showing the two widget cards.

`graph.png` was recaptured on 2027-01-02 with AI Usage Hub **1.13.1** in the **AI Usage Hub Demo**
profile's **Usage Graph** folder: the 5 x 4 Overview Graph widget showing recorded history on a real
local date/time axis (window start to reset) and dashed projections of 1.5%, 50% and 147.6% at reset
for the OpenCode Go rolling, weekly and monthly limits (1%, 36% and 59% used at capture time).

The page background, headline, pills and panel frames are presentation, not plugin UI. The icon
(`src/ItaiMarom.AiUsagePlugin/Assets/icon.svg`) and slide layouts were created with AI assistance;
the manifest declares `generatedAssets: true` to match the Creator Portal.

Recapture the deck after a visible widget change or when the live values in the slides go stale:

1. Open the **AI Usage Hub Demo** profile in Macro Deck on this machine and select the **AI Usage**
   folder.
2. Move the pointer off the tiles so no hover overlay or Edit label shows, then capture the window.
3. On the 3840 x 2160 content capture used for 1.11.0 the tiles occupy `x 782..3069`, `y 246..2068`;
   crop with a 14 px app-background margin (`x 768..3084`, `y 232..2083`). The four tiles are
   `meter` `x 768..2153, y 232..1150`, `tile` `x 2166..3084, y 232..1150`, `board`
   `x 768..2153, y 1165..2083` and `gauges` `x 2166..3084, y 1165..2083`.
4. Select the **Usage Graph** folder and crop the same grid rectangle into `graph.png`.
5. For `plugin-widgets.png`, open Integrations -> AI Usage Hub -> Widgets and crop the two cards
   (on the 3840 x 2160 content capture: `x 1550..2250`, `y 190..760`).
6. Replace the images in `src/img/` and run `store/build.ps1` and `store/validate.ps1`.
