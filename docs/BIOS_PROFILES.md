# BIOS profiles

A profile says which BIOS settings are worth changing on which boards, and why. It's a JSON file with names, option labels and explanations. Nothing in it is run.

## Format

```json
{
  "schema": 1,
  "id": "community.example-board",
  "version": 1,
  "title": "Example board",
  "author": "Your name or alias",
  "updated": "2027-01-01",
  "verification": "unverified",
  "match": {
    "makers": ["ASUS"],
    "models": ["EXAMPLE B650-BOARD"],
    "biosFrom": "3000",
    "biosTo": "3099"
  },
  "settings": [
    {
      "id": "cppc",
      "title": "CPPC",
      "category": "CPU",
      "relevance": "performance",
      "names": ["cppc"],
      "values": ["Enabled", "Auto"],
      "policy": "eligible",
      "why": "What the setting does.",
      "benefit": "What you gain, and who gains it.",
      "downside": "What can go wrong.",
      "confidence": "medium",
      "source": "https://docs.kernel.org/admin-guide/pm/amd-pstate.html"
    }
  ],
  "tests": [],
  "changes": ["1: First version."]
}
```

The board above is made up. Unknown fields are refused, so a typing mistake shows up.

### `match`

| Field | Meaning |
|---|---|
| `makers` | As Amethyst writes them: ASUS, ASRock, MSI, Gigabyte, Biostar… |
| `models`, `boardCodes` | Exact models, or MSI's `MS-7D91` style codes |
| `revisions` | Only these board revisions |
| `bios` | Exact BIOS versions |
| `biosFrom`, `biosTo` | A range, both ends included |
| `biosFamilies` | What the versions of one firmware line start with |
| `chipsets`, `platforms`, `cpu` | For baselines |

A board profile names one maker and says which BIOS versions it's for. A chipset profile names its makers. A platform profile names only platforms. Only a board profile can be `verified`, and then needs an entry in `tests` with board, bios, date and result.

### `settings`

| Field | Meaning |
|---|---|
| `id` | Use the existing id if the general rules or a baseline already have the setting |
| `category` | CPU, Memory, PCIe and GPU, Boot and system, Virtualization, Power management, Security |
| `relevance` | `performance`, `compatibility`, `security`, `convenience`, `none`. Use `none` unless a source shows a gain |
| `names` | What the BIOS calls it, in small letters, as in the export |
| `values` | Option labels that are right, best first. Empty: explained, nothing recommended |
| `policy` | `eligible`, or `review` for one that must be chosen on its own |
| `risk` | `low`, `caution`, `high`. Can raise the risk Amethyst works out, not lower it |
| `requires`, `conflictsWith` | Ids of settings that must be right too |
| `needs` | `gpu`, `uefi` |
| `default` | The board's default, if the export doesn't say |
| `tokens` | `hiiCrc32`, `token`, `offset` for one BIOS build. The name still has to match |

### What is refused

- Values for voltages, clocks, ratios, memory profiles and timings, PBO, Curve Optimizer and power limits
- Turning off a security feature
- Numbers or codes instead of labels
- Regular expressions, and sources that aren't https

Never guess a name, value or token. Copy them from an export of that board.

## Make and test one

1. On the board, scan on the BIOS Optimizer page. Look up exact names and options under **All settings**.
2. Write the profile. Only add a value you have documentation for.
3. Check it:

   ```powershell
   dotnet run --project tools/ReleaseTool -- check-profiles my-profile.json
   ```

4. Import it (Profiles tab, or drop the file on the window). It's marked **Unverified** and nothing in it is ticked, whatever the file claims.
5. Use **Dry run** first, then apply one setting at a time. Restart and **Confirm now**.
6. Save the result with **Report…** under Activity.

A wrong BIOS setting can stop a PC from starting. Know how to clear CMOS on that board before you test.

## Submit one

Open an issue with the **BIOS profile or compatibility report** form and paste the report and the profile. **Don't attach a full BIOS export**: it can contain serial numbers. The report has the board, BIOS version, processor and results, and nothing that identifies you.

## For maintainers

**Review.** Check every source, compare names with the report, and ask for a report from the exact board and BIOS version. Set `documented` when sources support the values, `verified` only with a recorded test that survived a restart. Raise `version` and add a line to `changes` on every edit.

**Built-in baselines** go in `definitions/bios/profiles/` and ship with the app. Approved board profiles go in `bios-profile-package/profiles/`. CI checks both.

**New chipset or platform:** add it to `definitions/bios/chipsets.json`, and a new socket or processor to `BoardDetection`.

**Signing key, once.** Online updates are off while `AppInfo.BiosProfileSigningPublicKey` is empty: nothing is downloaded and every package is refused.

1. `dotnet run --project tools/ReleaseTool -- keygen bios-profiles.pem`. Keep the private key offline. Never commit it, and don't reuse the release key.
2. Put the public key in `AppInfo.BiosProfileSigningPublicKey` and release the app.

**Publish a package.**

1. Raise `sequence` in `bios-profile-package/package.json` and describe the changes in `changes`.
2. Build and sign it:

   ```powershell
   dotnet run --project tools/ReleaseTool -- pack-profiles bios-profile-package bios-profile-package/bios-profiles.json
   ```

   ```powershell
   dotnet run --project tools/ReleaseTool -- sign bios-profile-package/bios-profiles.json bios-profiles.pem bios-profile-package/bios-profiles.json.sig
   ```

3. Commit both files to `main`. The app checks at most once a day, when the BIOS page is opened and update checks are on, or when asked.

The app checks the signature before it reads the file, and again every time it loads it. One invalid profile refuses the whole package. A lower sequence is refused, so a withdrawn profile can't come back.

**Withdraw a profile.** Add `{ "id": "…", "upTo": 2, "reason": "…" }` to `revoked`. `upTo` covers that version and older ones, 0 covers all. It also stops built-in and imported profiles with that id. Publish a new package.
