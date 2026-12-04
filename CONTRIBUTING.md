# Contributing

Thanks for helping. Amethyst Toolkit changes people's systems, so the bar is: **every option does exactly what it says, can be undone, and reports honestly.**

## Ground rules

- **No fake toggles.** Anything shown in the UI must have a real effect and must read back its real state.
- **Reversible by default.** Toggle tweaks must be undoable. One-off actions (cleanup, repairs) must say clearly that they can't be undone.
- **Never weaken security by default.** No tweaks that disable Defender, the Firewall, SmartScreen, UAC or security updates, or that block Windows Update. Browser modules must not touch Shields, Safe Browsing or the updater.
- **No background components.** No services, scheduled tasks, startup entries or telemetry.
- **Explain consequences.** Descriptions are written for non-experts: what it does, what you lose, and when to bother.
- **Cite your source.** For any registry value or policy, link to documentation (Microsoft Learn, a vendor policy list) in your pull request.

## Workflow

1. Fork, then create a branch.
2. Make your change. Most tweak work is JSON only: see [docs/ADDING_TWEAKS.md](docs/ADDING_TWEAKS.md).
3. Run `dotnet test`. The definition tests check every JSON file (ids, paths, value types, presets, conflicts).
4. Run the app and try your change: apply it, check the state, undo it, and check it again.
5. Open a pull request saying what you tested, and on which Windows build.

## Code style

- C# with nullable enabled. Keep engine code in `Amethyst.Core` and UI code in `Amethyst.App`.
- Don't swallow exceptions. Log them, and surface a clear message to the user.
- Keep dependencies minimal and free (MIT, Apache or similar).

## Reporting bugs

Use the issue templates. Attach the log from **Settings → Open logs** (logs contain no personal data beyond file paths, but check before posting).
