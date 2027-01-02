# PC Checker

Scan & Optimize reads this PC once and compares it with what it should be. It changes nothing, sends nothing anywhere and leaves nothing running. What to change is chosen afterwards.

## Where the expected values come from

1. **The playbook.** The one applied last, or Amethyst OS when none was. Its YAML files and the data files of its scripts are read by a small parser. No playbook code is ever run.
2. **Documented BIOS values.** See [BIOS Optimizer](BIOS_OPTIMIZER.md).
3. **A few checks of Amethyst's own**: processor limits, power plan, rated memory speed, disk health, graphics driver, refresh rate, TCP basics, DNS, and Windows' own security status. Security is only ever read.

## States

| State | Meaning |
|---|---|
| Applied | Read back from this PC and right |
| Not applied | Belongs here and isn't set |
| Incorrect configuration | Set to something else |
| Conflicting configuration | Another Amethyst feature set it differently, or two settings rule each other out |
| Unsupported | For other hardware or another Windows version |
| Unable to verify | Couldn't be read. Neither passed nor failed |

That a playbook was imported, or that a log says it ran, is shown but never counts as proof.

## The score

Applied checks, divided by the ones that apply here and could be read. The counts are always next to it.

- Unsupported and unverifiable checks don't lower it, but while anything is unread it stops at 99%.
- Comfort settings and privacy have scores of their own, so a tidy taskbar can't pass for a faster PC.
- Checks that something was removed, or is at the Windows default, count only when they fail. A clean PC would pass them all.
- It says how many settings are in place. It isn't a speed.

## Fixing

- Ticked for you: settings that are simply missing, that Amethyst can set and undo. Comfort settings, values somebody chose and conflicts are never ticked for you.
- The elevated worker gets only the ids of the entries. It reads the playbook and the PC again and decides what each one needs.
- Every change is backed up, read back, and undone again if only part of it worked. It appears under History with Roll back.
- Defender, Firewall, SmartScreen, UAC, Windows Update, LSA and core isolation settings are refused, whatever a playbook says.
- Afterwards the PC is scanned again.

## What can't be verified

- Scheduled tasks and boot settings only administrators may read. Start Amethyst as administrator to include them.
- Steps that ran once, such as closing a program or making a restore point.
- Entries that decide with code of their own, unless Amethyst knows how to read the same thing.
- When the playbook was applied with AME Wizard: options that leave no trace in the playbook's log. They are named on the Playbook Verification page.
- Memory whose part number doesn't state its speed.
- BIOS settings, until you read them with SCEWIN.

## Master Profile

Merges every built-in profile and the playbook's own profiles, each setting once. Included: what Amethyst recommends for most PCs and works on this one. Optional: matters of taste, applied only if ticked. Left out: everything else, with the reason. The Balanced power plan is included only for processors with two kinds of cores or 3D V-Cache on one chiplet, and for laptops. NVIDIA profiles are per game and stay on their own page. Restore undoes only what applying it changed.
