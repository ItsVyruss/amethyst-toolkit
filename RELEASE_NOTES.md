## Amethyst Toolkit 0.1.8

A stability release: everything found in a full review of the app is fixed.

### New

- **Battery processor limits.** On laptops, the Power page now has separate processor limits for when you're on battery.

### Fixes

- **Playbook rollback no longer hangs** when the playbook had disabled or removed a scheduled task.
- **Playbooks report real failures when they can't end a process.** Before, every failure was shown as "Was not running".
- **NVIDIA rollback is checked.** After a rollback, Amethyst reads your driver settings back and lists any that didn't return to their old values. A setting listed twice in a profile no longer breaks its rollback.
- **BIOS changes reach every copy of a setting.** Some BIOSes list the same setting more than once; all copies now get the new value. Read-back checks are also more accurate.
- **Undoing the classic right-click menu works without a backup.** The Windows 11 menu comes back.
- **Restart Explorer stays unelevated.** If you run Amethyst as administrator, Explorer no longer comes back running as administrator.
- **Playbook settings are never overwritten.** Option changes you make while a playbook applies or checks for updates are kept, and a removed playbook can't come back.
- **Safer administrator steps.** The administrator helper only runs the exact job Amethyst prepared for it.
- If you elevate with a separate administrator account, file-type registry changes now apply to your own account instead of the administrator's.
- A SCEWIN signature problem is no longer shown as "needs administrator rights".

Update from **Settings → Download and install**. The download is checked against `SHA256SUMS.txt` before it runs, and your settings, backups and imported profiles are kept.
