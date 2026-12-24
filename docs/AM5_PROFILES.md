# AM5 BIOS profiles

`profiles/bios/am5-extreme.json` and `profiles/bios/am5-daily.json` are bundled presets for the BIOS (SCEWIN) page.
They were written for an ASRock X870E Taichi with a Ryzen 7 7800X3D that already has a tuned memory overclock.

**Status: the setting names have not been checked against an export from that board, and nothing has been measured on
hardware.** A name or value the BIOS doesn't have is reported and skipped, never guessed.

## Never changed

DRAM frequency, timings, training and voltage, EXPO, UCLK, MCLK, FCLK and Infinity Fabric, every voltage, load-line
calibration, Curve Optimizer and PBO. The presets list none of these, and `preserveOverclocks` makes the app refuse
clock, voltage, timing and PBO entries even if one is added later.

## Looked at and left alone

| Setting | Why |
|---|---|
| PBO, PPT/TDC/EDC, scalar, boost override, thermal limit | They change how much voltage the CPU requests, or can drop an existing Curve Optimizer setup. The 7800X3D's boost is mostly limited by its fixed maximum clock and temperature, so little is lost. |
| Global C-State Control, Cool'n'Quiet, idle control | Ryzen's highest single-core boost relies on other cores sleeping. |
| DF C-States, APBDIS, TSME, Memory Context Restore, Power Down | Tied to Infinity Fabric or memory behaviour. |
| SMT | Turning it off costs multicore performance. |
| PCIe link speed | Auto already trains to the fastest speed both ends support. |
| SVM, IOMMU, TPM, Secure Boot | Security features. Windows and some anti-cheats need them. |
| CSM, SATA mode, XHCI, legacy USB | Can stop Windows booting, or a keyboard working in the BIOS. |
| Audio, network, SATA, USB, integrated graphics | Not shown to be unused, and no measurable benefit is known. |
| Maximum Payload, Relaxed Ordering | Stability risk without a proven benefit. |

## Checking a profile against an export

`tools/bios` compares SCEWIN scripts. It never writes to the BIOS.

```powershell
tools\bios\New-BiosProfiles.ps1 -OutDir bios-profiles
```

It uses the last settings the toolkit read (or `-Export nvram.txt`) and writes `ORIGINAL_UNMODIFIED.txt`,
`DAILY_PERFORMANCE.txt`, `EXTREME_PERFORMANCE.txt` and a before/after report for each. Resizable BAR and Fast Boot are
left out unless you add `-IncludeOptIn`.

`Test-BiosProfile.ps1` does the check, and fails when a memory or voltage setting changed, a setting outside the preset
changed, a value isn't the preset's, or anything other than a selection differs. `Test-Tools.ps1` tests both scripts.

Exports describe your own PC. `bios-profiles/` is ignored by git; don't publish its contents.
