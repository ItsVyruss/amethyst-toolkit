# AMD BIOS profile (AM4 / AM5)

The bundled **AMD (AM4 / AM5) responsiveness profile** is `profiles/bios/amd.json`. This document records what was
investigated, what it changes and why, what it deliberately leaves alone, and how to test it.

**Status: specification and code are tested in the unit tests only. Nothing here has been applied to real hardware
yet.** The setting names are AMD AGESA (CBS/NBIO/FCH) names and common AMI names; they have not yet been checked
against a real SCEWIN export from each board vendor. See "What's still needed".

## Format: a preset, not an `.apbx`

The request asked for `AMD_Ultimate.apbx`. That isn't the right format: `.apbx` is a Windows **playbook** archive
(registry, services, scripts). BIOS profiles in Amethyst are **presets**: a JSON file of `setting name → value`
that the BIOS (SCEWIN) page matches against a fresh export of *your* BIOS. So the deliverable is the preset
`profiles/bios/amd.json`, built into the app.

Why this format fits the requirements:

| Requirement | How it's met |
|---|---|
| Identify board, BIOS and platform | `BiosHardware` reads the board, BIOS version and CPU. The preset is refused on non-AMD CPUs (`platform: AMD`). |
| Identify the SCEWIN structure | Each apply reads the BIOS fresh. Settings are found by name in *that* export, and their token, offset and options come from it. Nothing is hard-coded. |
| Compare current vs proposed | The Presets tab shows each entry as *will change*, *already set*, *not in this BIOS* or *value not offered*. |
| Only approved settings change | Only the selected lines of the export are edited; every other byte is written back unchanged. |
| Never apply to an incompatible BIOS | Values are only used if this BIOS offers them. If the BIOS layout (`HIICrc32`) changes between the review and the write, nothing is written. |
| Preserve unrelated settings | As above: one line per change. |
| Detect unavailable variables | Missing settings are listed as *not in this BIOS* and skipped. |
| Log every change | Every apply records each setting's old and new value (Activity tab and `bios/logs`). |
| Rollback of only the changed settings | A full backup is taken before every write. Restoring goes through the same review, so only differing settings are written back. |
| Verify after applying | The BIOS is read back after the write, and again after the next restart. |

**No GUIDs or offsets are listed below on purpose.** SCEWIN identifies a setting by its token and offset *in one BIOS
build*. They differ between boards and BIOS versions, so publishing them would be wrong for most PCs. Amethyst reads
them from your own export every time.

## Never touches overclocking

The preset sets `"preserveOverclocks": true`. With that flag, the app refuses to change any setting whose name
looks like overclocking or memory training, **even if a future edit to the preset lists one**
(`BiosRisks.IsOverclock`). That covers:

- CPU clocks, ratios and multipliers;
- BCLK and spread spectrum;
- every voltage (VDD, VDDIO, VDDP, SoC) and load-line calibration;
- PBO, Curve Optimizer, scalar, and the PPT, TDC and EDC limits;
- Core Performance Boost;
- DRAM frequency, every DRAM timing, ODT and drive strength;
- EXPO, XMP and DOCP;
- FCLK, UCLK, MCLK and P-states/APBDIS;
- Memory Context Restore, Power Down Enable and Gear Down.

The profile itself lists none of these, and unit tests check that.

## Approved settings (applied automatically, after your review)

| Setting | New value | Section (AMI menu) | Why | Risk | Reversible |
|---|---|---|---|---|---|
| CPPC | Enabled | AMD CBS → SMU | Lets Windows request performance levels from the CPU directly; needed for preferred-core scheduling. Usually already Auto (on). | Low | Yes |
| CPPC Preferred Cores | Enabled | AMD CBS → SMU | Reports the fastest cores to Windows, so single-threaded and game threads land on them. Usually already on. | Low | Yes |
| L1 Stream HW Prefetcher | Enabled | AMD CBS → CPU Common | Prefetchers are on by default. Listed so one turned off by an older "latency" tweak is turned back on; turning them off costs performance in most games. | Low | Yes |
| L1 Stride Prefetcher | Enabled | same | same (Zen 4 and later) | Low | Yes |
| L1 Region Prefetcher | Enabled | same | same (Zen 4 and later) | Low | Yes |
| L2 Stream HW Prefetcher | Enabled | same | same | Low | Yes |
| L2 Up/Down Prefetcher | Enabled | same | same (Zen 4 and later) | Low | Yes |
| DF Cstates | Disabled | AMD CBS → DF Common | Keeps the Infinity Fabric out of its idle state, removing its wake-up latency. AMD's EPYC tuning guides list disabling DF C-states for latency-sensitive workloads. Cores still enter C-states, so boost is unaffected. | Caution: a few watts more at idle | Yes |
| ASPM | Disabled | PCIe / NBIO | Stops PCIe links (GPU, NVMe) entering L0s/L1, whose exit latency is advertised in microseconds (commonly up to 32–64 µs). This matches Linux's "performance" ASPM policy. | Caution: slightly higher idle power | Yes |
| PM L1 SS | Disabled | PCIe | L1 substates (L1.1/L1.2) are the deepest link sleep with the longest wake-up, and have a history of resume bugs. | Caution | Yes |
| Clock Power Management(CLKREQ#) | Disabled | PCIe | Keeps the reference clock running to devices instead of gating it at idle. | Caution | Yes |
| PSPP Policy | Disabled | AMD CBS → NBIO | Stops the platform dropping PCIe link *speed* to save power. Links stay at the speed they trained at; the maximum speed itself isn't changed. | Low | Yes |
| D3Cold Support | Disabled | ACPI / PCIe | Stops devices being fully powered off at idle (a laptop and Modern Standby feature). Normal sleep still works. | Caution | Yes |
| NVME D3Cold | Disabled | same | Stops the NVMe drive being powered off at idle, which delays the first access afterwards. | Caution | Yes |
| Above 4G Decoding | Enabled | PCI Subsystem | Needed for Resizable BAR. **Opt-in** (starts unticked). | Caution: needs UEFI boot | Yes |
| Re-Size BAR Support | Enabled | PCI Subsystem | Lets the CPU address all of the GPU's memory (AMD Smart Access Memory / NVIDIA ReBAR). **Opt-in**: a Windows install that boots in legacy (CSM) mode won't boot with it on. | Caution | Yes |
| Network Stack Driver Support | Disabled | Network Stack | Skips loading the firmware's network stack at every start. Only network booting needs it; Windows networking is unaffected. | Low | Yes |
| Ipv4 / Ipv6 PXE Support, IPv4 / IPv6 HTTP Support | Disabled | Network Stack | Network boot options under the same stack. | Low | Yes |
| Onboard PCIE LAN PXE ROM | Disabled | MSI: Settings → Advanced | Skips the network card's boot ROM at start-up. MSI-specific name. | Low | Yes |

Every change is shown in the review with its current and new value before anything is written, and can be unticked.

## Investigated and deliberately left alone

| Setting | Why it's excluded |
|---|---|
| Global C-state Control | Ryzen boost depends on idle cores sleeping. The gains reported for turning it off are single-source, and the cost in power and heat is clear. Left as is. |
| Power Supply Idle Control | You asked for it to be left alone unless there's a demonstrated reason; there isn't one for a desktop that isn't freezing at idle. |
| ACPI _CST C1 Declaration | Changes how Windows sees CPU idle states. The risk to boost and idle behaviour isn't worth an unmeasured gain. |
| Memory Context Restore, Power Down Enable | They decide how memory is trained and idled. They interact with each other and with EXPO, so changing either can destabilise an existing memory overclock. Guarded as overclocking. |
| Data Scramble, SMEE, TSME, SVM, IOMMU, BME DMA Mitigation, Secure Boot, TPM / fTPM | Security and virtualization. Not touched. |
| CSM, Fast Boot, boot mode, SATA mode (AHCI/RAID) | Changing them can stop Windows booting, or block access to the BIOS screen. Fast Boot is a per-board preference. |
| Integrated Graphics, HD Audio / Azalia, Wi-Fi / BT, USB, serial and PS/2 controllers, RGB | Disabling hardware the system may use. |
| PCIe target speed, Gen mode / Gen switch | Your GPU and NVMe links stay at their existing speed. |
| Maximum Payload / Read Request 4096, Relaxed Ordering, Extended Synch | These can cause instability and data corruption, and the benefit isn't proven. |
| AER, ARI, SR-IOV | Error reporting and virtualization features. Turning them off hides problems and gains nothing measurable. |
| ACPI SRAT L3 Cache As NUMA Domain | Splits the CPU into NUMA nodes, which hurts most games on desktop Windows. |
| Local APIC mode, speculative store modes, PAUSE delay, STAPM, Prochot | Platform or chip specific, and some have security or thermal implications. |
| Sync flood / DF error options | RAS and debug settings: they decide what happens on a hardware error. |
| Modern Standby, Hibernate, ErP, Restore after AC power loss | Windows functionality and personal preference. |
| SoC D3 entries for USB, audio, GPU and ACP; Unused GPP Clocks; Unpopulated Links | Little measurable benefit beyond the PCIe settings above; USB4 D3 changes can break hot-plug. |
| PCI / PCI-X Latency Timer | Only affects legacy PCI, not PCIe. |
| BCLK, spread spectrum, every voltage, clock, timing, EXPO and PBO setting | Overclocking. Never touched (see above). |

## Compatibility (expected)

A setting the BIOS doesn't have is reported as *not in this BIOS* and skipped, so a partial match is safe.

| Setting | AM5 (600/800 series, Zen 4/5) | AM4 (500 series, Zen 3) | AM4 (400/300 series) |
|---|---|---|---|
| CPPC, CPPC Preferred Cores | Yes | Yes | Yes (AGESA 1.0.0.2+) |
| L1/L2 Stream prefetchers | Yes | Yes | Yes |
| L1 Stride / L1 Region / L2 Up/Down prefetchers | Yes | Usually not present | No |
| DF Cstates | Yes | Yes | Usually |
| ASPM, PM L1 SS, CLKREQ# | Yes (names vary by vendor) | Yes | Yes |
| PSPP Policy | Yes | Usually | Varies |
| D3Cold Support, NVME D3Cold | Yes on most | Varies | Rare |
| Above 4G Decoding / Re-Size BAR Support | Yes | Yes (AGESA 1.1.0.0+) | Some boards, with Zen 3 |
| Network stack / PXE / HTTP boot | Yes | Yes | Yes |
| Onboard PCIE LAN PXE ROM | MSI only | MSI only | MSI only |

Vendor naming: AGESA names (CBS) are the same across vendors. Vendor menus (ASUS, Gigabyte, ASRock) sometimes rename
PCIe and network settings, which then show as *not in this BIOS*. To add a vendor's name, add a second entry with that
exact name; it's only used where it exists.

## Validation and rollback

Before writing:
1. A fresh read is taken.
2. Each entry is matched by name, and its value is checked against the options *this* BIOS offers.
3. Overclocking-type entries are refused.
4. Opt-in entries (Resizable BAR) start unticked.
5. You review every change.

Writing:
1. If the BIOS layout changed since the review, nothing is written.
2. A full backup is saved.
3. Only the ticked lines are edited, with every copy of a repeated setting changed together.
4. SCEWIN imports the file.

After writing:
1. The BIOS is read back, and each change is reported as written, not written, or missing.
2. After the next restart, it is checked again.

Rollback: **Backups → Restore**. The restore is shown as a review of only the settings that differ from the backup,
which here are just the profile's changes. If the PC doesn't POST, clear CMOS: these settings are all standard, and
the board's defaults are safe.

## Test plan

Do this on the target PC after applying. Record the results in `STABILITY_AUDIT.md`.

| Area | Test | Pass |
|---|---|---|
| Boot | Cold boot 5 times and warm restart 5 times; time to desktop. | Every boot reaches Windows; boot time is the same or faster. |
| Overclock preserved | Export settings before and after; compare every CPU, memory, voltage, PBO, Curve Optimizer and EXPO value. Check HWiNFO clocks and voltages. | No overclocking value differs. |
| Memory | TestMem5 (anta777 config) or Karhu, 1 hour; also the time it takes to train memory on a cold boot. | No errors; training time unchanged. |
| CPU | Cinebench R23 multi- and single-core, 10 min; HWiNFO for boost clocks and package power. | Score within ±2%; boost unchanged; idle power up by a few watts at most. |
| Gaming | Three CPU-bound games, same scene, CapFrameX: average FPS, 1% and 0.1% lows. | No regression; lows the same or better. |
| Latency | LatencyMon, 10 min idle and 10 min in game. | No new driver spikes; DPC latency the same or lower. |
| PCIe | GPU-Z bus interface under load; for ReBAR, GPU-Z "Resizable BAR: Enabled". | Link speed and width unchanged; ReBAR on only if ticked. |
| Storage | CrystalDiskMark, and the NVMe link speed in HWiNFO. | Unchanged or better; no drive disappearing after idle. |
| USB | Mouse, keyboard and audio interface for a 30-min session; hot-plug a USB drive. | No dropouts. |
| Windows | Sleep and wake ×3, shutdown, Windows Update, Device Manager. | All work; no new errors in Device Manager. |
| Rollback | Restore the pre-apply backup; export again. | The export matches the original. |

## What's still needed

- **One real SCEWIN export per vendor**, at least MSI, ASUS, Gigabyte and ASRock AM5 boards, to confirm the exact
  names. Export with `SCEWIN_64.exe /o /s nvram.txt` and share the file. With those, `verifiedOn` can be filled in
  and vendor-specific names added.
- **A hardware run of the test plan** on at least one AM5 and one AM4 system.

## Sources

- AMD, [EPYC 9004 BIOS and workload tuning guide (58011)](https://www.amd.com/content/dam/amd/en/documents/epyc-technical-docs/tuning-guides/58011-epyc-9004-tg-bios-and-workload.pdf) and [EPYC 8004 tuning guide (58306)](https://www.amd.com/content/dam/amd/en/documents/epyc-technical-docs/tuning-guides/58306_amd-epyc-8004-tg-bios-and-workload.pdf): DF C-states, CPPC, prefetchers and PCIe power management for latency-sensitive workloads.
- Linux kernel, [amd-pstate documentation](https://docs.kernel.org/admin-guide/pm/amd-pstate.html): CPPC and preferred cores.
- AnandTech, [AMD clarifies best cores vs preferred cores](https://www.anandtech.com/show/15137): CPPC2 and the Windows scheduler.
- ArchWiki, [Ryzen](https://wiki.archlinux.org/index.php/Ryzen): the power cost of disabling deep C-states, and Power Supply Idle Control.
- Linux kernel, [PCIe ASPM driver](https://gbmc.googlesource.com/linux/+/refs/heads/dev-6.12/drivers/pci/pcie/aspm.c) ("performance" policy disables ASPM and clock PM) and [L1SS resume issues](https://lore.kernel.org/linux-pci/20220415212533.GA844147@bhelgaas/T/).
- PCWorld, [enabling Smart Access Memory](https://www.pcworld.com/article/394980/how-to-turn-on-amds-smart-access-memory-for-faster-gaming-performance.html), and Tech ARP, [AMD Smart Access Memory](https://www.techarp.com/computer/amd-smart-access-memory/): Above 4G, Re-Size BAR, and why CSM installs won't boot with it.
- TechPowerUp forum, [AM5 boot times with Memory Context Restore](https://www.techpowerup.com/forums/threads/am5-boot-times-improve-radically-with-memory-context-restore-enabled.322285/page-5), and Tom's Hardware, [MCR on X670E](https://forums.tomshardware.com/threads/any-downsides-using-memory-context-restore-on-x670e-platform.3834266): why MCR and Power Down are left alone.
- GameGPU, [Global C-state Control on Ryzen 7000/9000](https://en.gamegpu.com/news/zhelezo/otklyuchenie-global-c-state-control-na-amd-ryzen-7000-i-9000-povyshaet-pokazatel-1-low-fps-na-5-10): the single-source claim that wasn't enough to include it.
