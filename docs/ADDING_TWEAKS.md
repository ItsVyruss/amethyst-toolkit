# Adding tweaks

Tweaks are JSON. Add an entry to the right file in `definitions/windows/`, run `dotnet test`, and the tweak appears in the app. No UI code is needed.

## A category file

```json
{
  "id": "gaming",
  "title": "Gaming",
  "description": "Shown under the page title.",
  "group": "windows",
  "order": 3,
  "tweaks": [ ... ]
}
```

`group` is `windows` or `maintenance` (these only group the files; where a tweak is shown comes from its `place`), or `app` (see [ADDING_APP_MODULES.md](ADDING_APP_MODULES.md)). Lower `order` values appear first.

## A toggle tweak

```json
{
  "id": "gaming.mouse-acceleration",
  "name": "Turn off mouse acceleration",
  "description": "What it does, in one or two plain sentences.",
  "impact": "What the user loses or gains. Be honest about trade-offs.",
  "audit": "verified",
  "technical": "Which setting it changes and what Windows does with it.",
  "effect": "What to expect. Say so when nothing is measurable.",
  "source": "https://learn.microsoft.com/...",
  "place": "gaming/input",
  "tags": ["Mouse"],
  "since": "0.6.0",
  "risk": "safe",
  "recommended": true,
  "restart": "none",
  "minBuild": 19041,
  "conflicts": ["some.other-tweak"],
  "registry": [
    { "path": "HKCU\\Control Panel\\Mouse", "name": "MouseSpeed", "type": "string", "value": "0", "default": "1" }
  ]
}
```

| Field | Meaning |
|---|---|
| `id` | Unique, `category.short-name`. Never change it after release: backups are keyed by id. |
| `audit` | Required. `verified`, `situational` or `unverified` for a tweak that is offered. `redundant`, `obsolete`, `unsupported` and `harmful` are for retired ones. An unverified tweak can't be recommended. See [TWEAK_AUDIT.md](TWEAK_AUDIT.md). |
| `technical` | Required. How it works. |
| `effect` | Required. The honest expected effect. |
| `source` | An https link to documentation for the setting. Leave it out if there is none; the app then says so. |
| `place` | Required for a release. The subcategory it belongs to, from `Library/Taxonomy.cs`. Leave it out and run the tests to see what the categorizer suggests. |
| `also` | Optional. Other subcategories that list it too. Don't write a second definition. |
| `tags` | Optional. Extra tags from `Library/Tags.cs`. Tags for risk, Windows version, restart, administrator rights and the place are added by themselves. |
| `since` | The version that adds it, for "Recently added". |
| `requires` | Optional: `nvidia`, `amd` or `battery`. Elsewhere it shows as not available. |
| `risk` | `safe` (no realistic downside), `moderate` (a real trade-off), `advanced` (can break things for some people). Moderate and advanced tweaks are listed with their impact in the confirmation dialog and get a restore point first. So does any change that needs admin rights. |
| `recommended` | `true` = recommended for most people, `false` = only if you know you want it, omitted = neutral. "Select recommended" uses this. |
| `restart` | `none`, `explorer`, `signOut`, `reboot`, or `app` (for app modules). |
| `minBuild` / `maxBuild` | Windows build range. Outside it the tweak shows as unavailable. Windows 11 starts at 22000. |
| `conflicts` | Other tweak ids. The user is warned if both are selected. |
| `confirm` | Optional. An extra confirmation message shown before applying. |
| `retired` / `retiredReason` | See "Retiring a tweak" below. |

### What belongs here

Only changes with a real mechanism: a resident process or upload that stops, a documented setting, a security fix, or an honestly labelled preference. No registry "performance" myths (MMCSS `SystemResponsiveness` / Games priority, `NetworkThrottlingIndex`, startup delay, global fullscreen-optimization values), no disabling of demand-start services that never run, and no setting Windows already uses by default. Don't claim FPS, latency or RAM gains that weren't measured. Tuning Windows for performance belongs to playbooks, not to a tweak here, even when the setting is real; `PlaceboAuditTests` rejects the known values.

### Retiring a tweak

Never delete a toggle that has been released: a PC that applied it keeps its backup under the tweak's id, and undo needs the definition. Instead set `"retired": true` and a `"retiredReason"` the user will read. A retired tweak is never applied again (the engine refuses), can't be recommended or listed in a preset, and only appears on its page while it is still applied on this PC *and* the Toolkit holds a backup for it (so the Toolkit applied it itself; a playbook that sets the same value is left alone), with its switch on so it can be turned off (undone). Once undone it disappears.

### Registry entries

| Field | Meaning |
|---|---|
| `path` | Full key path starting with `HKCU\`, `HKLM\`, `HKCR\` or `HKU\`. Any `HKLM` path makes the tweak need admin rights. |
| `name` | Value name. Use `""` for the default value. |
| `type` | `dword`, `qword`, `string`, `expandString`, `multiString` (use `\u0000` between entries), `binary` (hex string). |
| `value` | The target value, as a string. |
| `delete` | `true` means the tweak *removes* the value instead of setting it. |
| `default` | The Windows default, used for undo when there is no backup. `null` means "the value doesn't exist by default", so undo deletes it. |
| `requireKey` | `true` means: if the key doesn't exist, show the tweak as unavailable instead of creating the key. |

`value` must not equal `default`. The tests reject that, because the tweak would do nothing.

### Services

```json
"services": [ { "name": "SysMain", "startup": "disabled", "default": "automatic" } ]
```

`startup` and `default` take `automatic`, `manual`, `disabled`, `boot` or `system`. This is shorthand for a registry entry on the service's `Start` value, with `requireKey` set, so a service that isn't installed shows as unavailable.

## An action (one-off task)

```json
{
  "id": "maintenance.dns-flush",
  "name": "Flush the DNS cache",
  "description": "...",
  "impact": "...",
  "kind": "action",
  "risk": "safe",
  "steps": [ { "exe": "ipconfig.exe", "args": "/flushdns" } ]
}
```

Each step has exactly one of these:
- `builtin`: one of `cleanUserTemp`, `cleanWindowsTemp`, `emptyRecycleBin`, `clearUpdateDownloads`
- `exe` (optionally with `args`)
- `powerShell`

Optional step fields:
- `admin` (default `false`)
- `timeoutMinutes` (default 10)
- `successCodes` (default `[0]`)

Actions can't be undone, so their description must make the effect clear.

## Checklist

- [ ] You've verified the value on a real system, and linked a source in the PR.
- [ ] `default` is the real Windows default for both Windows 10 and Windows 11 (or you've used `minBuild`/`maxBuild`).
- [ ] It doesn't weaken security or block updates.
- [ ] It has a `place`, and `dotnet test` passes (it checks places, tags, duplicates and unsorted tweaks).
- [ ] In the app: apply, the state shows Applied, undo, the state shows Not applied, and the registry is back to how it was.
