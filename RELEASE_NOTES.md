## Amethyst Toolkit 0.3.0

A rebuilt interface, a GPU Driver Debloater, a cleaner Windows Optimization list with placebo tweaks retired, and a conservative AMD BIOS profile that never touches overclocks.

### New interface

- A dark charcoal and amethyst theme across every page, with consistent buttons, dialogs and states.
- A collapsible, sectioned sidebar with new **Pending Changes**, **Applied Tweaks**, **Updates** and **About** pages.
- A rebuilt dashboard: a banner showing the changes that are left, summary tiles and resources.
- Tweaks have a category rail, filters and expandable details that explain risk and impact. **Apply now** and **Revert now** act on a single tweak straight away.

### GPU Driver Debloater (Profiles)

- Scans NVIDIA and AMD software, services, scheduled tasks, startup entries, settings and leftover files.
- Has **Recommended**, **Minimal** and **Custom** presets. Removal goes through the vendor's own uninstallers, or disables items reversibly with a backup. Anything reversible can be restored.
- **Fresh install**: finds the driver on NVIDIA's or AMD's own site and downloads it only from official hosts, with resume. It checks the signature, leaves out the components you don't want, runs the vendor's setup and checks the installed version afterwards. It never restarts without asking.

### Windows Optimization: placebo tweaks retired

- 11 tweaks with no measured benefit, or with a wrong description, are retired: startup delay, SysMain, Retail Demo, Fax, Game Mode (already on by default), background recording, MMCSS SystemResponsiveness and Games priority, global fullscreen optimizations, NetworkThrottlingIndex and Wi-Fi Sense (removed from Windows in 2018).
- If Amethyst applied one of them on your PC, it stays listed until you undo it. Values set by a playbook are left alone. Retired tweaks can't be applied again or recommended, and they no longer count on the dashboard.
- Corrected descriptions for HAGS (no longer recommended), transparency, Widgets, search indexing and the Maps service.

### BIOS: conservative AMD profile

- The AMD preset is replaced with a small, researched set: CPPC and preferred cores on, prefetchers kept on, DF C-states off, PCIe ASPM, L1SS, CLKREQ# and PSPP off, NVMe D3Cold off, and network boot skipped. Resizable BAR is opt-in.
- It no longer changes BCLK, SATA mode, security, onboard devices or PCIe link speed.
- The app now refuses any clock, voltage, PBO, EXPO, timing or memory-training setting, even if a preset lists one. Every setting and the reason for it is documented in `docs/AMD_BIOS_PROFILE.md`.

### Unchanged

APBX import and reapply, NVIDIA profiles, Startup Apps, Power Plans, updates, and all your settings, backups and history carry over as they are. Releases no longer bundle the Amethyst OS playbook; it comes from the Amethyst OS repository, and the app keeps it up to date from there.

Update from **Settings → Download and install**. The download is checked against `SHA256SUMS.txt` before it runs, and your settings, backups and imported profiles are kept.
