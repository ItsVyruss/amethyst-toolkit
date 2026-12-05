## Amethyst Toolkit 0.1.7

### New

- **Playbook progress bar.** Applying a playbook now shows a progress card with a percentage, a bar and the action it's on (for example "Action 37 of 212"). Downloading a playbook update shows its percentage too.
- **Restore points are your choice.** Before a playbook or a risky tweak, Amethyst asks whether to create a restore point: **Create restore point**, **Skip** or **Cancel**. Amethyst keeps its own backup of every value it changes either way.

### Fixes

- **No more getting stuck on a restore point.** On some PCs and virtual machines Windows never finishes creating one. Amethyst now stops waiting after 2 minutes and asks whether to continue without it.
- **Settings and backups are never silently lost.** A settings or backup file that can't be read is kept as a `.corrupt` copy instead of being overwritten.
- **Undoing a tweak no longer reports a false failure** when your original values already matched the tweak.
- **Downloads can't hang.** An update or playbook download that stalls for 60 seconds, or ends early, now fails with a clear message.
- **Safer portable updates.** If replacing a file fails partway, the previous version is put back.
- **Buttons no longer stay disabled after an unexpected error**, and the playbook update check always clears its loading bar.
- Log and history lines are no longer lost when the app and its administrator helper write at the same moment.

Update from **Settings → Download and install**. The download is checked against `SHA256SUMS.txt` before it runs, and your settings, backups and imported profiles are kept.
