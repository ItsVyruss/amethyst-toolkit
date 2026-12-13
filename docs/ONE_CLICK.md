# One-Click Optimization

A sidebar category of its own (**ONE-CLICK → One-Click Optimization**, key `oneclick`). It reads the PC, proposes
what Amethyst can apply automatically, runs it in one go and reports. It is an extra way in: every manual page is
unchanged, and nothing is locked or hidden because One-Click exists.

## One engine, not two

One-Click doesn't implement any optimization itself. Each step is an existing `OperationJob`, the same jobs the
manual pages send:

| Step | Job | Manual page | Undo |
|---|---|---|---|
| Playbook | `PlaybookApplyJob` (the entry's saved options and disabled actions) | Playbooks | Roll back on the Playbooks page |
| Recommended tweaks | `TweakJob` | Pending Changes | Each tweak's page, or History & Rollback |
| GPU software (one per vendor) | `GpuDebloatJob` | GPU Driver Debloat | Restore on that page |
| Temporary files | `ActionJob` (the existing maintenance actions) | Maintenance | Nothing to undo |
| Verify | none: reads back with `TweakEngine.Evaluate`, `PlaybookExecutor.StatusAsync` and `GpuScanner` | | |

The admin steps go to the elevated worker as **one** `SequenceJob` (a list of the jobs above), so Windows asks for
administrator permission once and offers one restore point. `JobRunner` runs each inner job exactly as it would run
alone. Steps that need no admin run in-process afterwards.

## What it never does

- **BIOS settings.** It reports whether SCEWIN, an AMI BIOS and a matching preset are available and links to the
  BIOS page, but never writes firmware.
- **Driver installs.** It reports the installed GPU driver; installs stay on the GPU Driver Debloat page.
- **NVIDIA profiles** stay on their page.
- **Preference tweaks** (no recommendation), **retired tweaks**, irreversible GPU removals (files, uninstalls) and
  components outside the Recommended preset. The manual pages still offer all of them.
- **Guess between playbooks.** It uses the official playbook, or the only one imported. With several unofficial ones
  it asks you to choose on the Playbooks page.

## Duplicates and shared state

The plan is built from the same state the manual pages read, every time the page opens:

- A tweak already applied (by hand or by an earlier run) isn't applied again.
- A playbook whose active version has a run that wasn't rolled back is *already done*.
- GPU components already disabled are excluded, and the step is unavailable while another GPU operation runs.
- One run at a time: `OneClickSession` holds the live run outside the page, so leaving and coming back shows the
  same progress, and the button can't start a second run.
- After a run, the top bar and Pending Changes count are recomputed from the PC.

## Progress and cancelling

The progress view lists every step as completed, partly completed, failed, skipped or pending. **Stop after this
step** writes a cancel file (`Data/jobs/oneclick-<run>.cancel`) that the elevated worker checks between steps. The
step that is running always finishes; the rest are reported as cancelled. Declining the administrator prompt cancels
the run with nothing changed.

## Reports and history

Each run is saved as JSON under `Data/oneclick/runs/`, listed on the page, and added to History & Rollback (area
"One-Click Optimization"). The report shows each step's outcome, failed items, follow-ups (restarts, warnings) and
whether a restore point was made, and can be exported as text.

## Code

- `Amethyst.Core/OneClick/OneClickPlanner.cs`: turns detected state into steps and hand-offs. Pure: tested without a PC.
- `Amethyst.Core/OneClick/OneClickRun.cs`: the runner, run records, history and the text report.
- `Amethyst.Core/Elevation/Jobs.cs`, `JobRunner.cs`: `SequenceJob`.
- `Amethyst.Core/Tweaks/TweakSelection.cs`: the "recommended and not applied" rule, shared with the manual pages.
- `Amethyst.App/Pages/OneClickPage.cs`: the page and `OneClickSession`.
- Tests: `tests/Amethyst.Core.Tests/OneClickTests.cs`.
