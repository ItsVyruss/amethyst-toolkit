# Hardware and Drivers

What is in the PC (Hardware › Hardware Intelligence), and the graphics driver with NVIDIA Driver Builder (Hardware › GPU Driver Manager).

## Hardware pages

| Part | Read from |
|---|---|
| Processor | Registry, Windows' processor topology, the firmware's SMBIOS table |
| Graphics cards | Driver registry key, DXGI, Direct3D 12 (feature level only, no device is created), NVAPI for architecture and video BIOS, PCI properties for the link |
| Screens | Display configuration API and the screen's EDID. Variable refresh is shown when the EDID announces it; that it is switched on can't be told from there |
| Memory, motherboard | SMBIOS. A chipset name says whether it came from a PCI device or from the board's name |
| Storage | The drive's own descriptor and health log |
| Network | Device list, without virtual adapters |

A value nobody reports is shown as "Not reported", with the reason where it is known. Memory timings and processor temperature are not shown: reading them takes a kernel driver. Serial numbers and addresses are not read.

## Driver Center

- **Preferred version**: `DriverPlan.PreferredNvidia`, 617.14. It is suggested only if NVIDIA's driver service lists it for this graphics card and Windows version, and NVIDIA's server confirms that the file is there. Otherwise the nearest version NVIDIA does offer is suggested, with the reason. The newest release is listed separately.
- Nothing is asked of NVIDIA until **Check for drivers** is pressed.
- **Installing**: download from `*.nvidia.com` over HTTPS, signature check, unpack, compare the package's INF with the graphics card and Windows build, confirm, back up, run NVIDIA's `setup.exe`, then compare the version Windows reports. An older version needs its own tick in the confirmation.
- **Backups** are made with `pnputil /export-driver` and restored with `DiInstallDriver`. They hold the display driver only, not PhysX, HD Audio or NVIDIA's apps.
- NVIDIA has two names for a branch: its list files 617.14 under 615, while the driver calls itself r617. Both are shown.
- AMD drivers are installed from GPU Driver Debloat, as before.

## NVIDIA Driver Builder

1. Take an official release, or an installer the user already has. It is used only with a valid NVIDIA Corporation signature.
2. Unpack it to `gpu/builder/source`. Setup's signature and the driver's catalog are checked. A failure deletes what was unpacked.
3. Work out the parts from NVIDIA's own files: `setup.cfg` (critical parts, NVIDIA App parts), each part's `.nvi` manifest (names and requirements) and the driver's INF files.
4. Choose a preset or single parts.
5. Copy the chosen parts to `gpu/builder/builds`, with a SHA-256 for each file, and check the signatures again.
6. Optionally save it as a ZIP, or install it. The manifest and signatures are checked again before setup runs.

Signed files are copied unchanged. The only file edited is `setup.cfg`, and only in the copy: entries for files in left-out folders are taken off the list setup checks. `amethyst-manifest.json` in each build records the source and its hash, every part with the reason it was kept or left out, the edit, the files and the log.

### Presets

| | Minimal | Gaming | Full |
|---|---|---|---|
| Display driver, NVIDIA's installer, anything those require | yes | yes | yes |
| PhysX | no | yes | yes |
| HD Audio | if sound plays through the card | if an output on the card is connected | yes |
| USB-C | if the card has a USB controller | same | yes |
| NVIDIA App, GeForce Experience, ShadowPlay, FrameView, telemetry package | no | no | yes |
| Parts Amethyst doesn't know | no | yes | yes |

If Amethyst can't tell whether HD Audio or USB-C is used, it stays. A build is called reduced only if something was left out.

### What can't be left out

- The display driver, NVIDIA's installer, Optimus, the Visual C++ runtime, parts NVIDIA marks as critical, and whatever those require.
- The Control Panel in current (DCH) packages: it is inside the display driver's folder.
- A part without a readable manifest, because its requirements are unknown.
- Anything, if `setup.cfg` can't be read or the installer folder isn't where it is expected. Only Full is offered then.

## Limits

- Removing parts changes the package, so NVIDIA's signature on the original download no longer covers it as a whole.
- "Telemetry" means NVIDIA's separate telemetry package. The display driver isn't changed.
- NVIDIA's license doesn't allow passing its driver on. Builds are for the user's own PCs, and no NVIDIA file is in this repository.
- Without a clean installation, parts that are already installed stay installed.
- Only 64-bit Intel and AMD Windows.

## What has been checked

Automated, with a made-up package and a made-up Windows: choosing a version, compatibility, requirements, presets, building, tampering, cleanup, a failed installation, backup and rollback.

On one real PC (RTX 5070 Ti, Windows 11), reading only: the hardware pages, NVIDIA's release lists, the download server's answer for 617.14, and the layout of the manifests NVIDIA's installer leaves behind.

**Not checked yet, and to be tested on a spare PC:** unpacking and building from a real NVIDIA download, NVIDIA's setup accepting a reduced package, a real installation or clean installation, a real backup and rollback, laptops, GeForce Experience packages, and cards older than GTX 16.
