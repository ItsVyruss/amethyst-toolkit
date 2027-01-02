## Amethyst Toolkit 0.9.0

A redesigned interface, and four new areas: Benchmark Lab, Hardware and Driver Center, the BIOS Optimizer, and G-SYNC & VRR. Your settings, backups, profiles and applied tweaks carry over.

### Redesigned interface

- **New sidebar**: Home, Optimization, Hardware, Gaming, Performance and Management. Categories fold, and Amethyst remembers which are open.
- **Top bar** with back, forward and tabs. **Ctrl+1** to **Ctrl+6** open a category and **Ctrl+B** collapses the sidebar.
- **New dashboard** with your hardware, its health, recommended tweaks and recent changes.
- **Settings** are split into General, Appearance and Advanced, each with a reset to defaults.
- Storage Health has its own page, search also covers the new pages and settings, and the colours are calmer.

### New

- **Benchmark Lab** (Performance): processor, graphics, memory, storage and latency tests, plus frame times from your games. Compare before and after a change, keep a history and export results. It says so when a difference is too small to call. Recording a game needs your own copy of Intel's PresentMon.
- **Hardware Intelligence** (Hardware): your processor, graphics cards, screens, memory, motherboard, drives and network adapters in detail. Anything that isn't reported is shown as such.
- **Driver Center** (Hardware › GPU Driver Manager): NVIDIA's driver releases for your PC, installed with a driver backup you can roll back to.
- **NVIDIA Driver Builder** (Hardware › GPU Driver Manager): makes a driver package with only the parts you choose, from NVIDIA's own signed installer.
- **BIOS Optimizer** (Hardware): recognises your motherboard and recommends documented values, each with its risk and source. It adds a dry run, a backup before every write, a check afterwards and undo. You still supply AMI's SCEWIN. No profile for a specific motherboard is included yet.
- **G-SYNC & VRR** (Gaming › NVIDIA, NVIDIA cards only): the driver's hidden variable refresh settings, including when frames are doubled (LFC), with a preview and backups. Based on the analysis by [Orbmu2k](https://github.com/Orbmu2k/NvidiaGsyncTweaks).

### Fixed

- The GPU debloater no longer removes some text settings that NVIDIA's installer needs.
- Laptops get the laptop driver when a desktop card has the same name.

### Before you use the new tools

These were tested automatically with simulated hardware, not yet on a range of real PCs:

- **BIOS Optimizer**: a wrong BIOS setting can stop a PC from starting, and a backup can only be restored from Windows. Know how to clear CMOS on your board first.
- **Driver Center and Driver Builder**: installing, rolling back and reduced packages haven't been tried with a real driver yet. Have NVIDIA's normal installer at hand.
- **G-SYNC & VRR**: the settings were worked out on driver 621.12. On other drivers Amethyst asks before using them. Restarting the driver turns the screen black for a moment.
- **Benchmark Lab**: use the results to compare your PC with itself, not with other benchmarks.
