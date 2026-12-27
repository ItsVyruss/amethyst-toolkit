# Network

The **Network** group of the sidebar configures and measures the PC's network. It follows three rules:

1. **Real settings only.** Every setting is a real driver property or a Windows setting, read from the system and written through a supported interface. Switches that do nothing aren't shown.
2. **Measure, don't promise.** Each setting says how measurable its benefit is, and the Latency and Diagnostics pages let you measure before and after.
3. **Everything can be undone.** Every change records the original value, the new value, the time and the adapter. You can undo one setting, a whole run, or everything.

## Pages

The settings pages are tabs under **Tweaks › Network**. The three measuring pages (Diagnostics, Latency, Stability) are under **Diagnostics**. Each page's header links to related pages. See [ARCHITECTURE.md](ARCHITECTURE.md#navigation).

| Page | What it does |
|---|---|
| Network Diagnostics | Shows each adapter's model, driver version and date, MAC, link speed, connection type, IPv4/IPv6 addresses, gateway, DNS, Wi-Fi signal, network profile and error counters, plus the system TCP settings. **Run diagnostics** tests the gateway, external connectivity (ping and HTTPS), DNS (Windows' resolver, the configured servers and public resolvers), web access (Windows' own connectivity check), packet loss and latency consistency. It then says whether a problem lies with the adapter, the router, DNS or upstream. Also pings a host and looks up names and addresses, only when you ask. |
| Latency and Responsiveness | Baseline latency to the router and three public resolvers (average, min, max, jitter, loss), and latency under load (bufferbloat grade). |
| Network Stability | Per-adapter checks: packet errors and discards, forced link speed, a slow link on a gigabit adapter, EEE/green Ethernet, Windows power-off, DHCP lease, static IP, Wi-Fi power saving and roaming. Also shows disconnect counts from the event logs (7 days) and runs a DNS reliability test. |
| Network Profiles | Balanced, Maximum Stability and Custom. You always see a preview of each change (from → to) and of anything skipped before it's applied. |
| DNS | Current servers per adapter. Set Cloudflare, Google, Quad9 or OpenDNS (IPv4, optionally IPv6), custom servers, or automatic. **Restore previous**, show or flush the cache, test resolution and compare resolvers. |
| TCP/IP | Receive-window auto-tuning, ECN, congestion provider, system RSS/RSC, the IPv4/IPv6 configuration of each adapter, IPv6 binding, network profile (Private/Public), and an MTU check. |
| Network Adapter | Settings that wired and wireless adapters share: RSS, RSS queues, RSC, interrupt moderation, checksum offload, LSO, receive/transmit buffers, selective suspend, packet coalescing, ARP/NS offload, wake-on-LAN, and "Allow the computer to turn off this device". |
| Ethernet | Ethernet-only properties: speed and duplex, flow control, jumbo frames, EEE, green Ethernet / power saving, Gigabit Lite, Intel ULP and SIPS, and VLAN ID. |
| Wi-Fi | Connection details from the WLAN API: SSID, signal (dBm and quality), band, channel, frequency, PHY standard, link rates, security, BSSID, and the standards the adapter supports. Below them are the Wi-Fi-only properties and the power plan's wireless power-saving mode. |
| Advanced Network Settings | Every advanced property the driver exposes, including vendor settings with no notes. Choices come only from the driver's own list. |
| Reset and Recovery | The change history, with Undo per setting and per run, **Restore original settings**, **Export backup**, the recovery commands, and steps for an adapter that disappears. |

Ethernet-only and Wi-Fi-only settings are kept apart. Each known setting has a scope (`Any`, `Ethernet` or `WiFi`), and the adapter's kind decides where it can appear. The kind comes from `NDIS_PHYSICAL_MEDIUM`, which is 14 for 802.3 and 9 or 1 for Wi-Fi; when a driver reports "unspecified", the media type and description decide. The Ethernet page lists only wired adapters and the Wi-Fi page only wireless ones. Profiles never apply an Ethernet setting to a Wi-Fi adapter, or the reverse, and the worker refuses such a change even if one is sent.

## How settings are read and written

Reading takes about 2 seconds, in one PowerShell process and with no administrator rights:

- `Get-NetAdapter -Physical`, `Get-NetAdapterAdvancedProperty` (keyword, label, value, the valid values and labels, the driver default, numeric min/max/step), `Get-NetAdapterPowerManagement`, `Get-NetAdapterBinding ms_tcpip6`, `Get-NetAdapterStatistics`
- `Get-NetIPInterface`, `Get-NetIPAddress`, `Get-NetRoute`, `Get-DnsClientServerAddress`, `Get-NetConnectionProfile`, CIM `Win32_NetworkAdapterConfiguration` (DHCP lease)
- `Get-NetTCPSetting -SettingName Internet` and `Get-NetOffloadGlobalSetting`
- Whether DNS is set manually, read (never written) from the adapter's `NameServer` value
- In-process: the WLAN API (`wlanapi.dll`) for the Wi-Fi connection, and the power API (`powrprof.dll`) for the plan's wireless power-saving mode

Writing goes through the existing elevated worker (`NetworkApplyJob`, see [ARCHITECTURE.md](ARCHITECTURE.md)), with one UAC prompt per apply:

| Setting | Interface |
|---|---|
| Adapter properties | `Set-NetAdapterAdvancedProperty -NoRestart` for each property, then one `Restart-NetAdapter` per adapter. A disabled adapter isn't restarted, so it isn't enabled by accident. |
| Auto-tuning, ECN | `netsh interface tcp set global autotuninglevel=… / ecncapability=…` |
| Congestion provider | `netsh interface tcp set supplemental template=internet congestionprovider=…` |
| System RSS / RSC | `Set-NetOffloadGlobalSetting` |
| DNS | `Set-DnsClientServerAddress` (reset, then set the fixed families), then `Clear-DnsClientCache` |
| Network profile | `Set-NetConnectionProfile -NetworkCategory Private/Public`. Domain networks are left alone. |
| IPv6 binding | `Enable-/Disable-NetAdapterBinding -ComponentID ms_tcpip6` |
| Wireless power saving | `PowerWriteACValueIndex` / `PowerWriteDCValueIndex` on the active plan, then re-activate it |
| Allow the computer to turn off this device | `Set-NetAdapterPowerManagement -AllowComputerToTurnOffDevice`, only where Windows has that parameter. On builds without it, such as current Windows 11 Insider builds, the page shows the value read-only and points to Device Manager. The undocumented `PnPCapabilities` registry value is not written. |

The worker re-reads the configuration itself and checks every change against it (`NetValues.Validate`) before anything is written:

- The adapter exists (by GUID).
- The property exists on that adapter.
- The value is one of the driver's own valid values, or a number within its min/max/step.
- The scope matches the adapter's kind.
- System values come from fixed lists. BBR2 additionally needs Windows 11.
- DNS addresses parse for the right family.

Free-text properties, such as a MAC address override, are never written. Every value is also quoted in PowerShell. A change that names something Windows doesn't report is refused and recorded as *Failed* or *Not supported*.

After writing, everything is read back. A change counts as applied only if Windows now reports the new value. If Windows still reports the old one, the result says so ("Windows did not keep the change").

## Profiles

Profiles are lists of intents, resolved for each adapter against what its driver offers:

| Intent | Meaning |
|---|---|
| `default` | the driver's default |
| `max` | the highest value allowed, on the driver's step |
| `value:A\|B` | the first of these values the driver accepts |
| `display:text` | the choice whose label contains the text, such as "No SMPS" |

If nothing fits, the setting is skipped and the reason appears in the preview.

| | Balanced | Max Stability |
|---|---|---|
| RSS | on | on |
| RSS queues | default | – |
| RSC | default | default |
| Interrupt moderation | default | on |
| Checksum offload | Rx & Tx | Rx & Tx |
| LSO | default | default |
| Receive buffers | default | max |
| Transmit buffers | default | – |
| Selective suspend (USB) | default | off |
| Speed & duplex | Auto | Auto |
| Flow control | default | default |
| EEE / green Ethernet / power saving | default | off |
| Intel ULP | default | off |
| Intel SIPS | default | off |
| Wi-Fi roaming aggressiveness | default | – |
| Wi-Fi MIMO power save | default | No SMPS |
| Wi-Fi power saving (plugged in) | – | Max performance |
| Allow Windows to turn the adapter off | – | not allowed |
| Auto-tuning | Normal | Normal |
| Congestion provider | CUBIC | – |
| System RSS / RSC | on / on | on / on |

"–" means left alone. The Low Latency and Maximum Throughput presets were removed: the part that fixes a real problem (power saving that drops the link or causes Wi-Fi spikes) is in Maximum Stability, and the rest made no measurable difference on a working connection. No profile:

- disables offloads or interrupt moderation
- forces a link speed
- turns on jumbo frames or changes the VLAN
- disables IPv6
- changes DNS or the network profile
- changes ECN or the congestion provider (except Balanced resetting it to CUBIC)

Unit tests check this for every profile.

**Custom** saves the current value of every known setting that matters while the PC is awake (adapter properties with notes, the TCP globals, and the plan's wireless power saving) to `network/custom-profile.json`. You can apply them again later, for example after a driver update resets the adapter, and export or import them as a file. An imported file may only hold those kinds of setting, and its values are checked against this PC's driver in the preview and again before writing. Values are matched to the adapter by GUID. If the GUID changed, the adapter is matched by model instead. DNS, IPv6 and the network profile aren't saved, because they belong to a particular network rather than to a tuning.

**System-wide TCP settings** (auto-tuning, ECN, congestion provider, RSS, RSC) can only be put back to Windows' defaults on the TCP/IP page: Normal, Disabled, CUBIC, Enabled, Enabled. The other values don't help normal connections. The worker still accepts them, so undoing an earlier change or applying a saved Custom profile restores exactly what was there.

## Evidence for each setting

Every known setting explains:

- what it changes
- which workload it helps
- its downsides
- the hardware it needs
- how measurable the benefit is: **Measurable**, **Situational**, **Rarely measurable** or **No performance effect**

The full text is in `NetKnowledge.cs` and appears under "Evidence and tradeoffs" on each row. In summary:

- **Measurable.** RSS, checksum offload, auto-tuning (Normal versus Disabled or Restricted on a fast link), Wi-Fi power saving (spikes to the router), and the system RSS switch.
- **Situational.** RSS queues, LSO, buffers (only where discards occur), selective suspend, speed and duplex, flow control, jumbo frames (LAN only), EEE and green Ethernet (link drops on some hardware), Intel ULP, roaming aggressiveness, preferred band, MIMO power save, channel width, wireless mode, throughput booster, transmit power, ECN (only on paths that mark it), the congestion provider (sending only), IPv6, DNS, and the Windows power-off checkbox.
- **Rarely measurable.** RSC, interrupt moderation, the interrupt moderation rate, packet coalescing, SIPS, and U-APSD. Disabling interrupt moderation can save microseconds, but internet latency is measured in milliseconds, and the cost is higher CPU and DPC load.
- **No performance effect.** ARP/NS offload, wake-on-LAN and WoWLAN, priority/VLAN tagging, VLAN ID, and the network profile.

**DNS only affects name resolution.** It changes how quickly a connection starts, not ping, jitter or throughput. The DNS page states this at the top.

**MTU is displayed and checked, never changed.** The check uses ping with don't-fragment to find the path MTU to 1.1.1.1 and compares it with the interface MTU. It explains PPPoE (1492) and tunnels, and notes that path MTU discovery normally handles the difference.

## Measurements

All measurements run only when you click. Nothing runs in the background.

- **Latency** uses ICMP echo, 40 samples per target at 200 ms intervals. If the first three pings fail but a TCP connection works, the test switches to timing TCP handshakes to port 443, so a firewall that drops ping isn't mistaken for an outage. Statistics: min, average, median, max, jitter (mean absolute difference between consecutive replies) and loss.
- **Latency under load** first measures idle latency. Then for about 8 seconds each it downloads, and afterwards uploads, over four parallel HTTPS streams to Cloudflare's public speed-test endpoints (`speed.cloudflare.com/__down`, `/__up`) while it pings 1.1.1.1. You confirm before it runs, because on a fast connection it uses hundreds of MB. The grade depends on how far average latency rises under load:

  | Rise | Grade |
  |---|---|
  | < 5 ms | A+ |
  | < 30 ms | A |
  | < 60 ms | B |
  | < 200 ms | C |
  | < 400 ms | D |
  | more | F |

  The result explains that bufferbloat lives in the router or modem queue, and that SQM (fq_codel or cake) on the router fixes it. Windows settings can't.
- **DNS comparison** sends standard queries over UDP straight to each server: the current ones and the four presets. That bypasses Windows' cache. Each server gets one warm-up round and three timed rounds of four names, and the test reports the median, min, max and failures.
- **Diagnostics classification** (`DiagnosticClassifier`) works from plain facts and is unit-tested. In order:
  1. **Adapter:** no adapter up, only a 169.254.x.x address (DHCP failed), no address, or no gateway.
  2. **Gateway:** nothing answers, not even the router.
  3. **Upstream:** the router answers but neither ping nor HTTPS gets past it.
  4. **Proxy:** web requests work but direct connections don't.
  5. **Upstream (sign-in page):** Windows' connectivity check returns something else.
  6. **DNS:** connections by IP work but name resolution fails. The result says whether the configured servers or public resolvers answer.
  7. **Quality:** loss of 2% or more, jitter over 20 ms, or more than 20 ms to the router. The result says whether the trouble starts on the local link or beyond the router.

  A server that drops ICMP is never treated as an outage when HTTPS works.

## Safety and rollback

- **Before writing anything,** the worker reads the real current value of each setting and saves the run to `network/runs/<time>-<id>.json` with each entry's original value, new value, time, adapter name and description, and status.
- **Run files are never deleted or replaced by later runs.** A rollback is a new run whose entries point at the entries they undo (`RevertsRunId`, `RevertsEntryId`).
- **The first time Amethyst changes anything on the network,** the whole configuration is saved to `network/baseline.json`. It's written with `FileMode.CreateNew`, so it's never overwritten.
- **Undo one setting** (on its row, or in the history), or **undo a whole run** (applied entries in reverse order).
- **Restore original settings** puts every setting Amethyst ever changed back to the earliest recorded original value.
- **Rollbacks find the adapter after a driver reinstall** even when its GUID changed, by matching the model if exactly one adapter matches. If the adapter is gone, the rollback says so instead of failing silently.
- **Export backup** writes one JSON file with the baseline, every run and the current configuration.
- **Each change is recorded in the app's history** (`OperationHistory`, area "Network") too.
- **Warnings before applying:**
  - The confirmation lists every change (from → to).
  - It warns when an adapter will restart (a few seconds offline).
  - It needs an explicit tick for risky values: turning off interrupt moderation, checksum offload, LSO or RSS; forcing a speed; jumbo frames; VLAN ID; wireless mode; disabling IPv6; auto-tuning other than Normal; BBR2; switching to a Private profile.
- **Recovery commands** never run automatically, and each asks first:
  - Flush DNS cache
  - Renew DHCP
  - Restart adapter
  - Scan for hardware changes (`pnputil /scan-devices`)
  - Reset Winsock (with an explicit tick)
  - Reset TCP/IP (with an explicit tick; the current addresses and DNS are recorded in the history first)
  - Windows Network reset (opens Settings; Windows asks there)

### If an adapter disappears after a change

1. Wait up to 30 seconds. An adapter restarting after a property change can take that long.
2. Click **Scan for hardware changes** on Reset and Recovery, or use Device Manager > Action > Scan for hardware changes.
3. In Device Manager, choose View > Show hidden devices and check Network adapters. If the adapter is disabled, enable it.
4. If it's still missing or shows an error, reinstall the driver from the PC or motherboard maker and restart.
5. Once the adapter is back, use **Restore original settings**. It finds the adapter by model if its GUID changed.
6. As a last resort, use Settings > Network & internet > Advanced network settings > Network reset.

## Resources

- No background service, timer or polling. Reading the configuration starts one PowerShell process, which exits when it's done. The pages share the result for 45 seconds.
- No new packages. Everything uses .NET, the NetAdapter, NetTCPIP and DnsClient cmdlets, CIM, netsh, ipconfig, pnputil and the Win32 WLAN and power APIs.
- Outside connections happen only when you run a test:
  - ICMP and TCP to 1.1.1.1, 8.8.8.8 and 9.9.9.9
  - DNS queries to your configured servers and the four presets
  - `http://www.msftconnecttest.com/connecttest.txt`, Windows' own check
  - Cloudflare's speed-test endpoints, for the load test only, after you confirm

## Code

| Where | What |
|---|---|
| `src/Amethyst.Core/Network/NetModels.cs` | Snapshot, adapter and property models |
| `NetSnapshotParser.cs` | Tolerant JSON parser and adapter-kind classification |
| `NetKnowledge.cs` | Every known setting's explanation, scope, evidence and profile intents, plus intent resolution and the multi-gig guard |
| `NetChanges.cs` | Setting targets, changes, value read/display, validation |
| `NetworkProfiles.cs` | Profile planning and the Custom profile |
| `NetworkApplier.cs` | `INetworkSystem` and the apply → verify flow |
| `NetworkBackupStore.cs` | Runs, baseline, export, rollback planning |
| `WindowsNetworkSystem.cs` | The real system: the snapshot script and the writers |
| `NetNative.cs` | WLAN and power API interop, Wi-Fi maths |
| `LatencyProbe.cs`, `DnsProbe.cs`, `NetworkDiagnostics.cs` | Measurements, the classifier and path MTU |
| `NetworkMaintenance.cs` | Stability checks, event counts, recovery commands |
| `src/Amethyst.App/Pages/Network/` | The pages and shared UI (`NetUi`, `SettingsEditor`) |
| `tests/Amethyst.Core.Tests/NetworkTests.cs` | Unit tests, with an in-memory `FakeNetworkSystem` |

## What was not verified on real hardware

The unit tests run the parsing, validation, planning, apply/verify, rollback, backup and classification logic against an in-memory system. During development the snapshot script was run read-only on one PC (a Realtek 5GbE adapter, Windows 11 build 26300) to check its output. During development, nothing was applied to a real adapter, no netsh or DNS writes ran, the recovery commands weren't run, and the Wi-Fi reader and bufferbloat test weren't run.
