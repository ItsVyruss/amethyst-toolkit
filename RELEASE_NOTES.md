## Amethyst Toolkit 0.1.9

A performance release: Amethyst starts faster, uses about half the memory, and feels smoother.

### Faster and lighter

- **About half the memory.** Idle memory use drops from about 220 MB to about 115 MB, and the memory Amethyst holds for itself from about 104 MB to 36 MB.
- **Starts about a quarter faster.** System details are now read directly instead of through WMI, and the app is no longer unpacked into memory at every launch.
- **Smaller installer:** 45 MB instead of 61 MB.
- **No waiting on pages.** The BIOS, Startup Apps and Dashboard pages load their details in the background, so the window never freezes while they open.
- Nothing runs in the background while Amethyst sits idle.

### Smoother

- Pages fade in, buttons respond to hover and clicks, switches slide when you flip them, and the playbook progress bar moves smoothly. Dialogs and expanded details fade in.
- All animation is skipped when Windows **Animation effects** is off (Settings → Accessibility → Visual effects).

### Fixes

- **The window fits small or scaled screens.** On displays such as 1366×768 at 125% scaling, the window used to open partly off-screen.
- Windows version details no longer leave registry handles open.

Update from **Settings → Download and install**. The download is checked against `SHA256SUMS.txt` before it runs, and your settings, backups and imported profiles are kept.
