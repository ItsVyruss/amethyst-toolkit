## Amethyst Toolkit 0.1.2

### Playbooks

- **Check now.** History has a new button that re-reads everything the latest run changed: registry values and keys, service startup types and scheduled tasks. It tells you how many changes are still in place and lists any that were changed back, for example by a Windows update. It only reads; it changes nothing.
- **Clearer results.** A run only shows as *Applied* when every action that should have run did. If any action failed or isn't supported, it shows as *Partly applied*. The result dialog lists every action that didn't go on, with the reason.
- **Missing or protected entries are skipped, not failed.** These cases are now listed as skipped with a reason, and nothing is added to the rollback:
  - deleting a registry value or key that isn't there;
  - a service or scheduled task that isn't installed;
  - a registry key, service or task that Windows protects.

### Other

- Release notes in **Settings** now show as formatted text.

Update from **Settings → Download and install**. The download is checked against `SHA256SUMS.txt` before it runs, and your settings, backups and imported profiles are kept.
