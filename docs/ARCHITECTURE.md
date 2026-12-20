# Architecture

Amethyst Toolkit is a .NET 10 WPF app with no background components. It has two projects:

| Project | Role |
|---|---|
| `Amethyst.Core` | Everything that touches the system. No UI code. Fully covered by `tests/`. |
| `Amethyst.App` | The WPF interface. Pages call into Core and show results. |

Tweak and app definitions live in `definitions/` as JSON and are embedded in Core at build time, so the UI never hard-codes a tweak.

## Core modules

| Folder | What it does |
|---|---|
| `Infrastructure/` | Data paths, logging, operation history, process runner, admin detection, Windows version |
| `Registry/` | Typed registry read/write with snapshots. Each write returns the previous state, so it can be restored exactly, including "the value didn't exist" and "we created this key". |
| `Tweaks/` | Definition models, catalog loading and validation, the tweak engine (evaluate, apply, undo, verify) and the backup store |
| `Elevation/` | Admin jobs, the elevated worker, System Restore points, a few system commands (Explorer restart, startup toggles) |
| `Nvidia/` | NVAPI driver-settings (DRS) interop, the `.nip` reader/writer, applying and rolling back, the bundled and imported library |
| `Playbooks/` | `.apbx` archive reader, `playbook.conf` and YAML parser, executor with rollback, library and versions, GitHub update checks |
| `Updates/` | GitHub Releases client, app self-update (checksums, optional signature, portable zip) |
| `Network/` | Network Optimization: adapter/TCP/DNS snapshot, setting knowledge and profiles, validated apply with verify, run history and rollback, latency/DNS/MTU measurements and diagnostics classification. See [NETWORK.md](NETWORK.md). |
| `Power/`, `Startup/`, `SystemInfo/` | Power plans (powercfg), startup apps (same mechanism as Task Manager), hardware summary |
| `Navigation/` | `NavCatalog`: the sidebar's groups, pages, titles, icons, descriptions, search keywords and related-page links. See [Navigation](#navigation). |
| `Search/` | The in-memory index behind global search (Ctrl+K) |

## Navigation

The sidebar is built from `Amethyst.Core/Navigation/NavCatalog.cs`. It lists each page's key, title, icon, description and search keywords, the group it sits in, and up to three related pages. `MainWindow` binds each key to the page it opens, and fails at startup if a key has no page. App modules are added at run time, one page per definition in the `app` group. Tests in `NavigationTests.cs` check that:

- keys, titles and icons are unique
- every related link points to an existing page
- app modules don't collide with built-in pages

Groups are ordered by what you came to do. Within a group, pages go from checking, to changing, to undoing.

| Group | Pages, in order |
|---|---|
| OVERVIEW | Dashboard · System Information · History & Rollback |
| WINDOWS | Tweaks · Pending Changes · Applied Tweaks · Startup Apps · Power Plans |
| NETWORK | Network Diagnostics · Latency and Responsiveness · Network Stability · Network Profiles · DNS · TCP/IP · Network Adapter · Ethernet · Wi-Fi · Advanced Network Settings · Reset and Recovery |
| HARDWARE | NVIDIA Profiles · GPU Driver Debloat · BIOS Settings |
| DEBLOAT & APPS | Playbooks · one page per app module (Brave Browser) |
| Bottom of the sidebar | Settings · Updates · About |

Seamless movement between pages:

- **Same title everywhere.** A page's sidebar title and its header title are the same text. Each page has one name.
- **Group and related pages in the header.** `PageContext` puts the page's group name above its title and adds a **Related:** row of links under the description. For example, DNS links to Network Diagnostics and Latency. `Layout.Header` and the Tweaks page header both use it.
- **Search.** Global search (Ctrl+K) indexes every page with its group and keywords, so "cloudflare", "winsock" or "scewin" find the right page. Results show where the page lives, for example *Page · Network*.
- **One home per feature.** DNS servers are changed only on Network → DNS, which records each change and can undo it. The old DNS block on the Tweaks page's Network category, and the `setDns` worker command behind it, were removed. That category now keeps only Windows-wide network tweaks and links to DNS, TCP/IP and Network Profiles. *Flush the DNS cache* stays a maintenance action and is also on the DNS and Reset and Recovery pages.

To add a page, add it to `NavCatalog` (in the right group and position, with a unique icon) and give its key a factory in `MainWindow.PageFactories`. Use the same title in its `Layout.Page` call.

## How a tweak is applied

1. **Evaluate.** For every registry value the tweak touches, read the current value and compare it to the tweak's target. All match means *Applied*; some match means *Partial*. If the build is out of range or a required key is missing (such as a service that isn't installed), it's *Unavailable*.
2. **Back up.** Before the first write, the original values are stored in `backups/tweaks.json`. Reapplying never overwrites the original backup.
3. **Write.** If any write fails, the writes already made for that tweak are rolled back.
4. **Verify.** The tweak is evaluated again. Success is reported only if it now reads as Applied.
5. **Undo** restores the stored originals. If there is no backup (the tweak was applied by something else), the definition's `default` values are used.

Services are handled as registry writes to `HKLM\SYSTEM\CurrentControlSet\Services\<name>\Start`. That's what `sc config` does, and it makes services fully reversible through the same backup path.

## Elevation

The app runs as the normal user (`asInvoker`). When a change needs admin rights, the job is written to a JSON file and the app starts `AmethystToolkit.exe --worker <job.json>` with `runas`. Windows shows one UAC prompt, the worker runs the job, writes the result and exits. The worker remaps `HKCU` to `HKU\<your SID>`, so per-user settings still land on your account rather than the admin's. Cancelling UAC is reported as cancelled, not as a failure. If the app is already elevated, jobs run in-process.

Restore points are created through WMI (`SystemRestore.CreateRestorePoint`). The 24-hour creation throttle is lifted for the call and then restored. Success is confirmed by counting restore points before and after. If creation fails (for example because System Protection is off), you're asked whether to continue.

## NVIDIA profiles

`.nip` files are the XML that NVIDIA Profile Inspector exports (`ArrayOfProfile`). Instead of shelling out to Profile Inspector, which sets no exit codes and so can't report failures, Amethyst calls the same driver API Profile Inspector uses: NVAPI's DRS functions, loaded from `nvapi64.dll` through `nvapi_QueryInterface`.

- **Apply** merges, like Profile Inspector's import. Settings in the file are set; other settings in that profile are left alone. Before writing, the current value of each setting (or the fact that it wasn't user-set) is saved as a backup. After saving, the values are read back in a fresh session to verify them.
- **Rollback** restores each setting to its backed-up value, or deletes it so the driver default applies again, and removes profiles and applications that Amethyst created.

Limitations:
- Settings are matched by numeric ID. A setting the installed driver doesn't recognise is reported as failed rather than skipped silently.
- String settings longer than 2048 characters are rejected.

## Playbooks (.apbx)

See [APBX_PROFILES.md](APBX_PROFILES.md). In short: Amethyst reads the archive, shows options and actions, and runs the supported action types itself, recording rollback data for each run. It does **not** run as TrustedInstaller, so a playbook that depends on that may have actions that fail. Those failures are reported per action.

## Updates

- The app checks `GET https://api.github.com/repos/ItsVyruss/amethyst-toolkit/releases/latest` at launch (if enabled) and when you ask. Unauthenticated requests allow 60 per hour per IP; rate-limit responses are shown with their reset time.
- Downloads are only accepted over HTTPS from `github.com` and `*.githubusercontent.com`.
- `SHA256SUMS.txt` must be present and must list the asset. If the release has `SHA256SUMS.txt.sig` and the app has a signing public key built in, the signature must also verify. Anything that fails a check is deleted and never run.
- Releases ship only the portable zip. Copies installed by an older setup update from it too, without receiving
  `portable.txt`, so their data stays in `%LOCALAPPDATA%`. (If a release had a setup exe, they'd run it silently.)
- The app extracts the new version to a staging folder. The new exe waits for the old process to exit, copies itself over the old install, and relaunches.
- Nothing is installed without a click. "Skip this version" silences the launch reminder for that version.

## Data

| Build | Data folder |
|---|---|
| Installed | `%LOCALAPPDATA%\AmethystToolkit` |
| Portable (`portable.txt` next to the exe) | `.\Data` |
| Either, with `AMETHYST_DATA_DIR` set | that folder |

It contains `settings.json`, `history.json` (recent operations), `backups/`, `network/` (baseline, change runs, Custom profile), `nvidia/` (imported and unpacked bundled profiles, NVIDIA backups), `playbooks/` (original archives, extracted copies, run records), and `logs/`.

## Deliberately not supported

- Disabling Defender, the Firewall, SmartScreen or UAC, and blocking Windows Update.
- Deleting services (playbook `service` actions with `operation: delete` are refused).
- Running anything as TrustedInstaller.
- Downloading NVIDIA profiles from anywhere. They only arrive with app releases or by your own import.
- Background update checks or scheduled tasks.
