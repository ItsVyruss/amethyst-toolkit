# Design

A Windows utility for people who want to see exactly what it does. Black and dark charcoal, one amethyst accent, flat surfaces and thin borders. It should not read as a web dashboard.

## Tokens

Surface colours (Ink) are in `src/Amethyst.App/Colors.xaml`, and in `ColorsBlack.xaml` for the Black theme. Everything else is at the top of `Theme.xaml`. Use the brushes (`Bg.Surface`, `Text.Muted`), not the colours.

| Token | Hex | Use |
|---|---|---|
| Ink950 | `#0A0A0C` | Sidebar, title bar |
| Ink925 | `#0F0F12` | Content background |
| Ink900 | `#0B0B0D` | Inputs (recessed) |
| Ink850 | `#151519` | Panels |
| Ink800 | `#1D1D22` | Popups, dialogs, selected rows |
| Ink700 | `#25252B` | Hover |
| Ink600 | `#27272E` | Borders and row dividers |
| Ink500 | `#3C3B45` | Strong borders, scrollbars |
| Mist400 / 300 / 200 / 100 | `#918F9B` `#B0AEB9` `#D9D8DF` `#F3F2F7` | Secondary, soft, body and strong text |
| Amethyst300 | `#BFA8F5` | Links and accent text |
| Amethyst500 | `#7650D2` | The primary button, the active marker |
| Amethyst700 | `#5A3BA6` | Switches and ticks |
| Amethyst900 | `#1F1A30` | Accent tints |

Green, amber and red are for status and risk text only.

## Layout

- The sidebar has six categories that fold (Home, Optimization, Hardware, Gaming, Performance, Management) and Settings at the bottom. Every feature has one entry. Every icon has its name beside it; collapsed, the sidebar shows one icon per category, and a click lists its entries. The top bar says where you are, with back and forward, and shows the pages of an entry as tabs.
- A list has its subcategories on the left, search, sorting and filters above, and headings between groups. Less common filters stay folded until asked for.
- An opened tweak starts with what to expect, the trade-off and how to undo it. Registry paths and commands are under Technical details.
- Charts are one accent line per measurement, on a fixed scale where there is one. The value is always written next to it.
- Content starts at the left, in line with the tabs, and stops growing at 1400 px. Two-column layouts fold to one on narrow windows. The smallest window is 980 x 600.
- Build pages with `Pages/Layout.cs` (`Page`, `Section`, `Panel`, `Line`, `Expandable`, `Detail`, `Facts`), so spacing is the same everywhere. Settings rows, two-line list text, tables, status rows, rows that open something and failure notices with Try again come from `Pages/Components.cs`. Don't build a second version in a page.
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

Segoe UI Variable: 13 px body, 18 px page titles, 14 px section titles. Cascadia Mono for paths, ids and hashes. Segoe Fluent Icons, falling back to Segoe MDL2 Assets on Windows 10.

## Checking a change

`tools/UiSnap` renders pages to PNG files without showing a window and without your settings:

```powershell
dotnet run --project tools/UiSnap -- out 1320x840 "dashboard,services*"
```

A `*` opens the first row. `search:ping`, `item:privacy.recall`, `path:performance/gpu`, `filters:tweaks`, `staged:cat-gaming` `narrow:cat-gaming`, `flyout:Hardware` and `groups:closed` show those states, and `UISNAP_THEME=black` the Black theme. `scan:checker` runs a real, read-only scan first, `scanning:dashboard` is taken partway through one, and `UISNAP_BIOS=1` shows the BIOS pages with a made-up export. Set `UISNAP_PLAYBOOK` to an `.apbx` file to render with a playbook in the library, as every portable download has. UiSnap runs as a read-only session: registry writes, jobs, starting programs and the NVIDIA driver interface all refuse, so pages that need those show their error state. Errors the app logged are printed at the end. Look at 980x600, 1320x840 and 2560x1440.
