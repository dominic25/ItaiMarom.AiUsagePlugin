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
| `01-hero.png` | The 5 x 4 demo deck at a glance: Meter, Tile, Board and Gauges on the publisher's real OpenCode Go connection. |
| `02-widgets.png` | The Tile and Meter widgets up close, with the ring-only-when-a-percentage rule. |
| `03-board-gauges.png` | The Board and Gauges widgets up close, with the guarded total and state colours. |
| `04-names.png` | The AI Usage Hub integration page listing all four widgets with their sample previews and descriptions. |

## Captures in `src/img/`

All five images are real captures from Macro Deck 3.1.2 on Windows with AI Usage Hub **1.8.1**
installed, the **AI Usage Hub Demo** profile open on its default **AI Usage** folder (5 x 4 cells) and
the publisher's live OpenCode Go connection (5% rolling, 9% weekly, 45% monthly at capture time).
`deck.png` is the full folder grid; `meter.png`, `tile.png`, `board.png` and `gauges.png` are the four
widget tiles cut from the same capture. `plugin-widgets.png` is the Widgets tab of the plugin's
integration page in the same session.

The page background, headline, pills and panel frames are presentation, not plugin UI. The only
generated asset is the icon, which is hand-drawn and lives in `src/ItaiMarom.AiUsagePlugin/Assets/icon.svg`.

Recapture the deck after a visible widget change or when the live values in the slides go stale:

1. Open the **AI Usage Hub Demo** profile in Macro Deck on this machine.
2. Move the pointer off the tiles so no hover overlay or Edit label shows, then capture the window.
3. Crop the folder grid from the app background: on the 3862 x 2182 capture used for 1.8.1 the tiles
   occupy `x 819..3059`, `y 285..2069`, with a 14 px app-background margin (`x 805..3074`, `y 271..2084`).
4. Replace the images in `src/img/` and run `store/build.ps1` and `store/validate.ps1`.
