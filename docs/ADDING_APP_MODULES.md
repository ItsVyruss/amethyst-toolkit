# Adding app modules

An app module is a definition file in `definitions/apps/` with `"group": "app"`. Each one gets its own page under DEBLOAT & APPS in the sidebar, after Playbooks, using the same tweak engine as the Windows tweaks. `brave.json` is the reference.

## File layout

```json
{
  "id": "brave",
  "title": "Brave Browser",
  "description": "Shown under the page title. Say what is never touched.",
  "group": "app",
  "order": 1,
  "app": {
    "name": "Brave",
    "publisher": "Brave Software",
    "detectPaths": [
      "%ProgramFiles%\\BraveSoftware\\Brave-Browser\\Application\\brave.exe",
      "%LocalAppData%\\BraveSoftware\\Brave-Browser\\Application\\brave.exe"
    ],
    "restartHint": "Restart Brave for changes to take effect. You can confirm them at brave://policy.",
    "policyNote": "Optional extra note shown in the banner."
  },
  "presets": [
    { "id": "privacy", "name": "Privacy", "description": "...", "tweaks": ["brave.p3a", "brave.metrics"] }
  ],
  "tweaks": [ ... ]
}
```

- `detectPaths` can use environment variables. The page shows whether the app is installed. Tweaks can still be applied if it isn't, because policies take effect once it's installed.
- Presets only *select* switches. The user still reviews them and presses Apply. Nothing is applied automatically.
- Tweaks use the format described in [ADDING_TWEAKS.md](ADDING_TWEAKS.md). Set `"restart": "app"` so the user is told to restart the app.

## Use official mechanisms

Prefer, in this order:

1. **Enterprise policies** documented by the vendor (Chromium-based browsers: `HKLM\SOFTWARE\Policies\<Vendor>\<Product>`; Brave documents its own in the "Group Policy" article on support.brave.com). They're stable, reversible and visible to the user (for example at `brave://policy`).
2. Documented per-user settings in the registry.
3. Nothing else. Don't patch files, edit app databases or delete app components. Those break on updates and can't be verified.

## Things a module must never do

- Turn off security features (for example Brave Shields, Safe Browsing, site isolation).
- Turn off the app's updater.
- Remove features the user needs to keep using the app normally.

## Ideas for future modules

| App | Mechanism |
|---|---|
| Google Chrome | Chrome enterprise policies (`HKLM\SOFTWARE\Policies\Google\Chrome`) |
| Microsoft Edge | Edge policies (`HKLM\SOFTWARE\Policies\Microsoft\Edge`), such as shopping assistant, sidebar, startup boost |
| Discord, Steam | No policy support. Only documented settings, and only if they can be read back reliably. |
