## Amethyst Toolkit 0.4.1

A maintenance release, built with the latest Amethyst OS playbook. There are no app changes from 0.4.0.

- The download carries the latest Amethyst OS playbook (v1.0.8) in an **Amethyst OS Playbook** folder next to the app.

If you're updating from before 0.4.0, here's what 0.4.0 brought:

### Amethyst Toolkit 0.4.0

The Amethyst OS playbook now comes inside the download, there's one portable download instead of an installer, and playbook imports are much faster.

### Amethyst OS playbook included

- The download carries the latest Amethyst OS playbook (v1.0.8) in an **Amethyst OS Playbook** folder next to the app.
- On first start it's added to the Playbooks page automatically. Nothing is applied until you choose to apply it.
- It's added only once: if you remove it, it doesn't come back. If you already have Amethyst OS in the app, your copy is left alone and keeps updating from GitHub.

### One portable download

- Releases are now a single portable zip. Unzip the folder anywhere and run `AmethystToolkit.exe`. Settings and backups stay in a `Data` folder next to it.
- There is no installer any more. Copies installed with an earlier setup keep working, update from the zip, and keep their settings and backups where they were.

### Faster, clearer imports

- Importing a large playbook is much faster: a 1,500-file test playbook went from 101 seconds to under 1 second. Imports no longer freeze the window.
- Dropping files on the app now says what happened to each one: imported, already there, skipped and why. Files the app can't open show a no-drop cursor.
- NVIDIA profile files that are too large to be real profiles are refused instead of being read.
- The BIOS page imports every dropped file, even when one of them opens a review.

### Fixes

- Maintenance: a DISM repair that needs a restart now says so, instead of being reported as a failure. System File Checker output is readable.
- Updates: a release check retries once after a temporary network or GitHub error. Declining the permission prompt during an update counts as a cancel, not an error.
- BIOS: in imported or custom presets, overclocking-related settings start unticked, so you opt in to each one.

### Unchanged

Tweaks, the GPU Driver Debloater, NVIDIA profiles and History & Rollback work as in 0.3.0.
