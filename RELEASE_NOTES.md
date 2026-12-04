## Amethyst Toolkit 0.1.3

### New: BIOS settings (SCEWIN)

A new **BIOS (SCEWIN)** page under System reads, backs up and changes BIOS settings on AMI Aptio boards through AMI's SCEWIN.

- **Bring your own SCEWIN.** SCEWIN is AMI's software and can't be redistributed, so Amethyst never bundles or downloads it. Point the page at your copy, or put `SCEWIN_64.exe` and its two drivers in `bios\scewin\` in the data folder. A copy only runs if Windows confirms it's signed by AMI.
- **Presets** by category, each checked setting by setting against your BIOS. Settings your board doesn't have, or values it doesn't offer, are listed rather than guessed. Includes Lawliet's AM5, Intel desktop and Intel laptop configs.
- **All settings:** search every setting SCEWIN exports, see the current and available values, and change one at a time.
- **Review before writing.** Every change is shown current → new with a risk label. Changes that switch off a security protection (Secure Boot, TPM, memory encryption, virtualization and similar) start unticked; they're only written if you tick them.
- **Backed up and verified.** Each write re-reads first, saves a backup, writes only your selected changes, then reads back and reports each one as *Written* or *Not written*. After a restart, **Confirm now** checks whether the firmware kept them.
- **Backups and import/export** of SCEWIN scripts and presets, including drag and drop.

Writing BIOS settings can stop a PC from booting until the BIOS is reset. Read the review list, and keep a backup.

Update from **Settings → Download and install**. The download is checked against `SHA256SUMS.txt` before it runs, and your settings, backups and imported profiles are kept.
