## Amethyst Toolkit 0.2.0

A redesigned interface: a darker, quieter look, search across everything, a dashboard that shows what's applied on your PC, and a status for every playbook action.

### New look

- Near-black background with a purple accent, flatter panels and smaller, calmer text.
- The sidebar is grouped into **Optimize**, **Profiles** and **System**, and collapses to icons with the button at the top. Amethyst remembers your choice.
- A top bar with search, a status line (tweaks applied, and whether Amethyst is running as administrator), notifications and a settings shortcut.

### Search everything (Ctrl+K)

- Find tweaks, maintenance actions, playbooks and their options, GPU profiles, BIOS presets and settings, app settings and the documentation from one box.
- Partial words work and matches are highlighted. Use the arrow keys to move, Enter to open and Esc to close.
- Opening a tweak takes you to it with its details open and highlighted. Playbooks, GPU profiles and BIOS items open already selected.

### Dashboard

- How much of each area is applied (Privacy, Performance, Gaming and so on, installed apps and each imported playbook), read from your PC. Click a row to open that area.
- **Recommended for your system**: recommended tweaks that aren't applied yet, each with what it does, the benefit, and **Details** and **Apply** buttons. Apply asks for confirmation and backs up first, just like on the tweak's own page.
- Your PC at a glance: processor, graphics, memory, Windows, motherboard, BIOS, active power plan and Amethyst version.
- Recent activity, with a link to the full history.

### Windows Optimization

- The Privacy, Performance, Gaming, Network, Explorer, Windows Update and Maintenance pages are now one page, grouped by category, with a category picker.
- Filter by **Applied**, **Not applied**, **Recommended**, **Needs attention**, **Restart required** or **Unsupported**, each with a count. Filters combine with the search box.
- Details now show which Windows versions a tweak works on and whether it needs administrator rights.

### Playbooks

- **Status on this PC**: every action of a playbook is listed as Applied, Restart required, Not applied, Needs attention, Unsupported or Unknown, with the reason. Only actions that were read back and found in place count as applied. Commands, file deletions and app removals leave nothing to read back, so they show as Unknown rather than being assumed.
- **Check status** also reads scheduled tasks.

### History

- A new page lists every playbook run, with **Roll back**, and every change Amethyst has made, with a filter box.

### Unchanged

APBX import and reapply, NVIDIA profiles, BIOS / SCEWIN, Startup Apps, Power Plans, updates, and all your settings, backups and history carry over as they are.

### Known issues

- Amethyst uses a little more memory than 0.1.9: about 40 MB of its own memory at idle and up to about 50 MB after opening every page.
- The dashboard's playbook rows don't read scheduled tasks, so task actions show as unverified until you use **Check status** on the Playbooks page.
- BIOS settings appear in search only after they've been read on the BIOS page.

Update from **Settings → Download and install**. The download is checked against `SHA256SUMS.txt` before it runs, and your settings, backups and imported profiles are kept.
