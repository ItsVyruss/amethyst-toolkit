# BIOS profiles

Source of the signed profile package Amethyst can download. It is empty: no board profile has been tested and approved yet, and no signing key has been set up, so the app doesn't look here.

- `profiles/`: one approved profile per file.
- `package.json`: the package's sequence number, withdrawn profiles and changelog.
- `bios-profiles.json` and `bios-profiles.json.sig`: the built package and its signature, once there is one.

How to write, test, submit, review, sign and withdraw profiles: [docs/BIOS_PROFILES.md](../docs/BIOS_PROFILES.md).
