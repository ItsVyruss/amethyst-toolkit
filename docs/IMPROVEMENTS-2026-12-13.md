# Engineering pass, 2026-12-13

Branch `claude/amethyst-toolkit-improvements-371664`, from `main` at `a3add26` (Release 0.3.0). Nothing was pushed or
released. This was a targeted pass: the code base had already been through a stability audit, a performance overhaul
and a placebo-tweak audit, so most components needed nothing. What follows is what was actually found and changed.

## How it was tested

- Unit tests: `dotnet test tests/Amethyst.Core.Tests -c Release` on this PC, at below-normal priority. Baseline
  183/183; after the changes 194/194 (11 new tests; one existing test updated for an intended behaviour change).
- Build: `Amethyst.App` builds in Debug and publishes in Release (single-file, self-contained) with 0 warnings and 0
  errors.
- Benchmarks: `tools/bench/Measure-Amethyst.ps1` against portable copies in a scratch folder with their own Data
  folder (read-only: it only opens pages). 3 runs per build. Results below.
- Import timing: a synthetic, solid, header-encrypted `.apbx` (1,500 task files plus 48 MB of binaries, 52 MB
  packed) built with 7-Zip, timed in a scratch console app against `ApbxArchive.Extract`.
- **Not tested on hardware or a VM:** nothing applied a tweak, playbook, NVIDIA profile or BIOS setting on this PC.
  The changes below that touch those paths are covered by unit tests (registry tests use a private HKCU key) and by
  the build only.

## Changes

### 1. Playbook import: 100 s → under 1 s, and no frozen window (`b76020e`)
- **Bug:** `ApbxArchive.Extract` opened each 7z entry on its own. Playbooks are solid archives, so every entry
  decompressed its solid block from the start again: import time grew with the square of the file count. The
  synthetic 1,500-file playbook took **101 s** to extract; read front to back it takes **0.9 s** (both measured twice).
- **Bug:** import ran on the UI thread, so the window froze for the whole extraction. Dropped/picked files and
  downloaded playbook updates now import on the thread pool, with the page's busy indicator shown.
- The `.apbx` is hashed streamed instead of read whole (it doubled peak memory for large playbooks), and a file
  that's already imported is recognised before extracting it.
- Files dropped on the Playbooks page that aren't `.apbx` are listed as skipped instead of ignored.
- Files: `src/Amethyst.Core/Playbooks/ApbxArchive.cs`, `PlaybookLibrary.cs`, `PlaybookUpdates.cs`,
  `src/Amethyst.App/Pages/PlaybooksPage.cs`. Test: `Solid_archive_with_many_files_extracts_every_file_quickly`
  (600 files, compares every file byte for byte).

### 2. Import feedback for dropped files (`69f29ec`)
- **Bug (NVIDIA):** if a profile's library copy was deleted outside Amethyst, its index entry stayed and
  re-importing the file returned the stale entry, which never showed up. It now drops the stale entry and imports
  again.
- Re-importing a profile that's already in the library says so instead of silently selecting it.
- `.nip` files over 16 MB are refused before being read into memory (real exports are KB).
- The BIOS page lists dropped files it can't import as skipped.
- The window shows the no-drop cursor for files Amethyst can't open; dropping only such files explains what can be
  dropped where.
- Files: `src/Amethyst.Core/Nvidia/NvidiaLibrary.cs`, `src/Amethyst.App/MainWindow.xaml.cs`,
  `src/Amethyst.App/Pages/NvidiaPage.cs`, `ScewinPage.cs`. Tests: `NvidiaImportTests` (2).

### 3. Maintenance actions reported wrongly (`af39e75`)
- **Bug:** DISM exits with 3010 (ERROR_SUCCESS_REBOOT_REQUIRED) when it worked and a restart finishes the job. Both
  DISM actions ("Clean up the Windows component store", "Repair the Windows image") reported that as a failure. They
  now accept it and add "Restart Windows to finish."
- **Bug:** `sfc` writes UTF-16 when its output is redirected; read as UTF-8, the result message had a NUL after
  every character. Action output is stripped of NULs.
- Files: `definitions/windows/maintenance.json`, `src/Amethyst.Core/Tweaks/TweakEngine.cs`. Tests: `ActionStepTests` (4).

### 4. Release checks retry once (`bf125e2`)
- A dropped connection, a timeout, or a 500/502/503/504 from GitHub's API is retried once after 2 s before it's
  reported. Applies to the app and playbook update checks. Rate limits and 404s are reported straight away.
- File: `src/Amethyst.Core/Updates/GitHubClient.cs`. Tests: `GitHubRetryTests` (3, against a local listener).

### 5. BIOS: imported presets offer overclocking settings unticked (`8e3c241`)
- **Mismatch with the 0.3.0 notes:** they say clock, voltage and timing settings are refused "even if a preset lists
  one", but that only held for presets with `preserveOverclocks` (the bundled AMD profile). An imported preset's clock,
  voltage, power-limit, memory-timing or memory-training entries were ticked by default.
- They now start unticked with their own reason, like security changes. Bundled presets are unaffected (the match is
  broad on purpose and would untick, for example, the Intel profile's "Energy Efficient P-state").
- Each opt-in change now says why it was left out, instead of always citing security.
- Files: `src/Amethyst.Core/Bios/BiosModels.cs`, `BiosPresets.cs`, `src/Amethyst.App/Pages/ScewinPage.cs`,
  `docs/SCEWIN.md`. Tests: one new, one updated (`Text_configs_keep_sections_and_warnings_and_security_is_opt_in` now
  also expects "Power Down Enable" to be opt-in).

### 6. Update: declined permission prompt (`d1a7ebd`)
- Declining the installer's permission prompt showed "Update not installed: The operation was canceled by the user"
  as an error. It's now an info message saying nothing was installed and how to retry.
- File: `src/Amethyst.App/Pages/SettingsPage.cs`.

### 7. BIOS page: every dropped file is imported
- **Bug:** dropping several files on the BIOS page and choosing "Review differences" for a SCEWIN script stopped
  there: the remaining files weren't imported and nothing was reported. The review now opens after all of them are
  imported and listed.
- File: `src/Amethyst.App/Pages/ScewinPage.cs`. Build only; no unit test (UI code).

## Merge

Fast-forwarded into local `main` (owner asked for the call to be made without them). Not pushed.

## Performance

Portable Release builds, 3 runs each, measured back to back on this PC (median):

| Metric (median of 3 runs) | before | after | Change |
|---|---:|---:|---:|
| Launch to window (ms) | 552 | 566 | +3% |
| Launch to first idle (ms) | 559 | 566 | +1% |
| First frame, as logged by the app (ms) | 698 | 703 | +1% |
| Idle working set (MB) | 141.3 | 140.1 | -1% |
| Idle private memory (MB) | 152.7 | 152 | 0% |
| CPU used in 30 s idle (ms) | 0 | 0 | n/a |
| Threads while idle | 27 | 27 | 0% |
| Open every page (ms, excl. waits) | 232 | 218 | -6% |
| Working set after all pages (MB) | 176.5 | 177 | 0% |
| Private memory after all pages (MB) | 168.9 | 166.3 | -2% |
| Peak working set (MB) | 225.8 | 225.5 | 0% |
| CPU used in 20 s idle on a tweak page (ms) | not logged | not logged | n/a |
| CPU used in 20 s idle on Playbooks (ms) | not logged | not logged | n/a |
| Close to exit (ms) | 66 | 65 | -2% |

Every difference is within run-to-run noise. The two "not logged" rows depend on page names the script looks up; neither build matched them.

The changes don't target idle cost; the benchmark is there to show they don't regress it. Idle managed heap is 4 MB
after the post-startup trim; the rest of the private memory is WPF's native rendering stack and the runtime, which the
earlier performance pass already worked on. Not pursued further.

## Reviewed, no change needed

- Tweak engine: apply is verified by reading back; undo judges by the captured originals; retired tweaks only undo.
- Brave module: every value is an official Brave/Chromium policy; Shields, Safe Browsing, HTTPS upgrades and updates
  are untouched.
- No live tweak touches Defender, SmartScreen, UAC, the firewall or VBS. Service tweaks are limited to DiagTrack and
  MapsBroker (live), WSearch (not recommended, advanced), and retired ones.
- Updater: SHA-256 and GitHub digest checked before anything runs; portable update rolls back on failure.
- Startup Apps: changes go through StartupApproved, so they're reversible.
- Playbook parsing: 60,000 actions parse in 0.4–1.2 s, so parsing on selection stays synchronous.

## Addendum: One-Click Optimization

Added on request as its own sidebar category; details in `docs/ONE_CLICK.md`.

- **What it is:** a page that reads the PC and shows:
  - hardware, Windows, GPU driver, CPU platform, board/BIOS, SCEWIN and playbook status;
  - a step-by-step plan with reasons and warnings;
  - hand-offs, previously applied changes and run history.

  **OPTIMIZE EVERYTHING** confirms the full list, then runs it with live per-step progress, a between-steps stop, and
  a saved, exportable report.
- **Same engine:** each step is an existing job (`PlaybookApplyJob`, `TweakJob`, `GpuDebloatJob`, `ActionJob`). The
  new `SequenceJob` runs them in one elevated worker, so the user sees one administrator prompt and one restore point.
  The "recommended and not applied" rule moved to `TweakSelection` and is shared with the manual pages. It now also
  excludes retired tweaks, which were never meant to be applied.
- **Never automatic:** BIOS writes, driver installs, NVIDIA profiles, preference tweaks, irreversible GPU removals and
  choosing between several unofficial playbooks. These are reported and linked to their pages.
- **Tests:** 17 new (planner rules, sequence serialisation and cancellation, the runner with fake jobs, history and
  report). 211/211 pass. Debug and Release builds have 0 warnings.
- **Not verified:** the page was **not opened**, because the owner asked that no windows open overnight, and no run
  was executed against this PC. Before release, open the page, check the layout, and do one run in a VM.

## Not done / needs follow-up

- **One-Click Optimization:** open the page once and do a full run in a VM (see the addendum).
- **Hardware/VM verification** of anything that writes Windows, NVIDIA or BIOS state is still outstanding, as in the
  previous audit. No VM was available.
- Release signing key: still unset (owner's decision, see `STABILITY_AUDIT.md`).
- `RELEASE_NOTES.md` still holds the 0.3.0 notes. Suggested lines for the next release are in the commit messages above.
