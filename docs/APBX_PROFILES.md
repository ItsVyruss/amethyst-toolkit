# Playbooks (.apbx)

AME Wizard playbooks (`.apbx`) are supported. This page describes what was verified about the format, and how Amethyst handles it.

## The format

- An `.apbx` file is a **7-Zip archive**, encrypted with the password `malte` (headers may be encrypted too). Amethyst also accepts unencrypted archives.
- `playbook.conf` (XML) holds metadata: `Name`, `Username`, `Title`, `ShortDescription`, `Description`, `Version`, `UniqueId`, `Git`, `Website`, `SupportedBuilds`, `Requirements`, and `FeaturePages` (the options the user picks).
- `Configuration/main.yml` lists `actions:`. Each action is a YAML tag such as `!registryValue:` or `!service:`. `!task: {path: ...}` includes another YAML file. Actions can be conditional with `option`, `options`, `builds`, `cpuArch`, `oobe` and `iso`.
- Checkbox options are on by default unless `IsChecked="false"`. Radio options use the page's `DefaultOption`.
- **Updates.** If `Git` points to a GitHub repository, AME's convention is that its latest release tag equals the playbook `Version` and contains exactly one `.apbx` asset. Amethyst follows that convention.

Sources: the AME documentation at <https://docs.amelabs.net/> and the [trusted-uninstaller-cli](https://github.com/Ameliorated-LLC/trusted-uninstaller-cli) source.

## What Amethyst does with it

| Step | Behaviour |
|---|---|
| Import | Copies the original file to `playbooks/<id>/<version>/original.apbx` and extracts it alongside. **Nothing is applied.** The archive is unpacked to a temporary folder first and swapped in only when that succeeds, with a limit of 50,000 files and 4 GB. Importing a newer version keeps the older one, and the active version doesn't change. |
| Inspect | Shows metadata, options, and every action with whether it will run on this PC (by option, build and so on), plus how many actions can't be rolled back. Individual actions can be turned off. |
| Check for updates | At launch (can be turned off in Settings) or on demand. The Amethyst OS playbook checks [ItsVyruss/Amethyst-OS](https://github.com/ItsVyruss/Amethyst-OS/releases); other playbooks use their `Git` field. Shows the active and available versions and the release notes. |
| Download and install | Downloads the new `.apbx` from the GitHub release, checks it against the digest GitHub publishes and its size, confirms it's a readable playbook and the same playbook, and imports it as a new version beside the current one. Then it shows what changed and asks before switching. **It never applies anything.** |
| Compare and switch | Shows added and removed actions and changed metadata between two versions before you switch. Your option choices and turned-off actions carry over; actions are matched by content, so a turned-off action stays off if it still exists. |
| Apply | Runs the active version with your options, after a restore point. Every run is recorded under *History*. |
| Check now | Re-reads everything the latest run changed (registry values and keys, service startup types, scheduled task states) and reports how many changes are still in place and which were changed back. Read-only. The result is saved and shown under the run in *History*. |
| Roll back | Undoes a run's registry, service and scheduled-task changes, newest first. |

### Results

A run's result is **Applied** only when every action that should have run did. Any failed or unsupported action makes it **Partly applied** (or **Not applied** if nothing went on). The apply dialog and *History* list counts for applied, failed, unsupported and skipped actions, and *Details* lists each one with its reason.

Skipped actions come in two kinds:

- **Skipped by conditions:** the playbook's option or Windows build rules say it doesn't apply.
- **Skipped (not found or protected):** there was nothing to change on this PC, or Windows refused the change. These don't count as failures, and nothing is added to the rollback. This covers:
  - deleting a registry value or key that isn't there;
  - a service or scheduled task that isn't installed;
  - a registry key, service or task that Windows protects (access denied, typically TrustedInstaller-owned).

  Setting a value still creates it, and its key, when missing. A value with invalid data (for example text for a `REG_DWORD`) is the playbook's mistake and is reported as failed.

### Supported actions

| Action | Notes | Rollback |
|---|---|---|
| `registryValue` | add, set, delete. Non-current-user `scope` values are applied to the current user only, and this is noted in the results. | Yes |
| `registryKey` | add, delete (the tree is exported first) | Yes |
| `service` | startup changes and stop/start. **Delete is refused.** | Startup: yes |
| `scheduledTask` | enable, disable, delete (the XML is exported first) | Yes |
| `taskKill` | | No |
| `file` | delete. System-critical paths are refused. | No |
| `run`, `cmd`, `powerShell` | Run as administrator, not TrustedInstaller | No |
| `appx` | remove | No |
| `writeStatus`, `status` | Ignored (they only control AME's progress display) | — |

Anything else (for example `systemPackage`, `software`, `download`) is listed as **unsupported** and skipped. It's never reported as done.

### Known limitations

- **No TrustedInstaller.** Some playbooks change keys or files only TrustedInstaller can touch. Protected registry keys, services and tasks are skipped and listed as protected; other protected changes (files, commands) fail and are reported per action. Use AME Wizard when you need those.
- Commands, file deletions and app removals can't be rolled back. The action list marks them, and the apply dialog repeats the count.
- Only GitHub is supported as an update source.

## The Amethyst OS playbook

The official playbook (`<Name>Amethyst</Name>` in playbook.conf) always updates from the latest published release of [ItsVyruss/Amethyst-OS](https://github.com/ItsVyruss/Amethyst-OS/releases), whatever its `Git` field says. Each Toolkit release also carries that playbook as an asset (see [RELEASING.md](RELEASING.md)).

- **Versions come from the release tag.** The playbook's own `<Version>` is just `1`, so a downloaded update is stored as the tag's version (`1.0.3`). A file you import by hand uses a version in its name when that version extends playbook.conf's, so `Amethyst.OS-v1.0.3.apbx` imports as `1.0.3`. Otherwise it's playbook.conf's version.
- **Same file, any name.** Importing a file that's already here under another version, or a release whose digest matches one you have, is recognised and not added again.
- **Nothing is overwritten.** Each version keeps its own folder. Your option choices and turned-off actions carry over. A version with the same name but a different file is refused, not replaced.
- **Failures change nothing.** No network, GitHub's hourly limit for unauthenticated requests (60), a missing or ambiguous `.apbx`, a checksum mismatch, a damaged archive or a different playbook: each is reported under the playbook, and nothing is added or switched. A failed check keeps any update found earlier.
