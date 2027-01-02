# BIOS Optimizer

The **BIOS Optimizer** page recognises the motherboard, compares its BIOS settings with documented values, and changes only what you pick. Reading and writing go through AMI's SCEWIN, which you supply: see [SCEWIN](SCEWIN.md) for setup, the file format and everything else on the page. Profiles are described in [BIOS profiles](BIOS_PROFILES.md).

It uses fixed rules. There is no AI, no score, no background process and no telemetry. The same export, board and profiles always give the same answer.

## From scan to undo

1. **Scan and optimize** reads the settings once with SCEWIN (administrator rights) and changes nothing.
2. The board, chipset, platform, BIOS version and matching profiles are shown, with how well the board is covered.
3. Each recommendation shows the current and recommended value, risk, what it does, what it's good for, its source and the profile it came from. Safe ones are ticked.
4. **Dry run** does everything up to the write, then stops.
5. **Apply** asks once more, then writes and reads back (see below).
6. After a restart, **Confirm now** checks whether the BIOS kept the values.
7. **Undo…** under Activity takes one apply back.

## Recognising the board

Several sources have to agree (`BoardDetection`):

| What | Where from |
|---|---|
| Maker, model, revision, BIOS vendor, version, date | Windows' copy of the SMBIOS data, filled in from the SMBIOS table |
| Chipset, Intel | The PCI id of the chipset's LPC/eSPI controller, and the model name |
| Chipset, AMD | The model name only. AMD's PCI ids are shared between chipsets |
| Platform | Chipset, the socket the firmware reports, and the processor's family and model |
| Memory | The SMBIOS table |

Serial numbers are not read. Maker names are written one way ("ASUSTeK COMPUTER INC." is ASUS). For models only spaces, dashes, brackets and case are ignored, so "B650-PLUS" and "B650-PLUS WIFI" stay two boards.

If the sources contradict each other, no board, chipset or platform profile is picked and nothing is ticked. The page says what doesn't fit and, where several chipsets are possible, asks which one it is. A board whose sources are merely empty isn't a contradiction: it gets the general rules.

## Which profile is used

Closest first. A looser profile never replaces what a closer one says about a setting.

1. Exact board and exact BIOS version
2. Exact board, BIOS version inside a tested range
3. Exact board, same firmware line
4. Maker and chipset
5. Platform (AM4, AM5, LGA1200, LGA1700, LGA1851)
6. General rules

BIOS versions are compared the way each maker counts them: ASUS, ASRock, Gigabyte with its lettered betas, and MSI. If two versions can't be compared for certain, the range doesn't match.

**No exact-board or chipset profile is included today.** Nobody has tested one yet, and the page says so for every board. Included are the general rules and four platform baselines.

## How a recommendation is made

For each rule, in this order: is it for this processor, does the BIOS list the setting under a known name, does the PC have what it needs, is the value readable, do all copies agree, is it already right, does the BIOS offer the documented option. Only an option the BIOS itself lists is ever proposed. A setting nobody documented a value for is explained and left alone.

Each is labelled Performance, Compatibility, Security, Convenience, or "No measurable performance benefit".

**Select all safe changes** leaves out:

- security, boot and storage mode, memory profiles, anything overclocking-like, and anything high risk
- settings somebody changed from the board's default, or whose default the BIOS doesn't state
- suggestions from a profile you imported
- a setting that needs another one which isn't right yet and isn't selected

You can still pick those one at a time, each after its own explanation. A selection with an unmet requirement or a conflict can't be applied.

Virtualization, security and power saving are never switched off by a recommendation.

## What happens on Apply

Everything up to step 6 can fail without the BIOS having been touched.

1. Only one BIOS job runs at a time. The firmware has to be AMI Aptio, and SCEWIN signed by AMI.
2. The settings are read again. An incomplete export stops it: no checksum, cut off, far fewer settings than before, an error line from SCEWIN, or a file format other than AMISCE 5.
3. It stops if the BIOS layout, a chosen setting, or one it depends on changed since the preview.
4. That read is saved as a read-only backup, with its SHA-256.
5. The import file is the fresh export with only the chosen settings changed. It is then read back from disk and compared: same checksum, same settings, every other line identical.
6. A record is saved, so an interrupted write still shows up under Activity with its backup.
7. SCEWIN imports the file. From here Cancel is ignored, because stopping halfway is the worst outcome.
8. The settings are read again. Each change is reported as written or not written. Settings that changed although nobody asked are listed.

A complete export is imported rather than a file with just the changed settings, because no document confirms that SCEWIN accepts a partial one on every board.

## Undo and recovery

**Undo** restores the values from before one apply, and only those that still have the value it gave them. A backup whose checksum no longer fits isn't used. After a BIOS update, use **Review restore** on the backup, which matches by name.

**A backup can't help a PC that doesn't start.** It can only be restored from Windows. If the PC doesn't start after a change, clear CMOS as the board's manual describes. That resets every BIOS setting, so note the ones you need first.

Amethyst never flashes or downgrades a BIOS and doesn't work around firmware write protection.

## Limits

- The write path has been tested with a simulated BIOS only, never on real hardware by the project's automated tests. Exit codes aren't documented by AMI, so an unknown one is reported and the read-back decides.
- Boards name the same setting differently. An unknown name shows as "Unsupported", even if the setting exists.
- Firmware other than AMI Aptio (many laptops, some OEM desktops) isn't supported.
- "Written" means stored in NVRAM. Some boards ignore certain stored values, memory settings above all.
- Online profile updates are off until the project has a signing key.

## Code

| File in `src/Amethyst.Core/Bios` | What it does |
|---|---|
| `BoardIdentity.cs` | Detection, normalization, BIOS version order |
| `BiosProfiles.cs` | Format, validation, matching, merging, coverage |
| `BiosProfileStore.cs` | Signed package, imported profiles, withdrawal |
| `BiosKnowledge.cs`, `BiosOptimizer.cs` | Comparison, recommendations, selection, report |
| `BiosTransaction.cs`, `BiosOperations.cs` | Checks around a write, the write, undo |
| `Scewin.cs`, `NvramScript.cs` | Running SCEWIN, its file format |

Tests use `FakeBios`. The test project replaces the SCEWIN runner before anything else happens, so a test that forgets to use it fails and can't reach a real BIOS.
