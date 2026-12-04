## Amethyst Toolkit 0.1.5

### Amethyst OS playbook

- **Bundled with every release.** Each release now includes the latest Amethyst OS playbook from [ItsVyruss/Amethyst-OS](https://github.com/ItsVyruss/Amethyst-OS/releases), named with its version (for example `Amethyst.OS-v1.0.3.apbx`). It's fetched and checked when the release is built.
- **Updates from the official source.** The Amethyst playbook now checks the latest Amethyst-OS release. The playbook page shows your version, the available version and the release notes.
- **Download and install** downloads the new version, checks it against GitHub's checksum and that it's the same playbook, and adds it beside your current version. It then shows what changed before switching. Nothing is applied until you press Apply, and your option choices and turned-off actions carry over.
- **Versions match the releases.** Downloaded updates use the release version (1.0.3), and a file named like `Amethyst.OS-v1.0.3.apbx` imports as that version. Importing a file you already have, under any name, is recognised.
- **Clear errors.** No connection, GitHub's hourly limit, a release without a playbook, or a damaged or mismatched download is reported, and nothing is changed.

Update from **Settings → Download and install**. The download is checked against `SHA256SUMS.txt` before it runs, and your settings, backups and imported profiles are kept.
