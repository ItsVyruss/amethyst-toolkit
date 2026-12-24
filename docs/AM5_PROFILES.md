# AM5 BIOS profile

`profiles/bios/am5-extreme.json` is a bundled preset for the BIOS (SCEWIN) page.
It was written for an ASRock X870E Taichi with a Ryzen 7 7800X3D that already has a tuned memory overclock.

**Status: every setting name and value was checked against a SCEWIN export from that board (BIOS 4.43, 1,313 settings).
Nothing has been measured on hardware.** On other boards, a name or value the BIOS doesn't have is reported and skipped.

The export doesn't contain the board's own menus, so Resizable BAR, Above 4G Decoding, CPPC, Fast Boot, CSM, network boot
and onboard devices can't be set by this preset there. Set those in the BIOS itself.

## Never changed

DRAM frequency, timings, training and voltage, EXPO, UCLK, MCLK, FCLK and Infinity Fabric, every voltage, load-line
calibration, Curve Optimizer and PBO. The preset lists none of these, which the unit tests and
`tools/bios/am5-policy.json` check.

`preserveOverclocks` is off because that guard also refuses every spread spectrum setting, and the preset turns off
**FCH Spread Spectrum**. That is the one clock-related entry. It sets no frequency, but where the chipset supplies the
reference clock it can raise the real CPU and memory speed by a fraction of a percent. The CPU and PCIe spread spectrum
settings are not changed.

## Looked at and left alone

| Setting | Why |
|---|---|
| PBO, PPT/TDC/EDC, scalar, boost override, thermal limit | They change how much voltage the CPU requests, or can drop an existing Curve Optimizer setup. The 7800X3D's boost is mostly limited by its fixed maximum clock and temperature, so little is lost. |
| Cool'n'Quiet, Power Supply Idle Control | No benefit beyond turning C-states off, which the preset offers unticked. |
| DF C-States (as a separate setting), APBDIS, TSME, Memory Context Restore, Power Down | Tied to Infinity Fabric or memory behaviour. |
| Latency Under Load | Changes how memory traffic is handled, and gives up some bandwidth. |
| Prefetch burst mode, PAUSE delay, speculative stores, REP/FSRM, branch predictor | AMD's Auto values are tuned per CPU, and no gaming benefit is known. |
| Device Sleep, SATA ports | Only matter with SATA drives. |
| USB and other SoC D3 entries | Only apply to idle devices, and changing them can break sleep or USB4. |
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
`EXTREME_PERFORMANCE.txt` and a before/after report. Turning C-states off is
left out unless you add `-IncludeOptIn`.

`Test-BiosProfile.ps1` does the check, and fails when a memory or voltage setting changed, a setting outside the preset
changed, a value isn't the preset's, or anything other than a selection differs. `Test-Tools.ps1` tests both scripts.

Exports describe your own PC. `bios-profiles/` is ignored by git; don't publish its contents.
