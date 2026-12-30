# Amethyst Toolkit: stability audit log

Overnight audit, started 2026-12-04 22:45 EST. Deadline 2026-12-05 07:00 Eastern.

**Where it stopped:** static review of every component finished at about 22:55 EST. The work did **not** continue to the
deadline. What's left is building, running the tests and testing on a VM or hardware, and all of that needs either
permission to push a branch to GitHub's runner or a Windows VM. More static passes over the same code would add little.

## Engineering overhaul, 2026-12-30

Branch `feature/engineering-overhaul`, on top of 0.8.0. Regression tests are in `ReliabilityTests.cs`.

| Problem | Fix | How it was checked |
| --- | --- | --- |
| A tweak's original values were saved after the values were changed, so a crash in between lost them | Saved and flushed first; if that fails nothing is changed | Unit test |
| A playbook run was saved only at its end, so a crash lost every original value | Journal written before each change, recovered on the next start | Unit test, and a real process killed after 1,001 changes: all recovered and rolled back |
| A locked backup, service or playbook index file was read as empty and then overwritten | Waits, then reports an error and leaves the file alone | Unit test |
| The app and the elevated worker could overwrite each other's changes to the same file | Lock file around each change | Unit test (parallel writers) |
| `schtasks`, `powershell`, `netsh` and others were started by name, so a file with that name next to a portable copy could run, also with administrator rights | Resolved to Windows' own folder; DLLs from System32 only | Unit test |
| SCEWIN and driver setups could be swapped between the signature check and the start | Program files held open; SCEWIN's work folder is writable by administrators only | Unit test for the hold; **the elevated run is not tested** |
| Binary values in `.nip` files were treated as hexadecimal; Profile Inspector uses base64 | Reads both, writes base64 | Unit test; format confirmed in Profile Inspector's source |
| Comparing a `.nip` file that lists a profile twice crashed | The later one counts | Unit test |
| NVIDIA backups were written after the driver settings were saved | Written before | Static review; **not run on the driver** |
| A finished but unrenamed driver download failed for ever (HTTP 416) | Starts over | Static review |
| The Graphics page crashed while the elevated worker was running | Shown as busy | Static review |
| "Access denied" was recognised in English only, and console output was read in the wrong code page | Windows' own text and the PC's code page | Unit test on an English PC |
| A disabled trigger made a scheduled task look disabled | Reads the task's own setting | Unit test |
| Rolling back a created registry key deleted what others had stored in it since | Only an empty key is removed | Unit test |
| Reading a value listed every name in its key: milliseconds in large keys | Direct lookup. 1,000 journaled changes in one key: 8.4 s to 0.56 s | Measured; 887 scan entries identical to 0.8.0 |
| Memory from a scan was kept until the next page change | Given back when the scan ends: 214 MB to 188 MB | Measured against 0.8.0, 2 runs each |
| Tests without their own data folder used the real one of an installed Amethyst | Every test run gets a temporary folder | Module initializer |

Tried and left out: a smaller .NET allocation budget (`System.GC.Gen0Size`). .NET ignores it when set by the app itself.

**Still needs a test PC:** any elevated job end to end, a SCEWIN import, a driver installation, and applying and rolling back a full playbook.

## Build and test result
Branch `audit/stability-fixes` (commit 40f77a4) was built on GitHub's hosted Windows runner (Test build workflow,
[run 47475848710](https://github.com/ItsVyruss/amethyst-toolkit/actions/runs/47475848710)), with nothing run on the
owner's PC:
- Compiles with no errors or warnings in the log.
- **76/76 unit tests pass**, including the 2 new regression tests.
- Publish, the portable zip and the installer all build.

This confirms the changes compile and the existing behaviour covered by tests still holds. It does **not** test the
fixes that need Windows or hardware (fixes 1, 2, 5 and 6); see the work queue.

## Follow-up, 2026-12-05: remaining items fixed
The owner asked for every remaining item to be fixed and pushed. These are on `audit/stability-fixes` (PR #1). As
before, nothing ran on the owner's PC. Commit 1aabf94 was built on GitHub's runner
([run 47537219916](https://github.com/ItsVyruss/amethyst-toolkit/actions/runs/47537219916)): no compiler errors or
warnings, **85/85 tests pass** (76 before plus 9 new test cases; the commit message says 10, which was a miscount).

| # | Item | Fix | Status |
| --- | --- | --- | --- |
| 10 | Admin worker job file could be swapped between write and read (same-user TOCTOU) | The app passes the job's SHA-256 on the worker's command line (`--worker file --sha256 HEX`). The worker reads the file once, refuses it if the hash doesn't match or is missing, and parses exactly the bytes it checked. | Unit-tested (hash check); requires Windows VM testing (end to end) |
| 11 | BIOS setting listed twice: only the first copy was edited | `NvramScript.Apply` edits every block with the same key and name, after checking the value fits all of them (all or none). `Holds` requires every copy to hold it. A change that no longer fits is now reported as not applied instead of aborting the whole apply. | Unit-tested; requires hardware testing |
| 12 | Classic context menu: undo without a backup left the `{86ca1aa0…}` key, which can keep the classic menu | New optional `removeKeyIfEmpty` on a registry change: on undo without a backup, the named key is deleted once no value is left anywhere under it. Used by the classic context menu tweak. | Unit-tested; requires Windows VM testing (menu behaviour) |
| 13 | "Restart Explorer" from an Amethyst run as administrator could start an elevated shell | When elevated, Amethyst no longer starts `explorer.exe` itself. It waits up to 8 s for Windows to restart the shell (AutoRestartShell), then tries a one-off scheduled task with limited rights, which is deleted afterwards. Only if both fail does it start Explorer directly, and it then says the shell may be elevated. | Static review only; requires Windows VM testing |
| 14 | HKCR writes from the admin worker went to the administrator's classes when a standard user elevated with another account | When the job's user differs from the account the worker runs as, HKCR is resolved as the user sees it: their own `HKU\{sid}_Classes` key if it exists, otherwise `HKLM\SOFTWARE\Classes`. Same-account elevation is unchanged (it already merged the right user's classes). | Static review only; requires Windows VM testing with two accounts |
| 15 | Processor limits were set for plugged in only | On PCs with a battery, the Power page shows separate on-battery sliders and sets the DC values too (`powercfg /setdcvalueindex`). Desktops are unchanged. The range rules moved into `PowerService.ClampLimits`. | Unit-tested (range rules); requires hardware testing (laptop) |

**Not fixed: release signing.** The code already supports signed releases. What's missing is a key, and creating it
means choosing who holds the private key and storing it as the `AMETHYST_SIGNING_KEY` repository secret. That's the
owner's call and can't be undone quietly: once the public key ships in `AppInfo`, every later release must be signed
or updates stop working. Steps are under Security findings.

**Why this doesn't go further on the job file:** the app installs per user, so a program running as the same user can
already change Amethyst's own files, and the playbook files the worker runs. The hash check closes the window between
writing and reading the job. Fully protecting the rest would mean installing to Program Files, which is a bigger
change for the owner to decide.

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
- **The admin worker reads its job from the user-writable data folder.** (Job file now hash-checked: fix 10.) It also runs playbook executables from the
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
  - **Fixed later (fix 11):** if a dump lists the same setting twice, only the first copy is edited. SCEWIN may
    apply the unchanged second copy. The read-back then honestly reports "Not written", so it's safe, but fixing it
    blind on firmware code isn't.
- `SystemCommands`, `StartupManager`, `DnsService`, `PowerService`, `Maintenance`: arguments are validated, and the
  cleanup skips files in use and never follows junctions.
  - Edge case, fixed later (fix 13): "Restart Explorer" starts `explorer.exe` from Amethyst's own process. If the user chose to
    run Amethyst as administrator, the new shell could run elevated. The app runs as the current user and installs
    per-user, so this only happens when the user explicitly elevates it.
  - Power: processor limits are set for "plugged in" only, not battery. Fixed later (fix 15).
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
  - Edge case: HKCR writes from the admin worker are not redirected. Fixed later (fix 14).
- **Tweak definitions:** the "Windows default" values used for undo without a backup match the standard values. One
  edge case (fixed later, fix 12): undoing the classic context menu tweak without a backup deletes the value but leaves the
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
5. In a Windows VM, also check the follow-up fixes:
   - any admin job (a tweak that needs admin) still runs, which shows the job hash check works end to end (fix 10);
   - undo the classic context menu tweak after deleting its backup, then restart Explorer: the new menu is back (fix 12);
   - run Amethyst as administrator and use Restart Explorer: the new shell is not elevated, which you can check in Task Manager's "Elevated" column (fix 13);
   - as a standard user elevating with another account, apply a playbook that writes HKCR (fix 14).
6. On a laptop, set on-battery processor limits and confirm them in `powercfg /q` (fix 15).
7. On a board whose SCEWIN dump repeats a setting, apply a change to it (fix 11).
