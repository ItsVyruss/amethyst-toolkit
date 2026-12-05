# Amethyst Toolkit: stability audit log

Overnight audit, started 2026-12-04 22:45 EST. Deadline 2026-12-05 07:00 Eastern.

**Where it stopped:** static review of every component finished at about 22:55 EST. The work did **not** continue to the
deadline. What's left is building, running the tests and testing on a VM or hardware, and all of that needs either
permission to push a branch to GitHub's runner or a Windows VM. More static passes over the same code would add little.

## Build and test result
Branch `audit/stability-fixes` (commit 40f77a4) was built on GitHub's hosted Windows runner (Test build workflow,
[run 47475848710](https://github.com/ItsVyruss/amethyst-toolkit/actions/runs/47475848710)), with nothing run on the
owner's PC:
- Compiles with no errors or warnings in the log.
- **76/76 unit tests pass**, including the 2 new regression tests.
- Publish, the portable zip and the installer all build.

This confirms the changes compile and the existing behaviour covered by tests still holds. It does **not** test the
fixes that need Windows or hardware (fixes 1, 2, 5 and 6); see the work queue.

## Ground rules for this run

- **Nothing from this project is executed on the owner's PC.** That includes the app, the installer, scripts and tests,
  and also `dotnet build`, because a build runs project build logic. No isolated Windows VM or Sandbox is available to
  Claude here, so this run is **static review and source edits only**.
- **No pushes and no releases without explicit authorization.** Changes stay uncommitted in the working tree.
- Earlier in the session (before this run), a build of commit 726d947 (v0.1.7) ran on GitHub's hosted Windows runner:
  0 warnings, 74/74 unit tests passing. Changes made in this run have **not** been compiled.

## Status

| Area | Status |
| --- | --- |
| Playbook import and extraction | Static review only |
| Playbook executor (apply, rollback, check) | Static review only, fixes pending a build |
| Admin worker (job runner) | Static review only, fix pending a build |
| NVIDIA | Static review only, fixes pending a build; requires hardware testing |
| BIOS / SCEWIN | Static review only, small fixes pending a build; requires hardware testing |
| System commands, startup, DNS, power | Static review only |
| Updater, installer, packaging | Static review only |
| Changes from earlier tonight (progress bar, restore point prompt) | Queued for re-review |

## Issues found in this run

### 1. Playbook rollback hangs when the run touched a scheduled task (high)
- **Where:** `JobRunner.WorkerMainAsync`, `PlaybookExecutor.Rollback`.
- **Root cause:** the admin worker awaited `JobRunner.RunAsync` on the WPF UI thread. Rollback is synchronous and blocks on
  `ProcessRunner.RunAsync(...).GetAwaiter().GetResult()` for `schtasks`. Inside, `await process.WaitForExitAsync` resumes
  on the captured UI context, which is the thread that's blocked. The result is a deadlock: the worker never exits and
  the app waits forever. When the app itself already runs as admin, the same code runs on the thread pool, which hid
  the bug.
- **Fix:**
  - The worker runs the job with `Task.Run`, the same as the in-process path, so every job runs on the thread pool
    either way.
  - `ProcessRunner` awaits with `ConfigureAwait(false)` as a second safeguard.
- **Files:** `src/Amethyst.Core/Elevation/JobRunner.cs`, `src/Amethyst.Core/Infrastructure/ProcessRunner.cs`.
- **Verification:**
  - Static: Core has no UI-thread dependencies (no `System.Windows` use), and every job already ran on the thread pool
    when the app was elevated.
  - **Requires a Windows VM** to confirm a rollback that includes a scheduled task now finishes.

### 2. `taskKill` reported "Was not running" for every failure (medium)
- **Where:** `PlaybookExecutor.RunAction`, `taskKill`.
- **Root cause:** any non-zero exit code from `taskkill` was treated as "not running", so "Access is denied" showed as a
  success.
- **Fix:**
  - Exit code 128 (no such process) means "Was not running".
  - Any other failure fails the action with taskkill's own message.
- **Verification:** static only. Requires a Windows VM.

### 3. A quote in a scheduled-task path or process name broke the command line (low; playbooks are trusted)
- **Fix:** those values are rejected if they contain `"`.

### 4. A temp XML file could be left behind when re-creating a deleted task failed, and processes started with `wait: false` weren't disposed (low)
- **Fix:** the file is deleted in `finally`, and the process handle is disposed.

### 5. NVIDIA: a setting listed twice in a .nip broke rollback for that setting (medium)
- **Where:** `NvidiaApplier.Apply` and `Rollback`.
- **Root cause:** each listed setting was backed up as it was applied. The second copy of a duplicated setting was
  read after the first write, so the backup recorded Amethyst's own value as the "original". Rollback then restored
  that value last.
- **Fix:**
  - A setting is backed up once.
  - Rollback restores newest-first, so older backups that already contain duplicates also end on the true original.
- **Verification:** static only. **Requires hardware testing** (an NVIDIA GPU).

### 6. NVIDIA rollback reported success without checking (medium)
- **Root cause:** rollback reported "Restored N setting(s)" once the driver calls returned, without reading anything
  back.
- **Fix:** after saving, a fresh driver session reads every restored setting back:
  - a user value must match the backed-up value;
  - a setting that was at the driver default must no longer hold a user value;
  - a profile Amethyst created must be gone.

  Anything else is reported as "Not restored: …", and the backup is not marked as rolled back. This check is
  read-only.
- **Verification:** static only. **Requires hardware testing.**

### 7. SCEWIN signature failure shown as "needs administrator rights" (low)
- **Root cause:** the code threw `UnauthorizedAccessException`, which `TweakEngine.Friendly` rewrites as an access-denied
  message.
- **Fix:** it now throws `InvalidOperationException`, so the real reason ("not signed by AMI") is shown.

### 8. BIOS read-back compared numbers as text (low)
- **Fix:** `NvramScript.Holds` also compares numeric settings as numbers, so a read-back like "016" matches 16.
  The check is read-only; nothing that writes the BIOS changed.

### 9. Playbook entry saves could overwrite newer data, or bring back a removed playbook (medium)
- **Where:** `PlaybookUpdates.CheckAsync` (runs at launch, over the network), `PlaybookExecutor.ApplyAsync` (can run for
  minutes), and version switching.
- **Root cause:** each saved a whole copy of the entry read earlier. Option choices or turned-off actions changed
  meanwhile were silently reverted, and a playbook removed during a check was added back.
- **Fix:** a new `PlaybookLibrary.Update(id, change)` re-reads the stored entry under the lock and changes only its own
  fields. It does nothing if the playbook no longer exists.
- **Verification:**
  - Static: the existing `PlaybookUpdateTests` all use stored entries and check the returned entry, which this keeps
    working.
  - Needs a build and test run.

## Security findings (not changed)
- **No release signing key is set.** `AppInfo.ReleaseSigningPublicKey` is empty, so updates are protected by the HTTPS
  download plus `SHA256SUMS.txt` from the same release. That catches corruption and tampering in transit, not a
  compromised GitHub account. To fix: generate a key with `ReleaseTool keygen`, store the private key as the
  `AMETHYST_SIGNING_KEY` repository secret, and put the public key in `AppInfo`. This is the owner's decision, so it
  wasn't changed.
- **The admin worker reads its job from the user-writable data folder.** It also runs playbook executables from the
  user's extracted copy. A program already running as the same user could swap a file between the app writing it
  and the worker reading it. Windows doesn't treat UAC as a security boundary, but this still lets same-user malware
  piggyback on a UAC prompt the user approved for something else. A proper fix needs folders with protected
  permissions, which is too large a change to make untested.
- **Untrusted inputs reviewed and found safe:**
  - `.apbx` extraction refuses entries that would land outside its folder.
  - `.nip` XML has DTDs and external resolution disabled, so it isn't open to XXE.
  - DNS addresses are validated as IPv4.
  - SCEWIN runs only if AMI's Authenticode signature is valid, and it is checked again on the copy that runs.
  - Downloads are restricted to GitHub hosts over HTTPS.

## Reviewed, no change needed
- `ApbxArchive.Extract`: refuses entries whose path would land outside the extraction folder ("zip slip"), and requires
  `playbook.conf`.
- `PlaybookLibrary.Import`: a hash check catches duplicate files, and a different file under an existing version is
  refused. Imports go to a staging folder first and are moved into place.
- `RegistryAccess.DeleteKeyTree`: a missing key is a no-op, so retrying a partly failed rollback is safe.
- BIOS (`BiosOperations`, `Scewin`, `NvramScript`):
  - Every apply reads the settings fresh, refuses to write if the BIOS layout changed (HIICrc32), backs up first and
    reads back afterwards.
  - Only the chosen lines of the script are edited.
  - Restoring a backup goes through the same reviewed diff.
  - **Not fixed, needs hardware:** if a dump lists the same setting twice, only the first copy is edited. SCEWIN may
    apply the unchanged second copy. The read-back then honestly reports "Not written", so it's safe, but fixing it
    blind on firmware code isn't.
- `SystemCommands`, `StartupManager`, `DnsService`, `PowerService`, `Maintenance`: arguments are validated, and the
  cleanup skips files in use and never follows junctions.
  - Edge case, not changed: "Restart Explorer" starts `explorer.exe` from Amethyst's own process. If the user chose to
    run Amethyst as administrator, the new shell could run elevated. The app runs as the current user and installs
    per-user, so this only happens when the user explicitly elevates it.
  - Power: processor limits are set for "plugged in" only, not battery.
- Updater:
  - It verifies the SHA-256 (and the GitHub digest) before running or extracting anything.
  - It checks the install folder is writable before a portable update.
  - The installer is launched with `/VERYSILENT /CLOSEAPPLICATIONS`.
- `MainWindow` startup: update checks catch their own errors, so being offline at launch shows no error dialog.

## Re-review of earlier changes tonight (progress bar, restore point prompt)
- **Progress polling:** on cancellation the loop can't spin, because `Task.WhenAny` returns the already-finished exit
  task first. A progress file caught mid-replace reads as null and is skipped. Late reports after the card is hidden
  are ignored.
- **Restore point timeout:** the registry frequency value is put back in `finally` even when Windows hasn't answered.
  Windows keeps creating the point in the background. The existing "continue without a restore point?" prompt then
  appears, and nothing has been changed by that point.
- **Create / Skip / Cancel dialog:** Esc, the window's close button and Cancel all cancel. Enter chooses Create.
- No defects found.

## Tests added (not run, per the no-execution rule)
- `tests/Amethyst.Core.Tests/AuditFixTests.cs`:
  - A BIOS number read back with leading zeros counts as written (fix 8).
  - `PlaybookLibrary.Update` keeps newer changes and never brings back a removed playbook (fix 9).

## Compile review (no build possible)
Every changed line was read for compile errors:
- **Lambda parameter names** don't clash with any local in their methods.
- **Definite assignment** in the rollback `try`/`finally` holds.
- **The `NvramScript.Holds` expression** parses as intended (`||` binds tighter than `?:`).
- **The NVIDIA tuple and dictionary patterns** match forms the existing code already compiles.

**The first build will be the real check.**

## Second pass, no change needed
- `RegistryAccess`:
  - Values are captured before every write.
  - Keys Amethyst created are removed on undo once they're empty.
  - When running as admin, HKCU is redirected to the signed-in user's own hive.
  - Edge case: HKCR writes from the admin worker are not redirected.
- **Tweak definitions:** the "Windows default" values used for undo without a backup match the standard values. One
  edge case: undoing the classic context menu tweak without a backup deletes the value but leaves the
  `InprocServer32` key, which may keep the classic menu. **Requires a Windows VM.**
- **BIOS presets:** a setting is matched by name to every copy in the BIOS. This is on purpose, since AMI repeats
  some settings per memory channel, and each copy is shown in the review before anything is written.
- **BIOS page apply flow:**
  - The confirmation requires ticking an acknowledgement box.
  - High-risk changes are listed first, with guidance on clearing CMOS.
  - The page is locked while SCEWIN runs.

## Work queue / next actions
1. ~~Build and run the tests~~: done, 76/76 passing (see above).
2. In a Windows VM, check:
   - a playbook rollback that includes a scheduled task finishes (fix 1);
   - `taskKill` against a protected process now reports a failure (fix 2).
3. On NVIDIA hardware, check apply and rollback, including the new rollback read-back (fixes 5 and 6).
4. Decide on release signing (see Security findings).
