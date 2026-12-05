## Amethyst Toolkit 0.1.6

### Fixes

- **Restore points no longer show as failed when they were created.** Some Windows builds report "Invalid parameter" while still creating the restore point. Amethyst now checks whether a new restore point actually appeared and reports it as created when it did. If none appears, it still says so and asks before continuing.

Update from **Settings → Download and install**. The download is checked against `SHA256SUMS.txt` before it runs, and your settings, backups and imported profiles are kept.
