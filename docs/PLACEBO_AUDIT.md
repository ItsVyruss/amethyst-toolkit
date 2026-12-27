# Placebo audit

December 2026, for 0.7.1. It covers the whole app: definitions, C# pages and services, network, NVIDIA, power, BIOS, app debloat, profiles, search, docs and tests. The rule was that Windows performance tuning belongs to playbooks, and the Toolkit keeps settings with a purpose of their own. The class of each tweak and its source are in the [tweak audit](TWEAK_AUDIT.md).

## Totals

| | Count |
|---|---|
| Tweaks and maintenance actions inspected | 79 (66 offered, 13 already retired) |
| Kept | 64 |
| Newly retired, undo kept | 2 |
| Other features removed (profiles, a button, driver values, a shortcut, TCP choices) | 7 |
| No longer recommended for everyone | 3 |
| Security features or protections changed | 0 |

## Removed

| Feature | What it did | Why, and the evidence | Undo |
|---|---|---|---|
| Tweak: Hardware-accelerated GPU scheduling | `HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers`, `HwSchMode` = 2 | **Redundant.** The value is real (`dxgkrnl.sys` contains it), but Windows Settings has the same switch and the Amethyst OS playbook sets it. [Microsoft](https://devblogs.microsoft.com/directx/hardware-accelerated-gpu-scheduling/) says users should not notice significant changes. | Kept, from the saved original |
| Tweak: Disable search indexing | Service `WSearch` set to disabled | **Harmful as a tweak.** A performance change that makes file and Outlook search slow or incomplete, for work that ends once indexing finishes. | Kept, from the saved original |
| Profile: Amethyst Maximum Performance | Applied 11 tweaks that are all available separately | **Misleading name.** Its own text said it did not raise frame rates. Its parts are appearance and privacy choices. | Each tweak keeps its own undo |
| Network profile: Low Latency | Power saving off, less roaming | **Overlaps** with Maximum Stability, which keeps the part that fixes link drops and Wi-Fi spikes. The name promised lower ping. | Network history keeps every original |
| Network profile: Maximum Throughput | Most queues, largest buffers, offloads on | **No benefit on a working connection.** Offloads are on by default and larger buffers only matter when packets are dropped. | Network history keeps every original |
| TCP/IP choices other than the default | `netsh` / `Set-NetTCPSetting`: auto-tuning, ECN, congestion provider, RSS, RSC | **No benefit** for normal connections, and restricting auto-tuning slows downloads. The page now shows the current value and Windows' default. | Old values can still be restored from history or a saved Custom profile |
| Button: Add Ultimate Performance | `powercfg -duplicatescheme e9a42b02-…` | **Performance control**, which is the playbook's job. | Existing plans are still listed, used and deleted as before |
| NVIDIA telemetry values `EnableRID44231`, `EnableRID64640`, `EnableRID66610` | `HKLM\SOFTWARE\NVIDIA Corporation\Global\FTS` = 0 | **Obsolete.** None of the names appear in any of the 237 files of driver 617.14. `OptInOrOutPreference` does, and stays. | Earlier runs restore from their own record |
| Shortcut: Processor scheduling | Opened Windows' Performance Options | **No use.** Its text said to leave the setting alone. Visual effects and Virtual memory open the same window. | Nothing to undo |

The 13 tweaks retired before this audit were checked again and stay retired, with undo: Remove startup app delay, Disable SysMain (Superfetch), Set Downloaded Maps Manager to manual, Disable Retail Demo service, Disable Fax service, Game Mode on, Turn off background recording, Reserve less CPU for background tasks, Raise MMCSS priority for games, Disable fullscreen optimizations globally, Turn off multimedia network throttling, Don't connect to suggested open hotspots, Don't restart automatically while signed in.

## Corrected

- *Faster menus* is now *Shorter submenu delay*, a preference that isn't recommended for everyone.
- *Disable the telemetry service* is no longer recommended for everyone. Microsoft supports the diagnostic data policy instead, which stays recommended. *Turn off Web Discovery Project* is off unless you turn it on, so it isn't recommended either.
- Animation, transparency and menu settings no longer mention responsiveness or GPU savings, and are under System › Appearance and animations.
- The *Performance* category is now *Hardware*, and the "FPS" tag is gone. Its key is still `performance`, so links keep working.
- *Amethyst Competitive* is *Amethyst Gaming*, and *Amethyst Minimal Idle* is *Amethyst Low Background*. Their ids did not change.
- The processor limits no longer claim that a 100% minimum keeps clocks high.
- The app is described as a settings, maintenance and repair utility instead of an optimization utility.

## Kept: tweaks and actions

| Name | Purpose | What it does |
|---|---|---|
| Turn off advertising ID | Privacy | Stops apps from using your advertising ID to show personalised ads across apps. |
| Send only required diagnostic data | Privacy | Sets the diagnostic data policy to its lowest level. Home and Pro editions treat this as "Required diagnostic data". |
| Turn off tailored experiences | Privacy | Stops Microsoft from using your diagnostic data to show personalised tips, ads and recommendations. |
| Stop feedback requests | Privacy | Windows will no longer ask you to rate it or give feedback. |
| Turn off activity history | Privacy | Stops Windows from collecting and uploading the apps, files and websites you use. |
| Turn off inking and typing personalisation | Privacy | Stops Windows from collecting your typing and handwriting to build a personal dictionary. |
| Turn off online speech recognition | Privacy | Keeps voice input on your PC instead of sending it to Microsoft's cloud service. |
| Hide your language list from websites | Privacy | Websites can no longer read your installed languages to customise content. |
| Stop tracking app launches | Privacy | Windows stops recording which apps you open to rank Start and search results. |
| Turn off suggestions and tips | Privacy | Removes suggested content in Settings, "tips and suggestions" notifications and the "finish setting up your device" prompts. |
| Turn off search suggestions and web results | Privacy | Turns off search suggestions in File Explorer and, on many Windows builds, Bing web results in the Start menu. |
| Turn off Recall snapshots | Privacy | Stops Recall saving snapshots of your screen on Copilot+ PCs. |
| Stop Store apps running in the background | Privacy | Microsoft Store apps can no longer run in the background when you are not using them. |
| Disable the telemetry service | Privacy | Sets "Connected User Experiences and Telemetry" (DiagTrack) to Disabled so it no longer sends diagnostic data. |
| Show file extensions | QoL | Shows extensions such as .exe and .pdf on file names. |
| Show hidden files | QoL | Shows files and folders marked as hidden. Protected system files stay hidden. |
| Open File Explorer to This PC | QoL | File Explorer opens on This PC (your drives) instead of Home. |
| Hide recent files and folders in Home | QoL | Stops File Explorer showing recently opened files and frequently used folders. |
| Classic right-click menu | QoL | Windows 11 shows the full right-click menu straight away instead of "Show more options". |
| Align taskbar to the left | QoL | Moves the Windows 11 taskbar icons and Start button to the left like Windows 10. |
| Hide the Task View button | QoL | Removes the Task View button from the taskbar. Win+Tab still works. |
| Turn off Widgets | QoL | Removes the Widgets board and its taskbar button (News and Interests on Windows 10). |
| Turn off lock screen tips and ads | QoL | Removes fun facts, tips and promotions from the lock screen. |
| Dark mode | QoL | Uses the dark theme for Windows and apps. |
| Shorter submenu delay | QoL | Shortens the delay before submenus open from 400 ms to 100 ms. |
| Turn off window animations | QoL | Windows open, close, minimise and maximise instantly instead of animating. |
| Turn off taskbar animations | QoL | Removes the taskbar's slide and fade animations. |
| Turn off transparency effects | QoL | Makes the taskbar, Start and window backgrounds solid instead of translucent. |
| Stop the controller button opening Game Bar | QoL | The Xbox button on a controller no longer opens Game Bar. |
| Turn off mouse acceleration | QoL | Disables "Enhance pointer precision" so the pointer moves the same distance however fast you move the mouse. |
| Stop the Sticky Keys prompt | QoL | Pressing Shift five times no longer pops up the Sticky Keys dialog mid-game. |
| Turn off LLMNR | Security | Disables Link-Local Multicast Name Resolution, an old name-lookup fallback that attackers on the same network can abuse. |
| Set active hours to 8 AM - 2 AM | Utility | Windows won't restart by itself for updates between 8 AM and 2 AM, the longest range it allows. |
| Don't install drivers through Windows Update | Utility | Stops Windows Update replacing drivers you installed yourself, such as NVIDIA or chipset drivers. |
| Delay feature updates by one year | Utility | Waits 365 days before offering new Windows versions (e.g. 24H2 to 25H2). Monthly security updates keep installing as normal. |
| Download updates from Microsoft only | Utility | Turns off peer-to-peer Delivery Optimization, so your PC doesn't download from or upload to other PCs. |
| Turn on Storage Sense | Maintenance / Security | Lets Windows clean up temporary files and the Recycle Bin by itself when the drive runs low on space. |
| Turn off AutoPlay for all drives | Maintenance / Security | Nothing opens or starts by itself when you plug in a USB drive or insert a disc. |
| Clear your temporary files | Maintenance / Repair | Deletes files in your user Temp folder. Files that are in use are skipped. |
| Clear Windows temporary files | Maintenance / Repair | Deletes files in C:\Windows\Temp. Files that are in use are skipped. |
| Empty the Recycle Bin | Maintenance / Repair | Permanently deletes everything in the Recycle Bin on all drives. |
| Clear the Windows Update download cache | Maintenance / Repair | Stops Windows Update, deletes downloaded update files, and starts it again. Fixes stuck or corrupted downloads. |
| Clear the Delivery Optimization cache | Maintenance / Repair | Deletes cached update files kept for sharing with other PCs. |
| Clean up the Windows component store | Maintenance / Repair | Runs DISM /StartComponentCleanup to remove superseded update files from WinSxS. Can take several minutes. |
| Flush the DNS cache | Maintenance / Repair | Clears cached website addresses. Fixes sites that moved servers and won't load. |
| Turn clipboard history back on | Maintenance / Repair | Makes Win+V work again after a playbook or another tool turned its service off. |
| Check system files | Maintenance / Repair | Runs System File Checker (sfc /scannow) to find and repair damaged Windows files. Takes 5 to 15 minutes. |
| Repair the Windows image | Maintenance / Repair | Runs DISM /RestoreHealth to repair the component store using Windows Update. Run this if "Check system files" can't fix something. |
| Turn off Brave product analytics (P3A) | Privacy / QoL | Stops Brave sending its privacy-preserving product analytics. |
| Turn off the daily usage ping | Privacy / QoL | Stops the anonymous daily ping Brave uses to count active installs. |
| Turn off Web Discovery Project | Privacy / QoL | Stops Brave contributing anonymised browsing data to improve Brave Search. |
| Turn off usage and crash reports | Privacy / QoL | Stops Chromium-level usage statistics and crash reports being sent. |
| Don't keep running after closing | Privacy / QoL | Brave stops running in the background (and in the tray) after you close the last window. |
| Disable Brave Rewards | Privacy / QoL | Removes Brave Rewards and its ads (BAT earning). |
| Disable Brave Wallet | Privacy / QoL | Removes the built-in crypto wallet. |
| Disable Brave VPN | Privacy / QoL | Removes the Brave VPN button and its paid service prompts. |
| Disable Leo AI assistant | Privacy / QoL | Removes the Leo AI chat from the sidebar and address bar. |
| Disable Brave News | Privacy / QoL | Removes the news feed from the new tab page. |
| Disable Brave Talk | Privacy / QoL | Removes the Brave Talk video calling shortcut. |
| Disable Playlist | Privacy / QoL | Removes the Playlist feature for saving media to watch later. |
| Disable Wayback Machine prompts | Privacy / QoL | Stops Brave offering archived copies of pages that return 404 errors. |
| Disable Speedreader | Privacy / QoL | Removes the reader-mode Speedreader feature. |
| Disable private windows with Tor | Privacy / QoL | Removes the "New private window with Tor" option. |
| Turn off search suggestions | Privacy / QoL | The address bar stops sending what you type to your search engine for suggestions. |

## Kept: other features

| Feature | Purpose |
|---|---|
| Startup apps, services, scheduled tasks, installed apps, processes | App and system management. Security, update and driver services stay locked. |
| DNS, adapter, Ethernet, Wi-Fi and advanced pages | Network management, with evidence labels and undo |
| Balanced, Maximum Stability and Custom network profiles | Back to defaults, a fix for link drops, and your own saved values |
| Network diagnostics, latency, stability and recovery | Troubleshooting and repair |
| NVIDIA profiles and GPU driver debloat | Driver profile management, and removing optional driver software |
| BIOS (SCEWIN) | Reading, backing up and changing BIOS settings. No BIOS profile is bundled. |
| Power plans and processor limits | Choosing plans, and lowering heat or noise |
| Storage, disk health, resource monitor, system information, feature status, before and after | Information |
| Profiles, backups, history | Applying sets of tweaks and undoing them |
| Playbooks | Not changed |

## Kept, but questionable

- **NVIDIA profile for Call of Duty: Modern Warfare 4.** It sets LOD bias to 0 and one setting that neither the driver nor Profile Inspector names. LOD bias 0 is probably the default, but the driver doesn't report one, so this isn't proven.
- **NVIDIA profiles for Fortnite and Phantom Blade Zero.** On the test PC the driver had no value for `FRL Low Latency` (Fortnite) or `Resizable Bar` (Phantom Blade Zero), while the other settings of both profiles were there. Whether the driver drops them or that PC had an earlier version was not tested.
- **Stop Store apps running in the background.** It works, but can stop notifications. The Amethyst OS playbook dropped it for that reason. It is optional and says so.
- **Turn off search suggestions and web results.** Microsoft documents it for File Explorer only.
- **Turn on Storage Sense.** Windows already turns it on when space runs low, so it mainly locks it on.
- **Widgets.** `EnableFeeds` only matters on Windows 10, which is still supported.

## Three passes

1. **Validity.** Value names were searched for in the Windows files of build 26300, in Windows' policy templates, in NVIDIA driver 617.14 and in Brave's policy source, and compared with Microsoft's documentation.
2. **Purpose.** Each feature was sorted into QoL, security, privacy, maintenance, repair, utility or performance. Performance controls were removed.
3. **Challenge.** Each decision was checked again. This pass kept auto-tuning, BBR2 and ECN restorable for old backups, kept the Wi-Fi power saving fix in Maximum Stability, kept mouse acceleration and Sticky Keys as input preferences although the playbook also sets them, and split appearance settings from the taskbar.

## Checks

- **Automated tests:** 409 passed, 0 failed (394 before the audit). They run in throwaway registry keys and folders. New tests check that performance values aren't offered, that nothing offered touches security or turns off Windows Update, that texts make no speed claims, that a GPU scheduling change can still be undone, and that 0.7.0 profiles and favorites still load.
- **Build:** Release build with 0 warnings and 0 errors.
- **Interface:** all 52 pages were drawn off-screen with sample data. One earlier full run stopped with a missing-style error partway. It did not come back in a second full run or in runs of the affected pages, and its cause is unknown.
- **Playbooks:** all 13 playbook source, page, documentation and test files are identical to 0.7.0, and the playbook tests pass.
- **Security:** no Defender, firewall, SmartScreen, UAC, Secure Boot, core isolation or update setting was changed.

Not tested: applying or undoing the changes on a real PC. Driver, BIOS, network and service changes were checked with made-up data only. Whether each kept tweak has its visible effect rests on documentation and the file search.
