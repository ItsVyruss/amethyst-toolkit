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
| `Library/` | The taxonomy, tags, automatic categorization, the tool list, filters and sorting, favorites and collections. See [Categories](#categories). |
| `Tweaks/` | Definition models, catalog loading and validation, the tweak engine (evaluate, apply, undo, verify) and the backup store |
| `Elevation/` | Admin jobs, the elevated worker, System Restore points, a few system commands (Explorer restart, startup toggles) |
| `Nvidia/` | NVAPI driver-settings (DRS) interop, the `.nip` reader/writer, applying and rolling back, the bundled and imported library |
| `Vrr/` | G-SYNC and VRR driver settings: the list of settings, the frame doubling rule, finding the card's driver key, driver checks, apply, restore and driver restart. See [GSYNC.md](GSYNC.md). |
| `Hardware/` | The Hardware pages: SMBIOS, EDID, DXGI and NVAPI readers, and the builders that turn them into labelled facts. See [Hardware and Drivers](DRIVERS.md). |
| `Gpu/` | GPU software scan and debloat, driver releases, NVIDIA Driver Builder, installing, driver backups. Everything that changes a driver goes through `IDriverSystem`, so tests use a made-up Windows. |
| `Playbooks/` | `.apbx` archive reader, `playbook.conf` and YAML parser, executor with rollback, library and versions, GitHub update checks |
| `Updates/` | GitHub Releases client, app self-update (checksums, optional signature, portable zip) |
| `Network/` | Network pages: adapter/TCP/DNS snapshot, setting knowledge and profiles, validated apply with verify, run history and rollback, latency/DNS/MTU measurements and diagnostics classification. See [NETWORK.md](NETWORK.md). |
| `Power/`, `Startup/`, `SystemInfo/` | Power plans (powercfg), startup apps (same mechanism as Task Manager), hardware summary, connected devices and drivers, virtualization and optional Windows features (all read-only except plans and startup) |
| `Benchmark/` | Benchmark Lab: workloads, each run in a process of its own (`BenchProcess`), sensors, sessions, statistics and exports. See [Benchmark Lab](BENCHMARK_LAB.md). |
| `Checkup/` | PC Checker: reads the PC (`SystemReader`), compares it with a playbook (`PlaybookVerifier`) and with checks of its own (`SystemChecks`), scores it, repairs single playbook entries with a backup, and builds the Master Profile. See [PC Checker](PC_CHECKER.md). |
| `Navigation/` | `NavCatalog`: the sidebar's areas, pages, titles, icons, descriptions, search keywords and related-page links. See [Navigation](#navigation). |
| `Services/` | Service list, the allow list of services that may be changed, start-type changes through the service control manager, saved originals |
| `Diagnostics/` | Health checks, before/after snapshots, live resource and process readings, Gaming Mode detection |
| `Search/` | The in-memory index behind global search (Ctrl+K), with related terms, corrections and suggestions |

## Navigation

The sidebar is built from `Amethyst.Core/Navigation/NavCatalog.cs`. It lists six categories (`NavGroup`), the entries in each (`NavArea`), and for every page its key, title, description, search keywords and up to three related pages. `MainWindow` binds each key to the page it opens, and fails at startup if a key has no page. A page with `Requires` is left out on PCs without that hardware. App modules are added at run time, one page per definition in the `app` group. Tests in `NavigationTests.cs` check that:

- keys, titles and icons are unique
- every entry is in one category, and every tweak category has exactly one page
- every related link points to an existing page in another entry
- app modules don't collide with built-in pages

Categories fold, and which ones are open is remembered (`AppSettings.OpenGroups`). A folded category opens while the current page is in it. Collapsed (Ctrl+B), the sidebar shows one icon per category, and a click lists its entries beside the icon. The top bar shows where the page is, with back and forward; an entry with more than one page shows its pages there as tabs.

| Category | Entry | Pages, in order |
|---|---|---|
| Home | Dashboard | Dashboard |
| | PC Checker | Results · Playbook entries |
| Optimization | Windows Optimizer | Overview · All tweaks · Pending · Applied · Favorites |
| | Master Profile, Playbooks | One page each |
| | Explorer and System, Privacy | The category's list |
| | Debloat | One page per app module (Brave) · Installed apps |
| | Services | All services · Tweaks and tools |
| | Startup Apps, Scheduled Tasks | One page each |
| | Storage Cleanup | Storage use · Cleanup actions |
| | Network Optimizer | Settings · Profiles · DNS · TCP/IP · Adapter · Ethernet · Wi-Fi · Advanced · Recovery |
| | Windows Features | Status · Tools |
| Hardware | Hardware Intelligence | Overview · CPU · GPU · Memory · Motherboard · Storage · Network · System · Devices |
| | Component and Device Tools | Component tools · Device settings |
| | CPU and Power | Power plans · Tools |
| | GPU Driver Manager | Driver Center · Driver Builder · Driver debloat |
| | Storage Health, BIOS Optimizer | One page each |
| Gaming | Gaming Optimizer | The category's list |
| | NVIDIA | NVIDIA Profiles · G-SYNC & VRR (NVIDIA cards only) |
| Performance | Benchmark Lab | Overview · CPU · GPU · Memory · Storage · Gaming · Responsiveness · Comparisons · History |
| | Performance Monitor | Resources · Processes |
| | Before and After | Before and After |
| | Network Diagnostics | Connection · Latency · Stability |
| Management | Backups, History and Rollback, Profiles, Windows Update Status | One page each |
| | Windows Repair | The category's list |
| Settings (bottom) | Settings | General · Appearance · Updates · Advanced · About |

Seamless movement between pages:

- **Same title everywhere.** A page's sidebar title and its header title are the same text. Each page has one name.
- **Related pages in the header.** `PageContext` adds a **See also** row of links under the description. For example, DNS links to Network Diagnostics.
- **Search.** Global search (Ctrl+K) indexes every page with its group and keywords, so "cloudflare", "winsock" or "scewin" find the right page. Results show where the page lives, for example *Page · Optimization › Network Optimizer*.
- **One home per feature.** DNS servers are changed only on Network → DNS, which records each change and can undo it. The Network category lists the Windows-wide network tweaks and links to the pages for the rest.

To add a page, add it to `NavCatalog` (in the right entry, or a new entry in the right category, with a unique icon) and give its key a factory in `MainWindow.PageFactories`. Use the same title in its `Layout.Page` call.

## Categories

Every tweak and every tool is a `LibraryEntry` with one main place, optional extra places and tags. All lists (a category, All tweaks, Pending, Applied, Favorites, an app's page) are the same page over the same entries, so nothing is defined twice.

- **Taxonomy** (`Library/Taxonomy.cs`): the categories and subcategories, as paths such as `performance/gpu/driver`. Titles, icons and descriptions are written once, here.
- **Tools** (`Library/ToolCatalog.cs`): Amethyst's own pages, Windows Settings pages and Windows tools, for work that isn't an on/off switch. Windows tools are started by their full path in System32.
- **Categorizer** (`Library/Categorizer.cs`): reads a tweak's id, text, registry paths and services, and works out place, tags and a confidence. A definition's own `place` wins. Below the threshold a tweak goes to **Unsorted**, which the app only shows when something is in it. A test fails while a shipped tweak is unsorted, or sits somewhere the categorizer clearly disagrees with.
- **Duplicates**: the catalog refuses repeated ids, repeated names and two offered tweaks that write the same registry value.
- **Lists** are flat and virtualized: only the rows on screen exist. The search index is built when search first opens and dropped on the next page change.

### Moving from 0.5.0

No tweak id, page key, profile id or file format changed, so settings, backups, history and exported profiles from 0.5.0 load as they are. `tests/…/TestData/tweak-ids-0.5.0.txt` lists the 78 ids and a test checks that each still exists. What moved is only where things are shown:

| 0.5.0 | Now |
|---|---|
| Windows Optimization | Windows Optimizer › All tweaks, and each category |
| Network Optimization | Optimization › Network Optimizer |
| GPU and Drivers, BIOS Settings | Hardware › GPU Driver Manager and BIOS Optimizer, Gaming › NVIDIA |
| Services | Optimization › Services |
| Startup Apps | Optimization › Startup Apps |
| Power Plans | Hardware › CPU and Power |
| Playbooks and Apps | Optimization › Playbooks and Debloat |
| Backups and Rollback | Management › Backups, History and Rollback |
| Profile *Recommended* (`recommended`) | *Amethyst Default* |
| Profile *Gaming* (`gaming`) | *Amethyst Gaming* (*Amethyst Competitive* in 0.6 and 0.7) |
| Profile *Low Background Activity* (`low-background`) | *Amethyst Low Background* (*Amethyst Minimal Idle* in 0.6 and 0.7) |

## How a tweak is applied

1. **Evaluate.** For every registry value the tweak touches, read the current value and compare it to the tweak's target. All match means *Applied*; some match means *Partial*. If the build is out of range or a required key is missing (such as a service that isn't installed), it's *Unavailable*.
2. **Back up.** Before the first write, the original values are stored in `backups/tweaks.json` and flushed to disk. If that fails, nothing is changed. Reapplying never overwrites the original backup.
3. **Write.** If any write fails, the writes already made for that tweak are rolled back.
4. **Verify.** The tweak is evaluated again. Success is reported only if it now reads as Applied.
5. **Undo** restores the stored originals. If there is no backup (the tweak was applied by something else), the definition's `default` values are used.

Services are handled as registry writes to `HKLM\SYSTEM\CurrentControlSet\Services\<name>\Start`. That's what `sc config` does, and it makes services fully reversible through the same backup path.

## Services

`ServiceCatalog` decides what may be changed. Windows services are locked unless they are on a short allow list, each with what stops working without it. Services from other programs can be changed, with a caution; security, driver and hardware-support names are locked too. The elevated worker checks the same list again, so a job file can't get around it. Only the start type changes: Amethyst never stops, starts or deletes a service. The original start type is saved first in `backups/services.json`.

## Profiles and backups

- A **profile** is a named list of tweak ids. Applying one turns on what it lists; it only undoes other tweaks if you ask. *Windows Default* undoes every tweak from its backup. Imported files are checked: unknown and retired ids are dropped and named.
- A **backup** keeps each original value with its path, the intended value, the time, the app version and the Windows build. The first original is never overwritten. If there is no backup, the app says that undo will use the Windows default instead.
- **Export and import** use one JSON file. On import, each value must be one that its tweak writes, and an original already on this PC is kept.

## Idle use and Gaming Mode

Benchmark Lab reads sensors once a second, only while a benchmark you started is running. There is no service, tray icon, scheduled task or timer that runs while the app is idle. One timer runs once after a page change, to give memory back. The two Performance Monitor pages read every 2 and 4 seconds while they are on screen and Amethyst is the active window; leaving the page stops the timer, closes the counters and drops the readings. (The Resource Monitor has a checkbox to keep reading behind another window.) In the background the process asks Windows for efficiency mode (EcoQoS).

Gaming Mode postpones launch checks while a full-screen app runs, and refuses to install updates until it closes. It asks Windows one question (`SHQueryUserNotificationState`) at the moment Amethyst is about to do something. It doesn't look at, open or change any other process, including its priority.

Measured on 21 December 2026 with a release build of 0.5.0, minimised, over 30 seconds: 0 ms of processor time, 77 MB private memory, no child processes. This is one run on one PC.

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

## Hardware readings

The graphics card's temperature and fan speed come from the interface Task Manager uses (`D3DKMTQueryAdapterInfo`, `KMTQAITYPE_ADAPTERPERFDATA`). NVMe temperature comes from the drive's own health log. Anything a driver doesn't report is left out. Processor temperature isn't shown: Windows has no reliable source for it, and reading it directly takes a kernel driver, which Amethyst doesn't install.

## Playbooks (.apbx)

See [APBX_PROFILES.md](APBX_PROFILES.md). In short: Amethyst reads the archive, shows options and actions, and runs the supported action types itself, recording rollback data for each run. Each original value goes to a journal (`runs/<id>.journal`) before it is changed, and the run is saved as a whole at the end. If Amethyst or Windows stops in between, the next start turns the journal into a run marked as interrupted, which can be rolled back like any other. It does **not** run as TrustedInstaller, so a playbook that depends on that may have actions that fail. Those failures are reported per action.

## Updates

- The app checks `GET https://api.github.com/repos/ItsVyruss/amethyst-toolkit/releases/latest` at launch (if enabled) and when you ask. Unauthenticated requests allow 60 per hour per IP; rate-limit responses are shown with their reset time.
- Downloads are only accepted over HTTPS from `github.com` and `*.githubusercontent.com`.
- `SHA256SUMS.txt` must be present and must list the asset. If the release has `SHA256SUMS.txt.sig` and the app has a signing public key built in, the signature must also verify. Anything that fails a check is deleted and never run.
- Releases ship only the portable zip. Copies installed by an older setup update from it too, without receiving
  `portable.txt`, so their data stays in `%LOCALAPPDATA%`. (If a release had a setup exe, they'd run it silently.)
- The app extracts the new version to a staging folder. The new exe waits for the old process to exit, copies itself over the old install, and relaunches.
- Nothing is installed without a click. "Skip this version" silences the launch reminder for that version.

## Stored files

- Files are written to a temporary file, flushed to disk and then moved over the old one.
- A file that can't be parsed is copied aside as `name.corrupt-<time>` before anything replaces it.
- A backup or settings file that exists but can't be read (locked, for example) is an error, never "empty", so it can't be overwritten with nothing.
- The app and the elevated worker take a short-lived `.lock` file around each read-change-save, so neither loses the other's change.

## Starting other programs

- A program given by name only is resolved by `SystemPaths`: Windows' folders first, then absolute `PATH` entries. The app's own folder and the current folder are never searched, and Windows DLLs load from System32 only. A file planted next to a portable copy is therefore not run or loaded.
- A BIOS write is a transaction: fresh read, comparison with the preview, backup, checked import, read-back. See [BIOS Optimizer](BIOS_OPTIMIZER.md).
- SCEWIN and driver setups are held open against changes from before their signature is checked until they have finished. SCEWIN runs from a copy in a folder only administrators can write in.

## Data

| Build | Data folder |
|---|---|
| Installed | `%LOCALAPPDATA%\AmethystToolkit` |
| Portable (`portable.txt` next to the exe) | `.\Data` |
| Either, with `AMETHYST_DATA_DIR` set | that folder |

It contains `settings.json`, `library.json` (favorites, collections, recently used, recent searches, when each profile was last applied), `history.json` (recent operations), `backups/`, `network/` (baseline, change runs, Custom profile), `nvidia/` (imported and unpacked bundled profiles, NVIDIA backups), `gsync/` (driver setting backups, last seen driver), `gpu/` (driver downloads, unpacked packages, Driver Builder sources and builds, driver backups), `playbooks/` (original archives, extracted copies, run records), and `logs/`.

## Deliberately not supported

- Disabling Defender, the Firewall, SmartScreen or UAC, and blocking Windows Update.
- Deleting services (playbook `service` actions with `operation: delete` are refused).
- Running anything as TrustedInstaller.
- Downloading NVIDIA profiles from anywhere. They only arrive with app releases or by your own import.
- Background update checks or scheduled tasks.
