# BIOS settings (SCEWIN)

The **BIOS (SCEWIN)** page reads, backs up and changes motherboard BIOS settings through AMI's SCEWIN (AMISCE for Windows). It can change options the BIOS setup screen hides. Everything is on one page:

| Tab | What it's for |
|---|---|
| Status (always shown) | SCEWIN's location, signer and version; your board, BIOS and CPU; when settings were last read. |
| All settings | Every setting SCEWIN exports: search, filter, see current and available values, change one. |
| Review & apply | Every pending change, current → new, with its risk, before anything is written. |
| My presets | Presets you imported or saved, each checked against your BIOS setting by setting. Amethyst includes none. |
| Backups | Automatic and manual backups: create, import, export, review a restore, delete. |
| Activity | Each apply: what was written, SCEWIN's warnings, the log, and the check after a restart. |

## SCEWIN is not bundled

SCEWIN is proprietary AMI software. Motherboard vendors ship it with their own tools; MSI Center is the usual source. It doesn't come with a license that allows Amethyst to redistribute it, so Amethyst never bundles or downloads it. You point the page at a copy you already have (**Locate SCEWIN_64.exe…**), or put it in `bios\scewin\` in the data folder (`%LOCALAPPDATA%\AmethystToolkit`, or `Data` beside a portable copy). It also looks in `Program Files\MSI` on its own. Locations are tried in that order: the one you chose, the data folder, then MSI's folder.

- `amifldrv64.sys` and `amigendrv64.sys` must be in the same folder as `SCEWIN_64.exe`.
- A copy is only run if Windows confirms its Authenticode signature and the signer is AMI ("AMI US HOLDINGS INC" or "American Megatrends"). The check runs again on the exact copy that is executed.
- SCEWIN only works on AMI Aptio firmware. On other firmware the page says so and runs nothing.
- SCEWIN loads a kernel driver, so every read and write asks for administrator rights.

## What SCEWIN does, and the file format

Amethyst uses two commands, the same ones the community scripts use:

```
SCEWIN_64.exe /o /s nvram.txt    export the current settings
SCEWIN_64.exe /i /s nvram.txt    import (write) settings
```

Each run happens in a private work folder. The exe and drivers are copied there, stdin is closed, and there's a 3-minute timeout, because SCEWIN's help screen waits for a key press. The full output of every run goes to `bios/logs/` in the data folder.

`nvram.txt` is a header (`// AMISCE Utility. Ver …`, `HIICrc32= …`) followed by one block per setup question:

```
Setup Question	= Global C-state Control
Help String	= Controls IO based C-state generation and DF C-states.
Token	=11	// Do NOT change this line
Offset	=29
Width	=01
Options	=[00]Disabled	// Move "*" to the desired Option
         [01]Enabled
         *[03]Auto
```

- **Lists:** `*` marks the selected option, and it can be on any line of the block. The bracketed code is hex and can be longer than two digits (`[12C]`).
- **Numbers:** written as `Value	=<550>`. The width is in bytes, so the largest allowed value is known; the BIOS doesn't publish valid ranges.
- **Other values** (e.g. `Value	=FFFFFFFF`) are shown but never edited.
- **Commented-out blocks** (`// Setup Question …`) are inactive and ignored.
- `HIICrc32` identifies the setup layout of one BIOS build. Token and offset identify a setting within it.

When Amethyst changes a setting it only moves the `*` or rewrites the `<value>`. Every other byte of the file stays as SCEWIN wrote it, which is tested on a real 1,313-setting export.

## Applying changes

1. **Fresh read.** The settings are read again. If `HIICrc32` differs from the read you reviewed (for example after a BIOS update), it stops without writing anything.
2. **Backup.** The fresh read is saved under Backups, unless you turned that off.
3. **Write.** The import script is the fresh read with only your selected changes applied, and SCEWIN imports it.
4. **Read back.** The settings are read once more. Each change is reported as:
   - **Written:** the read-back shows the new value stored in NVRAM.
   - **Not written:** still the old value. SCEWIN's warnings explain why, for example `Cannot update protected variable AMD_PBS_SETUP`.
5. **Confirm after restart.** The firmware only uses the new values when the PC starts. After a restart the page offers **Confirm now**, which reads the settings again and reports each change as **Kept** or **Reverted** (for example, the BIOS reset itself after a failed boot).

"Written" is never presented as "working": only the check after a restart says the firmware kept it.

The confirmation dialog lists every change, and **Write to BIOS** stays disabled until you tick the acknowledgement.

### Risk labels

Labels come from the setting's name (see `BiosRisks`):

- **High:** security features (Secure Boot, TPM, memory encryption, SVM/VT-d, IOMMU, DMA protection, variable protection), voltages, clocks and power limits, memory timings and signal settings, boot and storage modes, and any numeric value.
- **Check after restart:** power states, PCIe power management, spread spectrum, device and USB options, Memory Context Restore and similar.

### Protected variables

Some boards protect the BIOS variables SCEWIN writes. ASRock and ASUS boards, for example, need "Password protection of Runtime Variables" turned off under the UEFI variable protection settings. When that happens, SCEWIN prints a warning and the read-back shows **Not written**; Amethyst doesn't work around it.

## Auto-check

Auto-check compares the settings of the last read with `definitions/bios/known-values.json`: ten settings whose right value is documented by Intel, NVIDIA, AMD, Microsoft, Oracle or the Linux kernel, each with its source, benefit, risk and confidence. It has no opinion on anything else, and says only whether those settings are at the board's default.

- It only proposes an option the firmware itself lists, and only where the processor, graphics card and start-up mode fit.
- Ticked for you: settings at their default whose documented value differs. A setting somebody changed is shown as "User customized" and never ticked.
- Secure Boot, TPM, CSM, virtualization and memory profiles are reviewed and agreed to one at a time. Voltages, timings, clocks and power limits are not on the list.
- Everything goes through Review & apply, with its backup, confirmation and read-back. "Save as a list" writes the changes with instructions for making them by hand. That file changes nothing.
- PC Checker uses the last read. If Windows has restarted since, those results count as unable to verify until you read the BIOS again.

## Presets

Amethyst ships no BIOS presets and never suggests BIOS values: what suits one board can stop another from starting. You bring your own, by importing a file or saving your own changes.

A preset is a list of setting names and values:

```json
{
  "id": "my-idle-latency",
  "title": "Lower idle wake-up latency",
  "category": "Power Management",
  "platform": "AMD",
  "cpuMatch": null,
  "description": "…",
  "settings": [ { "name": "Global C-state Control", "value": "Disabled", "note": "optional" } ]
}
```

- `category`: Performance, Gaming, Memory, CPU, Boot, Power Management or Custom.
- `platform`: `AMD`, `Intel` or `Any`. `cpuMatch` is an optional regular expression the CPU name must match, with `cpuMatchText` describing it.
- `value`: an option label (`Disabled`), an exact option code (`[00]` or `0x0`), or a number (decimal or `0x` hex).
- `note` (optional): a warning shown under the entry. `section` (optional): a heading the entry is listed under.
- `author` (optional): who wrote the preset.
- `optIn` (optional, per entry): the change starts unticked in the review, for settings that only suit some PCs.
- `preserveOverclocks` (optional): the preset never changes overclocking or memory-training settings, even if it lists
  one. This covers clocks, ratios, voltages, PBO, Curve Optimizer, EXPO, timings, Memory Context Restore and Power Down.

Labels match ignoring case and spaces (`1kb` finds `1 KB`), and `Enabled`/`Disabled` find `Enable`/`Disable`, but only when exactly one option matches that way. Anything else counts as not offered rather than guessed.

### Compatibility check

The check compares the preset with the settings read from your PC:

- **Platform or CPU mismatch:** the preset is not compatible and can't be used.
- **Matching:** names match exactly, ignoring case and spacing. A value is only used if this BIOS offers it; otherwise the entry lists the options that are offered.
- **Repeated names:** a name that appears more than once (the same question in several places) has every copy changed, and each copy is listed in the preview.
- **No usable settings:** if none of the preset's settings exist with the values it needs, it's not compatible.

### Importing presets

**Security changes are opt-in.** Any preset change that switches off a security protection (named as one, or listed under a "Security" section by its author) starts **unticked** in Review & apply, with a note saying why. It's only written if you tick it.

**Overclocking settings are opt-in.** A change to a clock, ratio,
voltage, power limit, PBO/EXPO/XMP, memory timing or memory-training setting (the same broad match `preserveOverclocks`
uses) also starts **unticked**, with a note that a value that doesn't suit the hardware can stop the PC from booting.

You can import presets as Amethyst `.json`, or as text, the format other SCEWIN tools use:

```
# First two comment lines become the description
# --- Power ---                     a section heading
Global C-state Control | Disabled
Maximum Payload | 4096 | WARN="Test carefully."   an optional warning
```
 **New from my changes…** saves the pending changes as your own preset. Your presets are stored in `bios/presets/`.

## Import and export

- **Dropping or importing a SCEWIN script (`.txt`):** it's saved as an imported backup, and you can review how it differs from your current settings.
  - **Same `HIICrc32`:** settings are matched by token and offset.
  - **Different `HIICrc32`:** settings are matched only by names that appear once in both files, with values this BIOS offers. Everything else is counted as unmatched, not guessed.
- **Export current** and **Export** (on a backup) save a SCEWIN script that you can import with SCEWIN directly.
- Presets export as `.json`.

## Where things are kept

Everything lives under `bios/` in the data folder, so app updates never touch it:

| Path | What it holds |
|---|---|
| `current.txt`, `current.json` | The last read |
| `backups/*.txt`, `*.json` | Backups and their details (board, BIOS version, layout, count, note) |
| `runs/*.json` | Apply records, including the check after a restart |
| `presets/*.json` | Your presets |
| `logs/*.log` | SCEWIN's output for every run |
| `scewin/` | Your own copy of SCEWIN, if you put one there |

## Not supported

- Running SCEWIN's `/cpwd` (BIOS admin password) options, PLDM tables, or `/reboot`.
- Editing values that aren't a list or a plain number.
- Downloading SCEWIN or presets from anywhere.
