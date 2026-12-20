# Amethyst Toolkit

A free, open-source Windows optimization utility from [Amethyst OC](https://amethystoc.net).
Open it, make the changes you want, close it. Nothing keeps running in the background.

- **Windows tweaks**: privacy, performance, gaming, network, Explorer and UI, Windows Update and maintenance. Every tweak shows what it changes, its current state, its risk level, and how to undo it.
- **App debloating**: Brave first. It uses Brave's official enterprise policies, so Shields, Safe Browsing and updates are never touched. More apps can be added as definition files.
- **NVIDIA profiles**: applies NVIDIA Profile Inspector `.nip` files directly through the driver's own API (NVAPI), with a backup taken first and a one-click rollback. A curated collection ships with every release, and you can import your own.
- **Playbooks (.apbx)**: imports AME Wizard playbooks, shows what they will do, checks their GitHub source for new versions, shows the differences before you switch, and lets you reapply or roll back.
- **BIOS settings (SCEWIN)**: reads, backs up and changes motherboard BIOS settings through AMI's SCEWIN, which you supply (it can't be redistributed). Presets are checked against your BIOS before use, every change is previewed with its risk, and results are read back and confirmed after a restart.
- **Network**: diagnostics, latency and stability checks, one-click profiles, DNS, TCP/IP and adapter (Ethernet, Wi-Fi) settings, with every change recorded and undoable. See [Network](docs/NETWORK.md).
- **Startup apps, power plans and system information**.

The sidebar groups these by task: Overview, Windows, Network, Hardware (NVIDIA, GPU driver, BIOS) and Debloat & Apps. Ctrl+K searches every page, tweak, profile and setting.
- **Self-updating** from this repository's GitHub Releases. Every download is checked against SHA-256 checksums (and a signature, when one is published) before anything runs.

## Safety

- Registry values are backed up before each change, and every tweak can be undone from the same switch.
- A System Restore point is created before moderate, advanced or admin-level changes. This can be turned off in Settings.
- Administrator rights are requested only for the change that needs them, through a short-lived elevated copy of the app.
- Results are checked after each change. Partial results and failures are reported as such, never as success.
- Windows Defender, the Firewall, and security updates are never disabled, and Windows Update is never blocked.
- BIOS changes are only made through an AMI-signed SCEWIN you provide, after a backup and an explicit confirmation, and are reported as written only when SCEWIN's read-back shows them.
- No telemetry and no accounts. The only network traffic is the update checks, which you can turn off.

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
profiles/bios/      Built-in BIOS (SCEWIN) presets.
src/Amethyst.Core/  Engine: registry, tweaks, elevation, network, NVIDIA, playbooks, BIOS, updates, navigation map.
src/Amethyst.App/   WPF interface.
tests/              xUnit tests for the engine.
tools/              Release tool (checksums, signing) and icon generator.
docs/               Architecture and contributor guides.
```

## Documentation

- [Architecture](docs/ARCHITECTURE.md): how the pieces fit, the sidebar layout, and what is deliberately not supported
- [Network](docs/NETWORK.md): the Network pages, how settings are changed and undone
- [Adding tweaks](docs/ADDING_TWEAKS.md)
- [Adding app modules](docs/ADDING_APP_MODULES.md)
- [NVIDIA profiles](docs/NVIDIA_PROFILES.md): maintaining the bundled collection
- [Playbooks (.apbx)](docs/APBX_PROFILES.md)
- [BIOS settings (SCEWIN)](docs/SCEWIN.md): file format, apply and verify steps, presets
- [Releasing](docs/RELEASING.md)
- [Design](docs/DESIGN.md)
- [Contributing](CONTRIBUTING.md)

## License

[MIT](LICENSE). Amethyst Toolkit is not affiliated with Microsoft, NVIDIA, Brave Software or Ameliorated LLC.
