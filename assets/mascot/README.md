# Mascot

INU's mascot is a shiba (犬, *inu*, is Japanese for dog) wearing a collar with a `</>` tag.

None of these files is part of a build. No project references them, so they cost the binaries nothing until something deliberately embeds one (decision 65).

## The mascot

<img src="inu-256.png" width="128" alt="The INU shiba, smiling, with a </> tag on its collar">

| File | Size | For |
|---|---|---|
| `inu.png` | 1024×1024 | The master. Scale down from this one. |
| `inu-512.png`, `inu-256.png` | 512, 256 | Docs, the README, release pages, an About box. |
| `inu-128.png`, `inu-64.png` | 128, 64 | Small placements. At 64 the illustration is already busy; an app icon at 32 and 16 would want a simpler head-only drawing. |

## Expressions

All 512×512, at the sheet's native resolution (not rescaled), so every dog is drawn at the same scale.

| | | | |
|:-:|:-:|:-:|:-:|
| <img src="expressions/happy.png" width="96" alt="Happy"><br>`happy` | <img src="expressions/cool.png" width="96" alt="Cool, in sunglasses"><br>`cool` | <img src="expressions/thinking.png" width="96" alt="Thinking, with a question mark"><br>`thinking` | <img src="expressions/celebrating.png" width="96" alt="Celebrating, paws up"><br>`celebrating` |
| <img src="expressions/typing.png" width="96" alt="Typing on a laptop"><br>`typing` | <img src="expressions/sleeping.png" width="96" alt="Asleep"><br>`sleeping` | <img src="expressions/sad.png" width="96" alt="Sad, under a rain cloud"><br>`sad` | <img src="expressions/surprised.png" width="96" alt="Surprised, with an exclamation mark"><br>`surprised` |

They fit the roadmap idea of mascot states for loading, error, and empty (`typing` or `thinking`, `sad`, `sleeping`), but that idea isn't scheduled, and which state gets which face is the maintainer's call when it is.

## How these were made

Every image above is derived from the two originals in `source/`, which are kept exactly as supplied:

- `source/inu.png`: the mascot, 1254×1254.
- `source/expressions-sheet.png`: the eight expressions on one 1536×1024 sheet.

`python3 assets/mascot/build.py` (needs Pillow) regenerates them. It makes the solid areas fully opaque (the originals sit at alpha 250 to 254), drops invisible specks below alpha 8, clears the colour hidden under transparent pixels, cuts the sheet where its stickers have empty columns between them, and centres each image on a transparent square.

All images have transparent backgrounds and read on light and dark themes alike.
