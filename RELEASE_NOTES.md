## Amethyst Toolkit 0.8.1

Safer backups, better recovery after a crash, and the Amethyst OS 1.4.0 playbook. Your settings, backups, profiles and applied tweaks carry over.

### New

- **Amethyst OS 1.4.0 is included**, in the **Amethyst OS Playbook** folder next to the app. If you already have an older version in your library, get it with **Check all for updates** on the Playbooks page. What changed is in the [Amethyst OS release notes](https://github.com/ItsVyruss/Amethyst-OS/releases/tag/v1.4.0).
- **Interrupted playbook runs can be rolled back.** If Amethyst or Windows stops during a run, Amethyst tells you afterwards and still has the original values.
- **Graphics card temperature and fan speed** in the Resource Monitor, if your card reports them.
- **System Information** also lists your screens with their refresh rates, and the date of your graphics driver.

### Safer

- Original values are saved before a tweak, playbook or NVIDIA profile changes them. If a tweak's originals can't be saved, nothing is changed.
- A backup file that is locked by another program is no longer mistaken for an empty one and overwritten.
- Windows' own programs and DLLs are always loaded from the Windows folder, never from the folder Amethyst is in.
- SCEWIN and driver installers can't be swapped between the signature check and the start.

### Fixed

- NVIDIA profiles: binary settings in `.nip` files now use the same format as NVIDIA Profile Inspector. Comparing a file that lists a profile twice no longer crashes.
- A graphics driver download that stopped right at its end now starts over instead of failing every time.
- The Graphics page no longer crashes while another graphics job is running.
- Rolling back a playbook keeps values that other programs have since stored in a key the playbook created.
- Scheduled tasks are no longer shown as off when only one of their triggers is off.
- Messages from Windows are read correctly when Windows isn't in English.

### Faster

- About 26 MB less memory in use after a scan (214 MB before, 188 MB now, measured on one PC).
- Registry settings are read faster in keys that hold many values.
