# UI redesign (branch `ui/redesign`, test build 0.2.0)

Not released. Built and tested only on GitHub's Windows runner; nothing here has been run on a real PC.

## Changelog

### Look and layout
- New palette: near-black surfaces (#08080B, #101014, #17171E), purple accent (#A855F7, hover #7C3AED), muted
  status colours. Flat panels with 4 px corners; no gradients, glow or glass.
- Smaller, quieter type: page titles 18 px, section titles 13 px.
- Title bar colours match the new background.

### Shell
- Sidebar grouped into Optimize (Windows Optimization, app modules, Startup Apps, Power Plans), Profiles
  (Playbooks, GPU Profiles) and System (BIOS / SCEWIN, System Information, History), with Settings and the version
  at the bottom.
- The sidebar collapses to icons (button at the top). The choice is saved; names show as tooltips when collapsed.
- Top bar: search field (Ctrl+K), a status line (tweaks applied, administrator or standard user), notifications
  and a settings shortcut. The update notice is now a slim bar under the top bar.
- Notifications list app updates, playbook updates and playbooks waiting for a restart. They are rebuilt at startup
  and when opened; nothing polls.

### Global search (Ctrl+K)
- Searches pages, every tweak and maintenance action, playbooks with their options and actions, NVIDIA profiles,
  BIOS presets, BIOS settings already read from this PC, app settings and the documentation.
- Partial matching: every word you type must match somewhere; title matches rank first and are highlighted.
  Results show their category.
- Up/Down move, Enter opens, Esc or a click outside closes. Opening a tweak goes to its page, shows its category,
  opens its details and highlights it; playbooks, GPU profiles and BIOS presets/settings open selected.
- The index is built in the background the first time search opens and dropped on the next page change, so it holds
  no memory while search isn't used.

### Dashboard
- One line of counts ("x of y tweaks applied · n recommended not applied yet"), not big numbers.
- Optimization by area: each Windows category, installed app modules and each imported playbook, with a thin
  progress bar, the count and what's left. A row opens that area.
- Playbook rows come from a quick read of the PC (registry and services). Scheduled tasks, commands and removals are
  counted as unverified, never as applied.
- "Recommended for your system": recommended tweaks that aren't applied, with category, description, benefit,
  status, Details (opens it on its page) and Apply (same confirmation, backup, elevation and restore-point prompt as
  the page).
- This PC: processor, graphics, memory, Windows, motherboard, BIOS, active power plan, Amethyst version and update
  state.
- Recent activity with a link to History.

### Windows Optimization (tweak management)
- The seven Windows categories and maintenance are one page, grouped by category, with a category picker.
- Status filters with counts: All, Applied, Not applied, Recommended, Needs attention, Restart required,
  Unsupported. They combine with the page's search box and the category.
- Each tweak shows its status (read from the PC), risk, recommended, restart and administrator icons; Details shows
  category, impact, advice, when it takes effect, which Windows builds it works on, and the exact registry changes.
- Status wording: "Needs attention: partly applied", "Unsupported", "Unknown: couldn't read".
- Apply and revert still work by switching and then "Apply changes", so several changes share one administrator
  prompt and one restore point.
- App module pages (Brave) use the same page with the same filters.
- DNS servers appear when the Network category is selected.

### Playbooks
- New "Status on this PC" section for each playbook: every action as Applied, Restart required, Not applied,
  Needs attention, Unsupported or Unknown, with the reason, and filter chips with counts.
- A quick check runs when the playbook opens; "Check status" also reads scheduled tasks. Nothing counts as applied
  unless it was read back and found in place. Actions that leave nothing to read (commands, file deletions, app
  removals) are Unknown.
- Search results and notifications open a playbook selected.

### History (new page)
- Playbook runs, newest first, with Roll back (same confirmation and elevation as before) and Open.
- Every change Amethyst made, with a filter box.

### Unchanged
- APBX import/export and reapply, NVIDIA profiles, SCEWIN, Startup Apps, Power Plans, System Information,
  Settings, GitHub update checks, and every settings, history and backup file format.

### Core and tests
- `SearchIndex` (word matching, ranking, highlight ranges), `PlaybookExecutor.StatusAsync` and `PlaybookStatus`,
  `PowerService.ActivePlan()` (powrprof, no process start).
- 7 new tests (104 in total, all passing on the runner).

## Known issues and limits
- Memory is higher than v0.1.9 after visiting every page (see benchmarks). Windows Optimization builds all 58 rows at
  once where the old pages built one category at a time, and the dashboard holds more. The 50 MB target from the
  brief is not met by either version; WPF's baseline alone is above it.
- The playbook rows on the dashboard skip scheduled tasks (reading them starts schtasks.exe), so they can show
  "unverified" for task actions until you use Check status on the Playbooks page.
- Search covers BIOS settings only after they've been read on the BIOS page in this data folder.
- "Restart required" on a playbook action means it was applied since the last boot and was read back as in place;
  it can't know whether a particular change actually needs the restart.
- Tested only on GitHub's runner (Windows Server 2025, Hyper-V VM, no NVIDIA GPU, no AMI BIOS, no playbooks
  imported). Applying tweaks, playbooks, NVIDIA profiles and BIOS changes was not exercised by the benchmark.
- Reduced motion: animations follow Windows' "Animation effects" setting (off means no motion), as before.
