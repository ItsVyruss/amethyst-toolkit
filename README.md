# Amethyst Toolkit

A free, open-source Windows settings, maintenance and repair utility from [Amethyst OC](https://amethystoc.net).
Open it, make the changes you want, close it. Nothing keeps running in the background.

- **PC Checker**: one button reads this PC and compares it with the Amethyst OS playbook, entry by entry, and with documented BIOS values. It shows what is applied, missing, set differently, unsupported or impossible to verify, and changes only what you tick. See [PC Checker](docs/PC_CHECKER.md).
- **Master Profile**: every built-in profile merged into one that fits this PC's hardware, with a one-click restore. No overclocking, undervolting or BIOS settings.
- **Tweaks**: every setting in one library with 12 categories: system, hardware, gaming, network, services, cleanup, privacy, power, devices, Windows features, repair and apps. Filter, sort, star or group settings into your own collections.
- **Windows settings**: privacy, Explorer, taskbar, input, Windows Update and maintenance. Every tweak shows how it works, what to expect, its source, its risk, its current state and how to undo it. Each one was [audited](docs/TWEAK_AUDIT.md); the ones that did nothing were retired. None of them is sold as a speed boost: tuning Windows for performance is what playbooks are for.
- **Network**: DNS and adapter settings, putting TCP/IP back to Windows' defaults, previewed profiles, and diagnostics for latency, stability and routes. See [Network](docs/NETWORK.md).
- **NVIDIA profiles**: applies Profile Inspector `.nip` files through the driver's own API, with a backup first and one-click rollback. Includes a curated collection, and a GPU driver debloater.
- **G-SYNC & VRR**: the NVIDIA driver's hidden variable refresh settings, such as when frames are doubled (LFC), flicker smoothing and refresh limits. Each change is previewed, checked against your driver, backed up and reversible. Based on the analysis by [Orbmu2k](https://github.com/Orbmu2k/NvidiaGsyncTweaks). See [G-SYNC and VRR](docs/GSYNC.md).
- **Hardware and drivers**: every component in the PC, NVIDIA's compatible driver releases with install, backup and rollback, and NVIDIA Driver Builder, which makes a package with only the parts you choose from NVIDIA's own installer. See [Hardware and Drivers](docs/DRIVERS.md).
- **Services and startup**: what each service does, what needs it and what breaks without it. Services Windows depends on are locked.
- **BIOS Optimizer**: recognises the board, compares its BIOS settings with documented values, and changes only what you pick, with a dry run, a backup, a read-back and undo. It works through AMI's SCEWIN, which you supply (it can't be redistributed). No board-specific profile is included yet; see [BIOS Optimizer](docs/BIOS_OPTIMIZER.md).
- **Playbooks (.apbx)**: a page of its own, separate from the tweaks. Imports AME Wizard playbooks, shows what they will do, and lets you update, reapply or roll back.
- **App debloating**: Brave, through its official policies. Shields, Safe Browsing and updates are never touched.
- **Profiles and backups**: built-in and custom sets of tweaks, and every original value kept so you can undo one change or many.
- **Benchmark Lab**: processor, graphics, memory, storage, latency and real-game frame times, with before-and-after comparisons that say when the numbers prove nothing. See [Benchmark Lab](docs/BENCHMARK_LAB.md).
- **Monitoring**: live processor, GPU, memory, disk and network use, and what is running. Read only while the page is open.
- **Before and after**: measure your PC, make a change, measure again. Real readings, no scores.
- **PC overview**: hardware and Windows details with text or JSON export, storage use and disk health, installed apps, scheduled tasks, and Windows Update history with its errors explained. All read-only.
- **Self-updating** from this repository's GitHub Releases. Every download is checked against SHA-256 checksums (and a signature, when one is published) before anything runs.

Ctrl+K searches every page, tweak, tool, profile and setting, by what it does ("ping", "game fps") or by its technical name. Small typos are corrected. Ctrl+1 to Ctrl+6 open the sidebar's categories, Ctrl+B collapses it, and F1 lists the other keyboard shortcuts.

## Safety

- Registry values are backed up before each change, and every tweak can be undone from the same switch.
- A System Restore point is created before moderate, advanced or admin-level changes. This can be turned off in Settings.
- Administrator rights are requested only for the change that needs them, through a short-lived elevated copy of the app.
- Results are checked after each change. Partial results and failures are reported as such, never as success.
- Windows Defender, the Firewall, and security updates are never disabled, and Windows Update is never blocked.
- BIOS changes are only made through an AMI-signed SCEWIN you provide, after a backup and an explicit confirmation, and are reported as written only when SCEWIN's read-back shows them.
- No telemetry and no accounts. Amethyst goes online only for update checks, which you can turn off, and for the downloads and network tests you start.

## Install

Download from the [latest release](https://github.com/ItsVyruss/amethyst-toolkit/releases/latest):

| File | What it is |
|---|---|
| `AmethystToolkit-x.y.z-portable-win-x64.zip` | The app. Unzip the folder anywhere and run `AmethystToolkit.exe`. Settings and backups are kept in a `Data` folder next to it. The latest Amethyst OS playbook is included in `Amethyst OS Playbook` and appears on the Playbooks page on first start. |
| `SHA256SUMS.txt` | Checksum for the zip. |

Requires Windows 10 (build 19041 or later) or Windows 11, x64. The .NET runtime is bundled, so nothing else needs to be installed.

There is no installer. Copies installed by an older setup keep working, keep their data in
`%LOCALAPPDATA%\AmethystToolkit`, and update from the zip. Updates never touch that folder or the portable `Data` folder.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/ItsVyruss/amethyst-toolkit
cd amethyst-toolkit
dotnet test
dotnet run --project src/Amethyst.App
```

To try it without touching your real settings folder, set `AMETHYST_DATA_DIR` to a scratch folder first. Note that tweaks still change the real registry.

## Project layout

```
definitions/        Tweak and app-module definitions (JSON). No code needed to add a tweak.
profiles/nvidia/    The bundled .nip collection and its collection.json.
src/Amethyst.Core/  Engine: registry, tweaks, elevation, network, NVIDIA, playbooks, BIOS, updates, navigation map.
src/Amethyst.App/   WPF interface.
tests/              xUnit tests for the engine.
tools/              Release tool (checksums, signing) and icon generator.
docs/               Architecture and contributor guides.
```

## Documentation

- [Architecture](docs/ARCHITECTURE.md): how the pieces fit, the sidebar layout, and what is deliberately not supported
- [Benchmark Lab](docs/BENCHMARK_LAB.md): what each test does, how changes are judged, and what still needs checking on real hardware
- [PC Checker](docs/PC_CHECKER.md): what is checked and how, the score, and what can't be verified
- [Hardware and Drivers](docs/DRIVERS.md): what is read and from where, NVIDIA Driver Builder, limits, and what still needs testing on real hardware
- [Network](docs/NETWORK.md): the Network pages, how settings are changed and undone
- [Placebo audit](docs/PLACEBO_AUDIT.md): what was removed or kept across the app, and why
- [Tweak audit](docs/TWEAK_AUDIT.md): the evidence behind each tweak, and what was retired
- [Adding tweaks](docs/ADDING_TWEAKS.md)
- [Adding app modules](docs/ADDING_APP_MODULES.md)
- [NVIDIA profiles](docs/NVIDIA_PROFILES.md): maintaining the bundled collection
- [G-SYNC and VRR](docs/GSYNC.md): what each setting does, the safety checks, and how to recover
- [Playbooks (.apbx)](docs/APBX_PROFILES.md)
- [BIOS Optimizer](docs/BIOS_OPTIMIZER.md): detection, recommendations, apply, undo, limits
- [BIOS profiles](docs/BIOS_PROFILES.md): write, test, submit, review and sign profiles
- [BIOS settings (SCEWIN)](docs/SCEWIN.md): setup, file format, your own presets
- [Releasing](docs/RELEASING.md)
- [Design](docs/DESIGN.md)
- [Contributing](CONTRIBUTING.md)

## License

[MIT](LICENSE). Amethyst Toolkit is not affiliated with Microsoft, NVIDIA, Brave Software or Ameliorated LLC.
