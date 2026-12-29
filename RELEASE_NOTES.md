## Amethyst Toolkit 0.8.0

One button now checks your PC against the Amethyst OS playbook and shows what is really in place. Your settings, backups, profiles and applied tweaks carry over.

- The download carries the latest Amethyst OS playbook in an **Amethyst OS Playbook** folder next to the app.

### New

- **PC Checker.** Press **Scan & Optimize** on the Dashboard. It reads Windows, hardware, graphics, network and security settings and shows what is applied, missing, set differently, unsupported or impossible to verify. Scanning changes nothing. You choose what to fix, and Windows and playbook settings are backed up first.
- **A score you can check.** It is the share of settings that are in place, with the counts next to it. It isn't a speed. Comfort and privacy settings are scored separately, and it never reaches 100% while something couldn't be read.
- **Playbook Verification.** For every playbook entry: whether it is selected, recorded as applied, and in place on this PC now.
- **Master Profile.** The built-in profiles merged into one that fits your hardware, with its own Restore button. Overclocking, undervolting and BIOS settings are never part of it.
- **BIOS Auto-check** compares the settings SCEWIN reads with ten that have documented values. Secure Boot, TPM and other security or start-up settings are confirmed one at a time. Voltages, timings and power limits are not covered. You still need your own copy of SCEWIN.

### Changed

- The sidebar is grouped under Optimize, Hardware, Tools and Manage. Graphics and BIOS have their own entries, and the list under Tweaks starts folded.
- The Dashboard shows the last scan, the playbook and the Master Profile.
- Search also finds playbook entries and results of the last scan.

### Fixed

- **Playbooks: registry keys that should be deleted were created instead.** This affected playbooks applied with Amethyst Toolkit, not with AME Wizard. If you applied one with an earlier version, apply it again to finish those entries.

### Good to know

- Some scheduled tasks and boot settings can only be read when Amethyst runs as administrator. Until then they show as "Unable to verify".
- How each check works, and what can't be checked, is in the [PC Checker guide](https://github.com/ItsVyruss/amethyst-toolkit/blob/main/docs/PC_CHECKER.md).

If you're updating from before 0.7.1, here's what 0.7.1 brought:

### Amethyst Toolkit 0.7.1

Tweaks are grouped by what they are for. Your settings, backups, profiles and applied tweaks carry over.

#### Grouping

- **Performance is now Hardware.** It holds NVIDIA profiles, GPU driver debloat, BIOS settings, and the tools for the processor, memory and drives.
- **System has a new group, Appearance and animations**: dark mode, transparency, animations and the submenu delay. Taskbar and Start settings have their own group.
- **Gaming is shorter.** Empty and overlapping groups are gone, and graphics settings are in one place.
- **Privacy, update and background settings** no longer also show up under Performance or Latency.
- **Two profiles have clearer names.** Amethyst Competitive is now **Amethyst Gaming**, and Amethyst Minimal Idle is now **Amethyst Low Background**.
- Search, filters and descriptions match the new groups.

#### No longer offered

Tuning Windows for speed is what playbooks are for, so these duplicates and no-benefit options are gone:

- The *Hardware-accelerated GPU scheduling* and *Disable search indexing* tweaks. If Amethyst applied one on your PC, it's still listed so you can undo it. Windows has its own switch for GPU scheduling under Settings > System > Display > Graphics.
- The Maximum Performance profile, the Low Latency and Maximum Throughput network profiles, and the button that added the Ultimate Performance power plan. Plans you already have stay.
- On the TCP/IP page, system-wide settings can now only be put back to Windows' defaults.

Three tweaks are still here but no longer recommended for everyone: the submenu delay, disabling the telemetry service, and Brave's Web Discovery Project.

Playbooks are unchanged. The full list and the reasons are in the [placebo audit](https://github.com/ItsVyruss/amethyst-toolkit/blob/main/docs/PLACEBO_AUDIT.md).

If you're updating from before 0.7.0, here's what 0.7.0 brought:

### Amethyst Toolkit 0.7.0

See more of your PC at a glance: storage, disk health, installed apps, scheduled tasks and Windows Update. Your settings, backups, profiles and applied tweaks carry over.

- The download carries the latest Amethyst OS playbook in an **Amethyst OS Playbook** folder next to the app.

#### Changed

- **The built-in BIOS presets are gone**, including AM5 Extreme Performance from 0.6.2. BIOS settings depend too much on the board and the PC to ship ready-made. SCEWIN support stays: read, back up and change settings, import files, and save your own presets. BIOS changes you already made are not touched.

#### New

- **Storage and Disk Health** (Cleanup). Free space, how much temporary files and caches take up, and what each disk reports about its health. It only measures; clearing is still up to you.
- **Installed Apps** and **Scheduled Tasks** (Cleanup), and **Windows Update Status** (System), which explains failed updates and why a restart is waiting. All three only show information.
- **System Information** adds memory modules, disks, activation, uptime and Secure Boot. Copy it, or export it as text or JSON. Your PC's name, serial numbers and addresses are left out.
- **Ping and DNS lookup** in Network Diagnostics.
- **Technical details** of a tweak show each value now, what the tweak sets, and your saved original.
- The **Dashboard** warns when the Windows disk reports a problem or another drive is nearly full.
- **Keyboard shortcuts.** Press F1 for the list: back and forward, refresh, and a key for each section.

If you're updating from before 0.6.2: it added the AM5 BIOS preset, which this version removes again.

If you're updating from before 0.6.1, here's what 0.6.1 brought:

### Amethyst Toolkit 0.6.1

A small update that fixes clipboard history and a crash. Your settings, backups, profiles and applied tweaks carry over.

- The download carries the latest Amethyst OS playbook in an **Amethyst OS Playbook** folder next to the app.

#### Fixed

- **Clipboard history (Win+V)** could stop working after running a playbook with every option turned on. To get it back, open **Repair**, run **Turn clipboard history back on**, and restart your PC.
- **Playbook options that go beyond the defaults** are now named before you apply. OPTIONS says how many are on, shows their full text, and has a **Use defaults** button.
- A damaged or malicious playbook file could crash the app.

If you're updating from before 0.6.0, here's what 0.6.0 brought:

### Amethyst Toolkit 0.6.0

Everything has a place now. The app is reorganized around eight sections and one library of settings, so you can find a setting by browsing, filtering or searching. Your settings, backups, profiles and applied tweaks carry over.

- The download carries the latest Amethyst OS playbook in an **Amethyst OS Playbook** folder next to the app.

#### Find things faster

- **Tweaks.** Every tweak, action and tool in 12 categories with subcategories, listed under Tweaks in the sidebar.
- **Playbooks** (.apbx, such as Amethyst OS) have their own section, separate from the tweaks.
- **Search (Ctrl+K)** understands what you want to do. Try "ping", "startup", "RAM" or "game fps". It also finds technical names, corrects small typos, suggests completions and remembers recent searches.
- **Filters and sorting.** By state, risk, Windows version, whether it can be undone, and tag. Sort by name, risk, what's applied, recently added or recently changed.
- **Favorites and collections.** Star a setting, or group settings into lists such as My Gaming Setup. A collection can be saved as a profile.
- **Clearer details.** What to expect, the trade-off and how to undo it come first. Registry paths and commands are under Technical details.
- Windows' own settings and tools are linked where they belong, so a category covers the whole subject.

#### New pages

- **Resource Monitor and Processes.** Live processor, GPU, memory, video memory, disk and network use. Nothing is measured unless the page is open.
- **Devices and Drivers.** Connected devices, driver versions and dates, and problems Windows reports.
- **Feature Status.** Whether virtualization, VBS, Hyper-V, WSL, Sandbox and other components are on. Read-only.

#### Profiles and settings

- Built-in profiles are now **Amethyst Default** (was Recommended), **Amethyst Competitive** (was Gaming), **Amethyst Minimal Idle** (was Low Background Activity) and the new **Amethyst Maximum Performance**. Each shows its risk, whether it fits your PC and when you last applied it, and can be restored on its own.
- **Settings:** choose the start page, a Black theme for OLED screens, animations, logging, and restart as administrator.

#### Fixed

- The Dashboard showed "This PC couldn't be read" whenever a playbook was in the library, which is every portable copy of 0.5.0.

If you're updating from before 0.5.0, here's what 0.5.0 brought:

### Amethyst Toolkit 0.5.0

A new interface, an audit of every tweak, and better tools for services, profiles, backups and measuring. Your settings, backups and applied tweaks carry over.

- The download carries the latest Amethyst OS playbook in an **Amethyst OS Playbook** folder next to the app.

#### New interface

- **Areas instead of a long list.** The sidebar has 11 entries. Related pages are tabs at the top.
- **Dashboard.** Your PC at a glance, what's applied, what's recommended, recent changes and a few checks. Everything shown is read from your PC. There are no scores.
- **Compact lists.** Click a row to see how a tweak works, what to expect, its source, its risk and the exact values it writes.
- Works from 980 x 600 up to large monitors, and follows Windows' setting for animation effects.

#### Every tweak audited

- Each tweak now shows its evidence and an honest expected effect. The full list is in [docs/TWEAK_AUDIT.md](https://github.com/ItsVyruss/amethyst-toolkit/blob/main/docs/TWEAK_AUDIT.md).
- **Retired:** the no-automatic-restart policy, which Windows ignores the way it was set, and the Maps service tweak. If you applied one, you can still undo it.
- **Added:** active hours, Recall snapshots, Storage Sense and AutoPlay.

#### New tools

- **Services.** See what each service does, what needs it and what you lose without it. Services Windows depends on are locked. Only the start type changes, and the original is saved first.
- **Profiles.** Windows Default, Recommended, Gaming, Low Background Activity and Productivity, or save, import and export your own. You review each change before it's applied.
- **Backups.** Every original value in one place. Roll back one or many, and export or import them as a file.
- **Before and After.** Measure your PC, make a change, measure again, and export the comparison.
- **Gaming Mode.** While a full-screen app is running, Amethyst postpones its launch checks and won't install updates. It never touches the game.
- **Network.** View the DNS cache, trace the route to a server, and export or import your Custom network profile.
- **NVIDIA profiles** now say whether they change every game or only the listed programs, and count settings with no public name.

#### Safer

- Playbooks are unpacked to a temporary folder first, with size limits. If a new version is damaged, the copy you have stays.
- Startup Apps shows each program's publisher.

If you're updating from before 0.4.3, here's what 0.4.3 brought:

### Amethyst Toolkit 0.4.3

The sidebar is reorganized by what you want to do, so related tools sit together and every page is easier to find.

- The download carries the latest Amethyst OS playbook (v1.0.8) in an **Amethyst OS Playbook** folder next to the app.

#### Navigation

- **New groups.**
  - **Overview:** Dashboard, System Information and History & Rollback.
  - **Windows:** Tweaks, Pending Changes, Applied Tweaks, Startup Apps and Power Plans.
  - **Network:** check first, then change, then undo.
  - **Hardware:** NVIDIA Profiles, GPU Driver Debloat and BIOS Settings.
  - **Debloat & Apps:** Playbooks and app pages such as Brave.
- **One name per page.** Each page has the same title in the sidebar and in its header. For example, DNS was "DNS Optimization" in its header, and NVIDIA Profiles was "NVIDIA Inspector" in the sidebar.
- **Find your way around.** Each page header shows its group and links to related pages. For example, DNS links to Network Diagnostics and Latency.
- **Better search.** Ctrl+K results show which group a page is in. Common words find the right page, such as "cloudflare", "winsock" or "scewin".
- **DNS is in one place.** The DNS picker on the Tweaks page's Network category is gone. Network → DNS replaces it and records every change so it can be undone. The Network category now links straight to DNS, TCP/IP and Network Profiles.

If you're updating from before 0.4.2, here's what 0.4.2 brought:

### Amethyst Toolkit 0.4.2

A new **Network Optimization** section in the sidebar shows what your network is doing, measures it, and changes only what your hardware supports. Every change can be undone.

#### Network Optimization

- **Network Diagnostics.** See every adapter's driver, link speed, addresses, gateway, DNS and Wi-Fi signal. **Run diagnostics** tells you whether a problem is your adapter, your router, DNS or your internet provider. A server that blocks ping isn't treated as an outage.
- **Network Adapter, Ethernet and Wi-Fi.** These pages show the settings your driver actually offers, its current values and what each does. Every setting explains what it helps, what it costs and how measurable the benefit is. Ethernet-only and Wi-Fi-only settings are kept apart.
- **TCP/IP.** Covers receive-window auto-tuning, ECN, the congestion provider, RSS/RSC, IPv6, the network profile (Private or Public) and an MTU check.
- **DNS.** Switch to Cloudflare, Google, Quad9, OpenDNS or your own servers, or go back to automatic. You can also restore the previous servers, flush the cache and compare how fast each resolver answers. DNS changes how fast connections start, not your ping.
- **Latency and Responsiveness.** Measures latency, jitter and packet loss to your router and to public servers, and grades bufferbloat under load. The load test downloads and uploads data, so it asks first.
- **Network Stability.** Flags things like packet errors, a forced link speed, Ethernet power saving and Wi-Fi power saving, and counts recent disconnects.
- **Network Profiles.**
  - Choose Balanced, Low Latency, Maximum Throughput or Maximum Stability, or save your current settings as **Custom**.
  - You always see every change, and anything skipped, before it's applied.
  - Profiles never turn off offloads or interrupt moderation, force a link speed or disable IPv6.
- **Reset and Recovery.**
  - Every change records the old and new value. You can undo one setting, a whole run, or **Restore original settings**, and export a backup.
  - Recovery tools: flush DNS, renew DHCP, restart the adapter, scan for hardware, and reset Winsock or TCP/IP. Each asks first.
  - The page also has steps for an adapter that goes missing.

Changing network settings needs administrator rights, and changing an adapter setting restarts that adapter for a few seconds.

If you're updating from before 0.4.0, here's what 0.4.0 brought:

### Amethyst Toolkit 0.4.0

The Amethyst OS playbook now comes inside the download, there's one portable download instead of an installer, and playbook imports are much faster.

### Amethyst OS playbook included

- The download carries the latest Amethyst OS playbook (v1.0.8) in an **Amethyst OS Playbook** folder next to the app.
- On first start it's added to the Playbooks page automatically. Nothing is applied until you choose to apply it.
- It's added only once: if you remove it, it doesn't come back. If you already have Amethyst OS in the app, your copy is left alone and keeps updating from GitHub.

### One portable download

- Releases are now a single portable zip. Unzip the folder anywhere and run `AmethystToolkit.exe`. Settings and backups stay in a `Data` folder next to it.
- There is no installer any more. Copies installed with an earlier setup keep working, update from the zip, and keep their settings and backups where they were.

### Faster, clearer imports

- Importing a large playbook is much faster: a 1,500-file test playbook went from 101 seconds to under 1 second. Imports no longer freeze the window.
- Dropping files on the app now says what happened to each one: imported, already there, skipped and why. Files the app can't open show a no-drop cursor.
- NVIDIA profile files that are too large to be real profiles are refused instead of being read.
- The BIOS page imports every dropped file, even when one of them opens a review.

### Fixes

- Maintenance: a DISM repair that needs a restart now says so, instead of being reported as a failure. System File Checker output is readable.
- Updates: a release check retries once after a temporary network or GitHub error. Declining the permission prompt during an update counts as a cancel, not an error.
- BIOS: in imported or custom presets, overclocking-related settings start unticked, so you opt in to each one.

### Unchanged

Tweaks, the GPU Driver Debloater, NVIDIA profiles and History & Rollback work as in 0.3.0.
