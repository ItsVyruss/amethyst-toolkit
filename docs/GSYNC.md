# G-SYNC and VRR settings

The **G-SYNC & VRR** page (Tweaks › Hardware) shows and changes hidden settings of NVIDIA's display driver for variable refresh: when frames are doubled, how flicker is smoothed, when variable refresh is active, and what the cursor does while a game delivers no frames. It is only shown on PCs with an NVIDIA graphics card.

NVIDIA doesn't document these settings. Nothing needs changing unless you have a problem they address.

## Where this comes from

What the settings mean was worked out by **Orbmu2k** and published in [NVIDIA G-SYNC Tweaks](https://github.com/Orbmu2k/NvidiaGsyncTweaks), from an analysis of driver **621.12**. That project has no licence, so none of its code or text is included here. Amethyst's version is its own implementation of the documented facts: value names, defaults, meanings and the frame doubling rule.

## Using it

1. Choose new values. Nothing is written yet; **LFC / Frame Doubling** calculates what your choice would do at your refresh range.
2. **Review changes** lists each one: now, new, driver default, effect, side effects, risk, and whether it is tested on your driver.
3. **Apply and restart driver**, or **Apply, restart later**. The driver only reads these values when it starts. With Fast Startup on, *Shut down* isn't a restart.

**Backups** holds the values from before every change. Restore a whole backup, a single setting, or everything to how it was before Amethyst's first change. **Reset** next to a setting removes the value, which returns it to the driver's default.

## Frame doubling (LFC)

Below its minimum refresh rate a display can't wait for the next frame, so the driver shows each frame two or more times. NVIDIA's default picks the multiplier whose refresh rate lands nearest the middle of the display's range (measured in frame time), with a 15% preference for the one in use. On fast displays that starts well above the minimum:

| Range | Doubling starts below | and ends above |
|---|---|---|
| 48-120 Hz | 50.0 fps | 52.8 fps |
| 48-144 Hz | 52.5 fps | 55.5 fps |
| 48-240 Hz | 58.4 fps | 61.6 fps |
| 48-360 Hz | 61.8 fps | 65.2 fps |

A game around 60 fps on a 240 Hz display therefore keeps switching between 60 and 120 Hz, which can show as flicker. **Lowest multiplier** doubles only below the display's minimum. **Custom** keeps NVIDIA's rule with another preference for the multiplier in use.

The preview is calculated, not measured. The minimum comes from the display's own data where it reports one, and is often only approximate; enter the figure from its manual if you know it.

## Settings

All are `REG_DWORD` values in the card's own driver key, `HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\<number>`. They apply to every display on that card. Each setting's details on the page explain its effect, its side effects and how certain that is.

| Setting | Registry value | Default | Choices | Risk |
|---|---|---|---|---|
| When frames are doubled | `vrrFrameSplitBehavior` | NVIDIA default | default, lowest, or custom 0-100% | Normal |
| Frame time tracking | `vrrDecayCoefficient` | 30% | 1-100 % | Normal |
| Hitch filter pause | `anomalousFrametimeDetectionCooldown` | 10 frames | 1-1000 frames | Use with care |
| Frame generation pacing | `enableVrrFlipMetering` | On | On, Only frames that carry a count, Off | Experimental |
| Frame smoothing | `enableVrrFrameSmoothing` | On | On, Off | Normal |
| Longest delay | `vrrDeflickerMaxUs` | 3000 µs | 0-20000 µs | Normal |
| Strength | `vrrMonAdj` | 50% | 0-100 % | Normal |
| Longest delay on G-SYNC Pulsar | `vrrDeflickerMaxPulsar` | 60% | 0-100 % | Normal |
| Keep VRR always on | `VRRAlwaysOn` | Off | Off, On | Use with care |
| Tearing | `forceVrrTearingMode` | Each program decides | Each program decides, Always allow, Never allow | Use with care |
| Turn off Windows' own VRR | `disableOSVRR` | Off | Off, On | Use with care |
| Detect VRR over DisplayPort | `enableAdaptiveSync` (bits 0x3) | On | Off, On | Use with care |
| Detect VRR over HDMI | `enableAdaptiveSync` (bits 0x10) | On | Off, On | Use with care |
| VRR with several displays | `enableAdaptiveSync` (bits 0x4) | On | Off, On | Use with care |
| Highest VRR refresh rate | `vrrMaxRRx1k` | No limit | 0 or 60-1000 Hz | Use with care |
| Extra blank lines | `vrrVblankExtension` | 16383 lines | 0-65535 lines | Use with care |
| Blanking update pause | `vblCooldownTimeMs` | 10000 ms | 0-600000 ms | Use with care |
| Move the cursor while a game stalls | `enableVrrCursorRelease` | On | Off, On | Use with care |
| Lowest cursor refresh rate | `minVrrCursorFPS` | 30 Hz | 0-240 Hz | Normal |
| Cursor safety gap | `vrrCursorMarginUs` | 1500 µs | 0-20000 µs | Normal |
| Smart detection | `vrrSmartDetection` | Off | Off, Near-still content, Uneven frame times, Both | Experimental |
| Near-still: frame time | `vrrSlideShowModeThresholdMs` | 1000 ms | 20-60000 ms | Experimental |
| Near-still: hold time | `vrrSlideShowModePeriodMs` | 2000 ms | 0-60000 ms | Experimental |
| Uneven: trigger level | `vrrEntropyThreshold` | 100 | 1-10000 | Experimental |
| Uneven: taken off per frame | `vrrEntropyDecrease` | 30 | 0-1000 | Experimental |
| Uneven: kept per frame | `vrrEntropyDecay` | 1000‰ | 1-1000 ‰ | Experimental |
| Uneven: highest score | `vrrEntropyMax` | 6000 | 100-100000 | Experimental |
| Uneven: hold time | `vrrEntropyDelayPeriodMs` | 500 ms | 0-60000 ms | Experimental |
| Leaving the out-of-range state | `vrrHysteresisParam` | 500000 ns | 0-5000000 ns | Experimental |
| Strict display check | `enableVrrDisplayValidation` | Off | Off, On | Experimental |
| Optimised display timing | `GsyncTimingOptimizationPolicy` | Allowed | Allowed, Not allowed | Experimental |
| VRR with very short blanking | `bIgnoreBlankingReqForDRR` | Off | Off, On | Experimental |
| Look-ahead limit | `RmVrrMaxFrameDeltaOverride` | 0 ms | 0-1000 ms | Experimental |
| Keep memory clock up when one output uses two heads | `RmInternalVrrMclkOn2h1or` | Driver decides | Driver decides, On, Off | Experimental |

## Safety

- **The right card.** The key's number comes from Windows' device manager, never from a guess like `0000`. The card's place on the PCI bus is compared with what the NVIDIA driver reports, and the key must belong to an NVIDIA device. With several cards you choose which one.
- **The right driver.** Amethyst looks for every setting's name in the installed driver file, without changing it. A setting that isn't in there can't be written. On drivers other than 621.12 the settings count as untested, and applying asks you to accept that. If the file can't be checked, nothing can be changed. All of this is repeated after a driver update, and the page tells you when one removed your values.
- **Only listed values.** Only the values above can be written, within the limits shown. This is checked again by the elevated part, right before the registry.
- **Backup first.** All the settings are saved before the first write, in `gsync/backups/` in the data folder. Without a backup nothing is written.
- **All or nothing.** Every write is read back. If one fails, the ones before it are put back. If a value changed since you looked at the preview, nothing is written.
- **Driver restart.** It is never done without asking. Screens go black for a moment, and games, video and recordings can crash. Amethyst closes nothing for you. Afterwards it waits for the card to run again; if it doesn't, the previous values are put back and the driver is restarted once more.

## If the picture doesn't come back

1. Wait half a minute: Amethyst may be putting the previous values back.
2. Press **Win+Ctrl+Shift+B**, which resets the graphics output.
3. Restart the PC.
4. Still nothing: start Windows in Safe Mode, where NVIDIA's driver isn't used. Open Amethyst and restore the backup, or delete the values above from the card's key in Registry Editor. Without them the driver uses its defaults.

Installing the driver again with *Clean installation* may also remove them.

## Limits

- The effect of these settings has not been measured by Amethyst on real displays. The automated tests use a made-up PC: no real registry, driver or display.
- G-SYNC compatibility is shown as the NVIDIA driver reports it. How well a display copes isn't something software can tell.
- On laptops where the processor's graphics drive the screen, these settings don't reach it.
- Restoring a driver key with a stored value of another type than a number is refused; such values are left alone.

## In the code

`src/Amethyst.Core/Vrr/`: `VrrSettings.cs` is the list of settings, `FrameSplit.cs` the doubling rule, `VrrApplier.cs` the changes, and `IVrrSystem` everything that touches the PC. `WindowsVrrSystem` is the real one; `VrrTests.cs` has a made-up one. The page is `GsyncPage.cs`. When a newer driver has been analysed, change `VrrCatalog.AnalysedDriver` and check the defaults.
