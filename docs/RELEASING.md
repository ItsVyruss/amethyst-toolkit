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
   - fetches the Amethyst OS playbook (see below), and stops if it can't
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
Amethyst.OS-v1.0.3.apbx   (the Amethyst OS playbook; name and version come from its own release)
SHA256SUMS.txt
SHA256SUMS.txt.sig        (only when signing is set up)
```

## The bundled Amethyst OS playbook

Every release carries the latest Amethyst OS playbook from [ItsVyruss/Amethyst-OS releases](https://github.com/ItsVyruss/Amethyst-OS/releases). Nothing is stored in this repository; the workflow fetches it each time:

1. It reads the latest **published** release of `ItsVyruss/Amethyst-OS` through the GitHub API, using the workflow's own token (its limit is far higher than the 60 an hour unauthenticated requests get).
2. That release must have one `.apbx` asset, or, when it also carries add-on profiles, exactly one named `Amethyst.OS.apbx` (the main playbook). It's downloaded with `gh release download`.
3. `ReleaseTool check-playbook` checks it against the SHA-256 digest GitHub publishes for the asset. It then opens it with the app's own `.apbx` reader and requires the official playbook (`<Name>Amethyst</Name>`) with at least one action.
4. It's attached under its original name, with `-v<release version>` added when the name doesn't already end in the version (`Amethyst.OS.apbx` becomes `Amethyst.OS-v1.0.3.apbx`; `Amethyst-v1.0.4.apbx` stays as it is), and listed in `SHA256SUMS.txt`.

If any step fails (no release, no `.apbx` asset or several without one `Amethyst.OS.apbx`, download error, digest mismatch, unreadable archive, wrong playbook), the release fails and nothing is published. To bundle a new playbook, publish its release in Amethyst-OS first, then release the Toolkit.

To run the same check locally:

```powershell
gh release download -R ItsVyruss/Amethyst-OS -p "*.apbx" -D playbook-download
dotnet run --project tools/ReleaseTool -- check-playbook playbook-download/Amethyst.OS.apbx sha256:<digest from the release> dist/Amethyst.OS-v1.0.3.apbx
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
