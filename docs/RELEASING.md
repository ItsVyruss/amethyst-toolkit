# Releasing

Releases are built by GitHub Actions from a version tag. Installed copies of the app find them through the public GitHub Releases API, so no server, API key or paid service is involved.

## One-time setup

1. Push the repository to `github.com/ItsVyruss/amethyst-toolkit` and make it **public**. Update checks use unauthenticated requests, which only work on public repositories. If you rename the repository, change `AppInfo.Repository` in `src/Amethyst.Core/AppInfo.cs`.
2. **Optional but recommended: signing.** Checksums protect against corrupted downloads. A signature also protects against someone who gains the ability to upload release assets.
   ```powershell
   dotnet run --project tools/ReleaseTool -- keygen signing-key.pem
   ```
   - Paste the printed public key into `AppInfo.ReleaseSigningPublicKey`.
   - Add the contents of `signing-key.pem` as a repository secret named `AMETHYST_SIGNING_KEY` (Settings → Secrets and variables → Actions).
   - Store the file offline, then delete it from your working folder. `.gitignore` excludes `*.pem`, but don't rely on that.

   Once a build that includes the public key is released, **every later release must be signed** or those builds will refuse to update. If the key is lost, users have to download the next version manually.

## Each release

1. Bump `<Version>` in `Directory.Build.props` (it's also set from the tag in CI, but keeping them in sync avoids confusion).
2. If you changed the NVIDIA collection, bump `version` in `profiles/nvidia/collection.json`.
3. Optionally write `RELEASE_NOTES.md` in the repository root. It becomes the release notes and is shown in the app's update dialog. Without it, GitHub generates notes from the commits.
4. Commit, then tag and push:
   ```powershell
   git tag v1.2.3
   git push origin v1.2.3
   ```
5. The **Release** workflow:
   - runs the tests
   - publishes a self-contained single-file build
   - zips the portable build (with `portable.txt`)
   - builds the Inno Setup installer
   - writes `SHA256SUMS.txt`, signs it if the secret is set
   - creates the GitHub release with all the assets

Release assets (names must not change, because the app looks for them exactly):

```
AmethystToolkit-1.2.3-portable-win-x64.zip
AmethystToolkit-1.2.3-setup-win-x64.exe
SHA256SUMS.txt
SHA256SUMS.txt.sig        (only when signing is set up)
```

## The Amethyst OS playbook

The playbook is published on its own page,
[ItsVyruss/Amethyst-OS releases](https://github.com/ItsVyruss/Amethyst-OS/releases), and the app updates it from
there (Playbooks → Check for updates).

Every Toolkit release also **carries the latest one inside it**, so a fresh download shows it on the Playbooks page
straight away:

- The Release workflow downloads the latest published Amethyst-OS release's `Amethyst.OS.apbx` and checks it with
  `ReleaseTool check-playbook`: it must match GitHub's sha256 digest, open with the app's reader, be the official
  playbook and contain actions. If any check fails, there is no release.
- It's saved as `Playbooks/Amethyst.OS-v<version>.apbx` next to the exe, in both the portable zip and the installer.
- On first start the app imports it into the library in the background (`BundledPlaybooks`). Importing never
  applies anything. Each bundled file is offered once, so a playbook the user removed doesn't come back. It's
  skipped when the library already has the official playbook, which keeps updating from GitHub.

To check a downloaded `.apbx` by hand:

```powershell
gh release download -R ItsVyruss/Amethyst-OS -p "Amethyst.OS*.apbx" -D playbook-download
dotnet run --project tools/ReleaseTool -- check-playbook playbook-download/Amethyst.OS.apbx sha256:<digest from the release> playbook-download/checked.apbx
```

`playbook-download/` and `dist/` are git-ignored.

## What the app does with a release

1. It fetches `releases/latest` and compares the tag (minus the `v`) with its own version.
2. It shows an update badge in the sidebar. Settings shows the version, the release notes, **Download and install** and **Skip this version**. Nothing happens until you choose, so you can simply leave it for later.
3. On Install, it downloads `SHA256SUMS.txt` and checks the signature if the app has a public key. Then it downloads the package for its build type (installer for installed copies, zip for portable) and checks the SHA-256. A mismatch deletes the file and stops.
4. Installed copies run the setup silently, and the setup relaunches the app. Portable copies swap in the new exe and relaunch. The `Data` folder is never touched.

Pre-releases and drafts are ignored, because `releases/latest` only returns published, non-prerelease releases.

## Testing a build locally

```powershell
dotnet publish src/Amethyst.App -c Release -p:Version=1.2.3 -o publish/app
```

The installer needs [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```powershell
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" /DAppVersion=1.2.3 /DSourceDir="$PWD\publish\app" /DOutputDir="$PWD\dist" installer\AmethystToolkit.iss
```
