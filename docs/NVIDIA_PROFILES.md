# NVIDIA profiles

## For users

The NVIDIA Profiles page lists:

- **Bundled** profiles, which ship with each Amethyst release. The collection version is shown in the list.
- **Imported** profiles: `.nip` files you've dropped onto the window or added with **Import .nip**. These are stored in your data folder and are never touched by app updates.

For a selected file you can inspect every setting, choose which profiles inside it to apply, export it, compare it with another file, or export the values currently in your driver.

Each profile says what it reaches: **global** (every game and program without a setting of its own) or **only the listed programs**. Settings that NVIDIA Profile Inspector has no public name for are counted and marked, because what they do isn't documented. A setting your driver doesn't know is reported as failed when you apply, not skipped silently.

**Apply** needs admin rights. Before writing, Amethyst records the current driver value of every setting it will change. Each apply appears under *Applied profiles and backups* with a **Roll back** button, which puts the driver back exactly as it was, including removing profiles that Amethyst created.

Amethyst never downloads NVIDIA profiles. They come only from app releases and your own imports.

## For maintainers: updating the bundled collection

The collection lives in `profiles/nvidia/`. Every file there is embedded in the build.

1. Export your profiles from NVIDIA Profile Inspector (**Export user defined profiles** or **Export current profile**). This gives `.nip` files.
2. Put them in `profiles/nvidia/`. Use plain file names without spaces if you can.
3. List them in `profiles/nvidia/collection.json` and bump `version`:

```json
{
  "version": "2026.12",
  "notes": "Free-form notes, not shown in the app.",
  "profiles": [
    { "file": "mygame.nip", "title": "My Game", "description": "V-Sync off and a 141 fps frame cap." },
    { "file": "base-profile.nip", "title": "Base profile", "description": "Global defaults: shader cache size, power mode." }
  ]
}
```

4. Run `dotnet test`. Every bundled file is parsed, and a broken or missing file fails the build.
5. Release as normal (see [RELEASING.md](RELEASING.md)).

On first launch of a new version, the app unpacks the collection to `nvidia/bundled/<version>/` in the data folder. The previous version's files are kept, so users can compare old and new versions of a profile.

### What's read from a .nip file

- Settings of type `Dword`, `Qword` (64-bit), `String` and `Binary`. `AnsiString` settings are reported as unsupported. Binary values are read and written as base64, like Profile Inspector does; the `0x…` form Amethyst 0.8.0 and earlier wrote is still read.
- `ExecutableFindFiles`: Profile Inspector's "only match this exe when this file is in the same folder" condition (NVAPI's `fileInFolder`). It's applied with the executable, so generic names such as `cod.exe` only match the intended game.
- Files saved as UTF-8 or UTF-16 both import, whatever encoding the XML declaration claims.

### Tips

- The version string is shown to users, so use something meaningful like a date.
- A profile named `Base Profile` applies globally. Mention that in its description.
- Settings are identified by numeric ID. A setting removed by a newer driver will show as failed for that setting only, so check after major driver releases.
