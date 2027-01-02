# Design

A Windows utility for people who want to see exactly what it does. Near-black neutrals with a slight violet cast, one amethyst accent, flat surfaces and thin borders. It should not read as a web dashboard.

## Tokens

Surface colours (Ink) are in `src/Amethyst.App/Colors.xaml`, and in `ColorsBlack.xaml` for the Black theme. Everything else is at the top of `Theme.xaml`. Use the brushes (`Bg.Surface`, `Text.Muted`), not the colours.

| Token | Hex | Use |
|---|---|---|
| Ink950 | `#0A090D` | Sidebar, title bar |
| Ink925 | `#0E0D12` | Content background |
| Ink900 | `#0B0A0F` | Inputs (recessed) |
| Ink850 | `#15131B` | Panels |
| Ink800 | `#1E1B27` | Popups, dialogs, selected rows |
| Ink700 | `#252131` | Hover |
| Ink600 | `#282434` | Borders and row dividers |
| Ink500 | `#3B354C` | Strong borders, scrollbars |
| Mist400 / 300 / 200 / 100 | `#918D9F` `#AFABBB` `#D8D5E0` `#F2F0F7` | Secondary, soft, body and strong text |
| Amethyst300 | `#BFA8F5` | Links and accent text |
| Amethyst500 | `#7C52DE` | The primary button, the active marker |
| Amethyst700 | `#5A3BA6` | Switches and ticks |
| Amethyst900 | `#221A38` | Accent tints |

Green, amber and red are for status and risk text only.

## Layout

- The sidebar groups its sections under four captions (Optimize, Hardware, Tools, Manage), with the tweak categories nested under Tweaks. Every icon has its name beside it, and a tooltip when the sidebar is collapsed. Playbooks (.apbx) are a section of their own. A section or category with several pages shows them as tabs above the page.
- A list has its subcategories on the left, search, sorting and filters above, and headings between groups. Less common filters stay folded until asked for.
- An opened tweak starts with what to expect, the trade-off and how to undo it. Registry paths and commands are under Technical details.
- Charts are one accent line per measurement, on a fixed scale where there is one. The value is always written next to it.
- Content starts at the left, in line with the tabs, and stops growing at 1400 px. Two-column layouts fold to one on narrow windows. The smallest window is 980 x 600.
- Build pages with `Pages/Layout.cs` (`Page`, `Section`, `Panel`, `Line`, `Expandable`, `Detail`, `Facts`), so spacing is the same everywhere.
- Lists are compact rows with dividers. The whole row opens its details; the control on the right never does.

## Rules

- No gradients, glass, glows or shadows. Corners are 4 to 6 px.
- One filled violet button per view, for the action the page is about.
- Motion is limited to short fades and the sidebar, and is off when Windows' animation effects are off.
- Every state is written in words ("Applied", "Partly applied"), never shown by colour alone.
- Scores appear in two places. Benchmark Lab has one for processor and rendering tests, always with the measured rates next to it and only for comparing a PC with itself. PC Checker has one, always with the counts behind it. It is a share of settings that are in place, not a speed. What couldn't be read is never counted as passed or failed, and 100% needs everything read. Everywhere else, show the value that was read or measured, or say it wasn't.
- No control that does nothing. Hide or disable it, and say why.
- Copy is short and plain: what it does, what you lose.

## Type

Segoe UI Variable: 13 px body, 20 px page titles, 14 px section titles. Cascadia Mono for paths, ids and hashes. Segoe Fluent Icons, falling back to Segoe MDL2 Assets on Windows 10.

## Checking a change

`tools/UiSnap` renders pages to PNG files without showing a window and without your settings:

```powershell
dotnet run --project tools/UiSnap -- out 1320x840 "dashboard,services*"
```

A `*` opens the first row. `search:ping`, `item:privacy.recall`, `path:performance/gpu`, `filters:tweaks`, `staged:cat-gaming` and `narrow:cat-gaming` show those states, and `UISNAP_THEME=black` the Black theme. `scan:checker` runs a real, read-only scan first, `scanning:dashboard` is taken partway through one, and `UISNAP_BIOS=1` shows the BIOS pages with a made-up export. Set `UISNAP_PLAYBOOK` to an `.apbx` file to render with a playbook in the library, as every portable download has. Errors the app logged are printed at the end. Look at 980x600, 1320x840 and 2560x1440.
