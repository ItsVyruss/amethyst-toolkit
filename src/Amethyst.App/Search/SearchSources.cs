using Amethyst.Core;
using Amethyst.Core.Bios;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.Nvidia;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Search;

namespace Amethyst.App.Search;

/// <summary>
/// What the global search covers, gathered from the same sources the pages use. Built on a background thread the
/// first time search opens after something may have changed, then kept until the next page change.
/// </summary>
public static class SearchSources
{
    /// <summary>Targets the window knows how to open (see MainWindow.OpenSearchResult).</summary>
    public const string Page = "page", Playbook = "playbook", PlaybookEntry = "playbook-entry", CheckArea = "check-area", Gpu = "nvidia",
        BiosPreset = "bios-preset", BiosSetting = "bios-setting", Url = "url";

    /// <param name="pages">Sidebar pages: key, title, description, the sidebar area (null when the page is the whole area) and extra keywords.</param>
    public static List<SearchEntry> Build(IEnumerable<(string Key, string Title, string Description, string? Section, string Keywords)> pages)
    {
        var list = new List<SearchEntry>();
        void Safe(string what, Action add)
        {
            try { add(); }
            catch (Exception ex) { Log.Warn($"Search: skipped {what}: {ex.Message}"); }
        }

        // "Page · Network": results say where in the sidebar the page lives, and the group's name is searchable too.
        foreach (var (key, title, description, section, keywords) in pages)
            list.Add(new(section == null ? "Page" : "Page · " + section, title, description, Page, key, $"{keywords} {section}".Trim(), LibrarySearch.PageBoost));

        Safe("tweaks and tools", () =>
        {
            // A tool that only opens a page of the same name would be the same result twice.
            var titles = list.Select(e => e.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
            list.AddRange(LibrarySearch.Entries().Where(e => LibraryCatalog.Find(e.ItemId!) is not { Tool: { Kind: ToolKind.Page, Args: null } } || !titles.Contains(e.Title)));
        });

        Safe("playbooks", () =>
        {
            foreach (var entry in PlaybookLibrary.All())
            {
                list.Add(new("Playbook", entry.Title, $"Version {entry.ActiveVersion}", Playbook, entry.Id, entry.Name));
                var parsed = PlaybookLibrary.Load(entry.Id, entry.ActiveVersion);
                foreach (var o in parsed.Config.Options)
                    list.Add(new("Playbook option · " + entry.Title, o.Text is { Length: > 0 } t ? t : o.Name, o.Page, Playbook, entry.Id, o.Name));
                // Entries open where their state on this PC is shown. That page is about one playbook, the one the scan uses.
                var checkedOne = entry.Id == Amethyst.Core.Checkup.PcScan.Choose()?.Id;
                foreach (var a in parsed.Actions)
                    list.Add(new("Playbook entry · " + entry.Title, a.Summary, System.IO.Path.GetFileName(a.SourceFile), checkedOne ? PlaybookEntry : Playbook, checkedOne ? "a:" + a.Index : entry.Id, a.Type));
                if (!checkedOne) continue;
                foreach (var t in PlaybookCatalog.Load(System.IO.Path.Combine(parsed.Root, "Executables")).Tweaks.Where(t => !t.Retired))
                    list.Add(new("Playbook entry · " + entry.Title, t.Name, t.Description, PlaybookEntry, "t:" + t.Name, $"{t.Category} {t.Id}"));
            }
        });

        Safe("PC Checker", () =>
        {
            // Kinds of result. Only settings no other source lists: hardware, graphics, network and security checks of the last scan.
            foreach (var i in ScanRunner.Last?.Items.Where(i => i.Fix is Amethyst.Core.Checkup.FixKind.Page or Amethyst.Core.Checkup.FixKind.Manual || i.Id.StartsWith("hw.", StringComparison.Ordinal) || i.Id.StartsWith("sec.", StringComparison.Ordinal)).Where(i => !i.Id.StartsWith("playbook:", StringComparison.Ordinal)) ?? [])
                list.Add(new("PC Checker", i.Title, $"{Amethyst.Core.Checkup.CheckText.Label(i.Status)}, last scan", CheckArea, i.Id, Amethyst.Core.Checkup.CheckText.Title(i.Area)));
        });

        Safe("GPU profiles", () =>
        {
            foreach (var p in NvidiaLibrary.Bundled().Concat(NvidiaLibrary.Imported()))
                list.Add(new("GPU profile", p.Title, p.Description, Gpu, p.Id, p.FileName));
        });

        Safe("BIOS presets", () =>
        {
            foreach (var p in BiosPresets.Custom())
                list.Add(new("BIOS preset", p.Title, p.Description, BiosPreset, p.Id, $"{p.Category} {p.Platform}"));
        });

        Safe("BIOS settings", () =>
        {
            if (BiosStore.LoadCurrent() is { } script)
                foreach (var s in script.Settings)
                    list.Add(new("BIOS setting", s.Name, s.Help, BiosSetting, s.Key, s.CurrentLabel));
        });

        list.AddRange(AppSettingsEntries());
        list.AddRange(Docs());
        return list;
    }

    private static IEnumerable<SearchEntry> AppSettingsEntries() =>
    [
        new("Setting", "Check for app updates when Amethyst opens", "One request to GitHub at launch", Page, "settings", "update github release version"),
        new("Setting", "Check playbooks for updates when Amethyst opens", "Uses each playbook's own GitHub source", Page, "settings", "playbook update"),
        new("Setting", "Offer a System Restore point before risky changes", "Asked before playbooks, moderate and advanced tweaks", Page, "settings", "restore point backup"),
        new("Setting", "Download and install update", "Install a newer Amethyst Toolkit release", Page, "updates", "update upgrade"),
        new("Setting", "Theme", "Amethyst or Black", Page, "appearance", "appearance dark black color colour look"),
        new("Setting", "Animations", "Amethyst's own animations", Page, "appearance", "appearance motion"),
        new("Setting", "Open Amethyst on", "The page shown at start", Page, "settings", "start page startup"),
        new("Setting", "Gaming Mode", "Keep Amethyst out of the way while a full-screen game runs", Page, "settings", "game quiet"),
        new("Setting", "Restart Amethyst as administrator", "Asks once instead of at each change that needs it", Page, "advanced", "admin elevated uac"),
        new("Setting", "Open data folder", "Settings, backups, imported profiles and logs", Page, "advanced", "backup folder"),
        new("Setting", "Open logs", "Amethyst's log files", Page, "advanced", "log diagnostics"),
        new("Setting", "Detailed log", "Write routine steps too, for a problem report", Page, "advanced", "log verbose debug"),
        new("Setting", "Keep log files", "How long old logs stay", Page, "advanced", "log delete days retention"),
        new("Setting", "Show a dot on the bell", "When an update or a restart is waiting", Page, "appearance", "notification badge"),
        new("Setting", "Keyboard shortcuts", "Every key Amethyst listens to", Page, "about", "keys hotkeys ctrl"),
    ];

    private static IEnumerable<SearchEntry> Docs()
    {
        var root = $"https://github.com/{AppInfo.Repository}/blob/main/";
        return
        [
            new("Documentation", "Amethyst Toolkit overview", "What the app does and how to use it (GitHub)", Url, root + "README.md", "readme help"),
            new("Documentation", "Playbooks (.apbx)", "How Amethyst reads, applies and rolls back playbooks (GitHub)", Url, root + "docs/APBX_PROFILES.md", "apbx ame playbook help"),
            new("Documentation", "NVIDIA profiles", "How .nip profiles are applied and backed up (GitHub)", Url, root + "docs/NVIDIA_PROFILES.md", "nip inspector gpu help"),
            new("Documentation", "G-SYNC and VRR settings", "What each driver setting does, how it is checked and how to recover (GitHub)", Url, root + "docs/GSYNC.md", "gsync vrr lfc flicker nvidia help"),
            new("Documentation", "Network pages", "How the network pages read, change, measure and undo settings (GitHub)", Url, root + "docs/NETWORK.md", "network dns tcp adapter wifi ethernet latency help"),
            new("Documentation", "BIOS settings with SCEWIN", "Reading, backing up and changing BIOS settings (GitHub)", Url, root + "docs/SCEWIN.md", "bios nvram ami help"),
            new("Documentation", "Adding tweaks", "How tweak definition files are written (GitHub)", Url, root + "docs/ADDING_TWEAKS.md", "definitions json help"),
            new("Documentation", "Adding app modules", "Settings pages for apps such as Brave (GitHub)", Url, root + "docs/ADDING_APP_MODULES.md", "brave app help"),
        ];
    }
}
