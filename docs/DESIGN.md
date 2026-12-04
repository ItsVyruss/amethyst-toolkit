# Design

The interface follows [amethystoc.net](https://amethystoc.net): near-black neutrals, one violet accent, flat surfaces, thin borders. It should read as a careful Windows utility, not a dashboard template.

## Tokens

Defined in `src/Amethyst.App/Theme.xaml` and taken from the website's stylesheet.

| Token | Hex | Use |
|---|---|---|
| ink-950 | `#0A0A0B` | Window background |
| ink-900 | `#111113` | Sidebar |
| ink-850 | `#151517` | Panels |
| ink-800 | `#1A1A1D` | Hover, selected rows |
| ink-700 | `#232327` | Row dividers |
| ink-600 | `#313137` | Borders |
| ink-500 | `#45454D` | Strong borders, inactive switch track |
| mist-400 | `#8E8E97` | Secondary text |
| mist-300 | `#ADADB5` | Soft text |
| mist-200 | `#D4D4DA` | Body text |
| mist-100 | `#EDEDF0` | Button text |
| amethyst-300 | `#C4A5FF` | Accent text and links |
| amethyst-500 | `#8B5CF6` | Primary buttons, switches, the active nav marker |
| amethyst-900 | `#2A1559` | Accent tints |

Status colours (green for applied, amber for partial or moderate, red for errors and advanced) are used only for status text and risk tags.

## Type

- Segoe UI Variable for the UI: 13px body, 20px page titles, 14px section titles.
- Cascadia Mono for paths, ids, hashes and the small uppercase section labels (the site uses JetBrains Mono for the same role).
- Segoe Fluent Icons, falling back to Segoe MDL2 Assets on Windows 10.

## Rules

- No gradients, glass, glows or shadows. Panels are flat ink-850 with a 1px ink-600 border and a 6px radius.
- Hover states are a one-step background change. There are no animations.
- One primary (violet) button per view. The rest are outlined or text buttons.
- Lists are compact rows with dividers, not cards.
- Every state is spelled out in words ("Applied", "Partly applied") rather than shown by colour alone.
- Copy is short and plain: what it does, what you lose.
