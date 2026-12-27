# Tweak audit

Checked for 0.5.0 (December 2026). Every tweak Amethyst offers was compared with Microsoft's or Brave's documentation and with how current Windows behaves. The result is stored in each definition (`audit`, `technical`, `effect`, `source`), shown in the app when you open a tweak, and enforced by the tests. This page is a summary; the files in `definitions/` are the record.

## How a tweak is classed

| Class | Meaning | Offered? |
|---|---|---|
| Verified | The setting exists on supported Windows versions and does what its description says. | Yes |
| Situational | Real, but only useful on some PCs or for some people. | Yes |
| Unverified | No reliable source confirms the effect on current Windows. | Only as a choice, never recommended |
| Redundant | Windows already behaves this way. | No |
| Obsolete | Belongs to a feature Windows no longer has. | No |
| Unsupported | Current Windows versions ignore it. | No |
| Harmful | Costs more than it gives, or can break something. | No |

"Verified" is about the setting, not about speed. Most of these tweaks change privacy or behaviour, and their expected effect says so. **No tweak here is claimed to raise frame rates**, because none was measured to.

Of 64 tweaks and maintenance actions offered, 58 are verified, 5 situational and 1 unverified. 15 are retired.

### Limits of this audit

- It checks documentation and mechanism. It is not a benchmark of each tweak on many PCs.
- Where no page is linked, the setting has no official documentation that we found.
- Brave: five of the policies were read in detail in Brave's documentation. For eight others only the policy's existence was confirmed.

## Changed in the December 2026 placebo audit

The [placebo audit](PLACEBO_AUDIT.md) covers the whole app, not only the tweaks. Performance tuning is left to playbooks.

- **Retired:** *Hardware-accelerated GPU scheduling* and *Disable search indexing*.
- **No longer recommended:** *Shorter submenu delay* (was *Faster menus*), *Disable the telemetry service* (Microsoft supports the diagnostic data policy instead, which stays recommended) and *Turn off Web Discovery Project* (off unless you turn it on).
- Animation, transparency and menu settings moved from Performance to System › Appearance and animations.

## Changed in 0.5.0

- **Retired:** *Don't restart automatically while signed in* (Windows ignores the policy the way the tweak set it) and *Set Downloaded Maps Manager to manual* (the Maps app is gone, and the tweak could switch a disabled service back on).
- **Added, all documented Windows settings:** active hours, Recall snapshots, Storage Sense and AutoPlay.
- An undocumented setting is no longer recommended.

## Offered

### Privacy

| Tweak | Class | Recommended | Expected effect | Source |
|---|---|---|---|---|
| Turn off advertising ID | Verified | Yes | Privacy only. No effect on speed. | [learn.microsoft.com](https://learn.microsoft.com/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services) |
| Send only required diagnostic data | Verified | Yes | Less data is sent. No measurable effect on speed. | [learn.microsoft.com](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-system#allowtelemetry) |
| Turn off tailored experiences | Verified | Yes | Privacy only. No effect on speed. | None found |
| Stop feedback requests | Verified | Yes | Fewer interruptions. No effect on speed. | [learn.microsoft.com](https://learn.microsoft.com/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services) |
| Turn off activity history | Verified | Yes | Privacy only. Recent Windows 11 versions no longer upload activity history, so there it mainly stops local collection. | [learn.microsoft.com](https://learn.microsoft.com/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services) |
| Turn off inking and typing personalisation | Verified | Yes | Privacy only. No effect on speed. | [learn.microsoft.com](https://learn.microsoft.com/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services) |
| Turn off online speech recognition | Verified | Yes | Privacy only. No effect on speed. | [learn.microsoft.com](https://learn.microsoft.com/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services) |
| Hide your language list from websites | Verified | Yes | Privacy only. No effect on speed. | [learn.microsoft.com](https://learn.microsoft.com/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services) |
| Stop tracking app launches | Verified | Yes | Privacy only. No measurable effect on speed. | [learn.microsoft.com](https://learn.microsoft.com/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services) |
| Turn off suggestions and tips | Situational | Yes | Fewer promotional prompts. No measurable effect on speed. | None found |
| Turn off search suggestions and web results | Unverified | Your choice | Start may show only local results, depending on the Windows build. File Explorer stops remembering earlier searches. | [learn.microsoft.com](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-admx-windowsexplorer) |
| Turn off Recall snapshots | Situational | Your choice | Privacy, and no snapshot analysis in the background. No effect on a PC without Recall. | [learn.microsoft.com](https://learn.microsoft.com/windows/client-management/manage-recall) |
| Stop Store apps running in the background | Verified | Only if you need it | Store apps you closed stop collecting and sending data in the background. No measurable effect on speed on most PCs. | [learn.microsoft.com](https://learn.microsoft.com/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services) |
| Disable the telemetry service | Situational | Your choice | Privacy only: this service no longer sends anything. No noticeable effect on speed. | [learn.microsoft.com](https://learn.microsoft.com/windows/privacy/configure-windows-diagnostic-data-in-your-organization) |

### Gaming

| Tweak | Class | Recommended | Expected effect | Source |
|---|---|---|---|---|
| Stop the controller button opening Game Bar | Verified | Your choice | Prevents accidental Game Bar openings. No effect on frame rates. | None found |
| Turn off mouse acceleration | Verified | Yes | Pointer movement no longer depends on speed. Games that read raw input already ignore this setting. | [learn.microsoft.com](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-systemparametersinfow) |
| Stop the Sticky Keys prompt | Verified | Yes | Prevents an interruption. No effect on speed. | [learn.microsoft.com](https://learn.microsoft.com/windows/win32/api/winuser/ns-winuser-stickykeys) |

### Network

| Tweak | Class | Recommended | Expected effect | Source |
|---|---|---|---|---|
| Turn off LLMNR | Verified | Yes | A security improvement. No effect on speed or latency. | [learn.microsoft.com](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-admx-dnsclient) |

### Explorer and UI

| Tweak | Class | Recommended | Expected effect | Source |
|---|---|---|---|---|
| Show file extensions | Verified | Yes | Makes disguised files easier to spot. | None found |
| Show hidden files | Verified | Your choice | Hidden files become visible. Nothing else changes. | None found |
| Open File Explorer to This PC | Verified | Your choice | A different start page. Nothing else changes. | None found |
| Hide recent files and folders in Home | Verified | Your choice | Privacy on shared PCs. No measurable effect on speed. | None found |
| Classic right-click menu | Situational | Your choice | The full menu opens in one click instead of two. | None found |
| Align taskbar to the left | Verified | Your choice | Appearance only. | None found |
| Hide the Task View button | Verified | Your choice | Appearance only. | None found |
| Turn off Widgets | Verified | Yes | The Widgets processes don't start, which frees the memory they would use. How much depends on whether you had opened Widgets. | [learn.microsoft.com](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-newsandinterests) |
| Turn off lock screen tips and ads | Situational | Yes | Fewer tips and promotions. No effect on speed. | None found |
| Dark mode | Verified | Your choice | Appearance only. Saves a little power on OLED screens. | None found |

### Interface effects

| Tweak | Class | Recommended | Expected effect | Source |
|---|---|---|---|---|
| Shorter submenu delay | Verified | Your choice | Submenus open 300 ms sooner in classic menus. Windows 11's newer menus mostly ignore it. No effect on speed elsewhere. | [learn.microsoft.com](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-systemparametersinfow) |
| Turn off window animations | Verified | Your choice | Appearance only: the animation is skipped. The PC and its programs don't get faster. | [learn.microsoft.com](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-systemparametersinfow) |
| Turn off taskbar animations | Verified | Your choice | Appearance only. No measurable effect on speed. | None found |
| Turn off transparency effects | Verified | Your choice | Appearance only. No measurable effect on speed. | None found |

### Windows Update

| Tweak | Class | Recommended | Expected effect | Source |
|---|---|---|---|---|
| Set active hours to 8 AM - 2 AM | Verified | Your choice | Prevents surprise restarts while you use the PC. No effect on speed. | [learn.microsoft.com](https://learn.microsoft.com/windows/deployment/update/waas-restart) |
| Don't install drivers through Windows Update | Verified | Your choice | Windows Update no longer replaces drivers. It also won't deliver driver security fixes. | [learn.microsoft.com](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-update) |
| Delay feature updates by one year | Verified | Your choice | New Windows versions arrive later. Security updates are not delayed. | [learn.microsoft.com](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-update) |
| Download updates from Microsoft only | Verified | Yes | Stops update uploads to other PCs. Only noticeable if sharing was using your upload bandwidth. | [learn.microsoft.com](https://learn.microsoft.com/windows/deployment/do/waas-delivery-optimization-reference) |

### Storage and Security

| Tweak | Class | Recommended | Expected effect | Source |
|---|---|---|---|---|
| Turn on Storage Sense | Verified | Your choice | Keeps a small drive from filling up. No effect on speed when there is enough free space. | [learn.microsoft.com](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-storage#allowstoragesenseglobal) |
| Turn off AutoPlay for all drives | Verified | Your choice | A security measure against malicious drives. No effect on speed. | [learn.microsoft.com](https://learn.microsoft.com/windows/win32/shell/autoplay-reg) |

### Windows Maintenance

| Tweak | Class | Recommended | Expected effect | Source |
|---|---|---|---|---|
| Clear your temporary files | Verified | Your choice | Frees disk space. Doesn't make Windows faster unless the drive was nearly full. | None found |
| Clear Windows temporary files | Verified | Your choice | Frees disk space. Doesn't make Windows faster unless the drive was nearly full. | None found |
| Empty the Recycle Bin | Verified | Your choice | Frees disk space. | None found |
| Clear the Windows Update download cache | Verified | Your choice | Fixes some stuck downloads and frees disk space. Don't run it regularly: updates have to download again. | [learn.microsoft.com](https://learn.microsoft.com/troubleshoot/windows-client/installing-updates-features-roles/additional-resources-for-windows-update) |
| Clear the Delivery Optimization cache | Verified | Your choice | Frees disk space. | [learn.microsoft.com](https://learn.microsoft.com/powershell/module/deliveryoptimization/delete-deliveryoptimizationcache) |
| Clean up the Windows component store | Verified | Your choice | Frees disk space now rather than later. Doesn't make Windows faster. | [learn.microsoft.com](https://learn.microsoft.com/windows-hardware/manufacture/desktop/clean-up-the-winsxs-folder) |
| Flush the DNS cache | Verified | Your choice | A troubleshooting step. The next lookup of each site is slightly slower, not faster. | [learn.microsoft.com](https://learn.microsoft.com/windows-server/administration/windows-commands/ipconfig) |
| Turn clipboard history back on | Verified | Your choice | After you restart your PC, Win+V shows your recent copies again. | [learn.microsoft.com](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-experience) |
| Check system files | Verified | Your choice | Repairs damage. Doesn't make a healthy Windows faster. | [learn.microsoft.com](https://learn.microsoft.com/windows-server/administration/windows-commands/sfc) |
| Repair the Windows image | Verified | Your choice | Repairs damage. Doesn't make a healthy Windows faster. | [learn.microsoft.com](https://learn.microsoft.com/windows-hardware/manufacture/desktop/repair-a-windows-image) |

### Brave Browser

| Tweak | Class | Recommended | Expected effect | Source |
|---|---|---|---|---|
| Turn off Brave product analytics (P3A) | Verified | Yes | Privacy only. No effect on browsing speed. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Turn off the daily usage ping | Verified | Yes | Privacy only. No effect on browsing speed. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Turn off Web Discovery Project | Verified | Your choice | Privacy only. It is off unless you turned it on. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Turn off usage and crash reports | Verified | Yes | Privacy only. No effect on browsing speed. | [chromeenterprise.google](https://chromeenterprise.google/policies/#MetricsReportingEnabled) |
| Don't keep running after closing | Verified | Yes | Frees the memory Brave would keep using after you close it. | [chromeenterprise.google](https://chromeenterprise.google/policies/#BackgroundModeEnabled) |
| Disable Brave Rewards | Verified | Yes | Removes the feature. No measured effect on browsing speed. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Disable Brave Wallet | Verified | Yes | Removes the feature. No measured effect on browsing speed. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Disable Brave VPN | Verified | Yes | Removes the button. No measured effect on browsing speed. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Disable Leo AI assistant | Verified | Yes | Removes the feature. No measured effect on browsing speed. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Disable Brave News | Verified | Yes | Removes the feature. The new tab page loads no news. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Disable Brave Talk | Verified | Yes | Removes the shortcut. No effect on browsing speed. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Disable Playlist | Verified | Your choice | Removes the feature. No measured effect on browsing speed. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Disable Wayback Machine prompts | Verified | Your choice | Removes the prompt. No effect on browsing speed. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Disable Speedreader | Verified | Your choice | Removes the feature. Pages that were simplified load in full again. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Disable private windows with Tor | Verified | Only if you need it | Removes a privacy feature. No effect on browsing speed. | [github.com](https://github.com/brave/brave-core/tree/master/components/policy/resources/templates/policy_definitions/BraveSoftware) |
| Turn off search suggestions | Verified | Your choice | Keystrokes in the address bar aren't sent to the search engine. | [chromeenterprise.google](https://chromeenterprise.google/policies/#SearchSuggestEnabled) |

## Retired

A retired tweak is never applied again. Its definition stays so that a PC that has it can still undo it from its backup.

| Tweak | Class | Why |
|---|---|---|
| Game Mode on | Redundant | Game Mode is already on by default. The tweak wrote a value Windows does not need, and showed "Not applied" on PCs where Game Mode was on. Use Settings > Gaming > Game Mode if it was turned off. |
| Turn off background recording | Redundant | Background recording is already off by default, so there is nothing running to save. These values also switched off Game Bar captures entirely (not only background recording, as the description said). |
| Hardware-accelerated GPU scheduling | Redundant | Current drivers already turn this on for GPUs that support it, and Microsoft says you should not notice a significant change. Windows has its own switch under Settings > System > Display > Graphics; DLSS Frame Generation needs it on. |
| Reserve less CPU for background tasks | Unverified | SystemResponsiveness only affects threads registered with the multimedia scheduler (MMCSS), mainly audio. It does not raise game frame rates; no measured benefit. |
| Raise MMCSS priority for games | Unverified | The MMCSS "Games" task only affects games that register with MMCSS, which almost none do. No measured effect on frame rate or latency. |
| Disable fullscreen optimizations globally | Harmful | Undocumented global values with no demonstrated benefit on Windows 10 2004 and later, where flip-model presentation already gives fullscreen latency. They can break Alt+Tab, overlays and HDR. If one old game needs it, use that game's Properties > Compatibility > Disable fullscreen optimizations. |
| Turn off multimedia network throttling | Unverified | NetworkThrottlingIndex only limits packet processing while MMCSS multimedia playback runs, and setting it to off has no measured effect on downloads or game latency on current hardware. |
| Don't connect to suggested open hotspots | Obsolete | This value belongs to Wi-Fi Sense, which Microsoft removed from Windows 10 in 2018. It has no effect on Windows 10 1803 or later and Windows 11. |
| Remove startup app delay | Unverified | The delay keeps sign-in from competing with startup apps; removing it only moves the same work earlier. No measurement shows a faster usable desktop. Disable the startup apps themselves on the Startup Apps page instead. |
| Disable SysMain (Superfetch) | Harmful | SysMain's cache lives in standby memory that Windows frees the moment an app needs it, so disabling it does not lower real RAM use; apps you use often just start slower. No measured benefit on SSD systems. |
| Disable search indexing | Harmful | Indexing works mostly while the PC is idle and has little left to do once it has finished, but without it searches in Start, File Explorer and Outlook become slow or incomplete. To index less, choose the folders under Settings > Privacy & security > Searching Windows. |
| Set Downloaded Maps Manager to manual | Obsolete | Microsoft retired the Maps app in July 2025, so this service has nothing left to do, and changing how it starts has no measured benefit. On PCs where it was already disabled, the tweak would even have switched it partly back on. |
| Disable Retail Demo service | Redundant | The Retail Demo service only starts on shop display PCs. Everywhere else it never runs, so disabling it changed nothing. |
| Disable Fax service | Redundant | The Fax service is manual-start and only runs while you send or receive a fax. Disabling it saved nothing and only removed the feature. |
| Don't restart automatically while signed in | Unsupported | Windows only follows this policy when updates are set to install on a schedule, which this tweak never did. Microsoft now calls it a legacy policy that isn't meant for Windows 11 and warns it can stop updates from ever finishing. Use "Set active hours" instead. |
