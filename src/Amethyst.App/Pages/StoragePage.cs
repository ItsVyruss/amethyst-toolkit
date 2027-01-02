using System.IO;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>
/// Free space, and what temporary files and caches take up. This page only measures. Clearing is done by the
/// cleanup actions it links to, which say what they remove and ask first.
/// </summary>
public sealed class StoragePage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _drives = new(), _notes = new();
    private readonly Dictionary<string, TextBlock> _sizes = [];
    private CancellationTokenSource? _cts;

    public StoragePage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Storage Use", "Free space, and what temporary files and caches take up. Nothing on this page deletes anything by itself.");
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(), "Measure again", "\uE72C"));
        actions.Children.Add(Layout.Button("Open Windows Storage", "Secondary", (_, _) => _main.OpenTool(ToolCatalog.Find("tool:storage-settings")!), "What each kind of file takes up, in Windows Settings"));
        Content = root;
        body.Children.Add(_notes);
        body.Children.Add(Layout.Section("Drives", 0));
        body.Children.Add(_drives);
        body.Children.Add(Layout.Section("Temporary files and caches"));
        var rows = new StackPanel();
        for (var i = 0; i < StorageUse.Places.Count; i++) rows.Children.Add(PlaceRow(StorageUse.Places[i], i == StorageUse.Places.Count - 1));
        body.Children.Add(Layout.Panel(rows));
        var loaded = false;
        Loaded += async (_, _) => { if (!loaded) { loaded = true; await LoadAsync(); } };
        Unloaded += (_, _) => _cts?.Cancel();
    }

    private Border PlaceRow(StoragePlace p, bool last)
    {
        var text = new TextBlock { Text = p.Title, Foreground = Brushes2.Get("Text.Strong") };
        var side = new StackPanel { Orientation = Orientation.Horizontal };
        var size = _sizes[p.Id] = new TextBlock { FontSize = 12.5, Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, MinWidth = 90 };
        side.Children.Add(size);
        // Every row gets the same width here, so the sizes line up.
        var slot = new Grid { Width = 108 };
        if (p.ActionId is { } id && LibraryCatalog.Find(id) is { } action)
            slot.Children.Add(Layout.Button(action.Tool != null ? "Open tool" : "Clean up…", "Ghost", (_, _) => _main.OpenItem(id), action.Tool != null ? $"Opens {action.Name}" : $"Shows \"{action.Name}\". Nothing is deleted until you run it there."));
        side.Children.Add(slot);
        return Layout.Expandable(text, side, () => Layout.Detail([("What it is", p.About), ("Where", string.Join("\n", p.Paths().Where(x => Directory.Exists(x) || File.Exists(x))))]), p.Title, last);
    }

    private async Task LoadAsync()
    {
        _cts?.Cancel();
        var ct = (_cts = new CancellationTokenSource()).Token;
        _notes.Children.Clear();
        foreach (var t in _sizes.Values) { t.Text = "Measuring…"; t.Foreground = Brushes2.Muted; t.ToolTip = null; }
        ShowDrives();
        var worth = new List<(StoragePlace Place, StorageSize Size)>();
        foreach (var p in StorageUse.Places)
        {
            StorageSize s;
            try { s = await Task.Run(() => StorageUse.Measure(p, ct), ct); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Warn($"Measuring {p.Id}: {ex.Message}"); s = new(0, 0, false); }
            if (ct.IsCancellationRequested) return;
            var t = _sizes[p.Id];
            t.Text = s.Bytes == 0 ? s.Complete ? "Empty" : "Needs administrator" : (s.Complete ? "" : "At least ") + Maintenance.FormatBytes(s.Bytes);
            t.ToolTip = s.Complete ? $"{s.Files:N0} files" : "Some of it can only be opened by an administrator, so it isn't counted.";
            if (!StorageUse.Recommended(p, s)) continue;
            t.Foreground = Brushes2.Accent;
            worth.Add((p, s));
        }
        if (worth.Count == 0) return;
        var note = Layout.Notice($"About {Maintenance.FormatBytes(worth.Sum(w => w.Size.Bytes))} can be freed: {string.Join(", ", worth.Select(w => $"{w.Place.Title.ToLowerInvariant()} ({Maintenance.FormatBytes(w.Size.Bytes)})"))}. Use Clean up beside each one; it says what it removes and asks first.");
        note.Margin = new Thickness(0, 0, 0, 16);
        _notes.Children.Add(note);
    }

    private void ShowDrives()
    {
        _drives.Children.Clear();
        var rows = new StackPanel();
        List<DriveInfo> drives;
        try { drives = DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady).ToList(); }
        catch (IOException ex) { _drives.Children.Add(Layout.Notice("The drives couldn't be read. " + ex.Message, Tone.Warn)); return; }
        var system = Path.GetPathRoot(Environment.SystemDirectory)!;
        for (var i = 0; i < drives.Count; i++)
        {
            long free, total;
            string label;
            try { (free, total, label) = (drives[i].AvailableFreeSpace, drives[i].TotalSize, drives[i].VolumeLabel); }
            catch (IOException) { continue; } // unplugged meanwhile
            var isSystem = drives[i].Name.Equals(system, StringComparison.OrdinalIgnoreCase);
            var warning = StorageUse.SpaceWarning(free, total, isSystem);
            var sp = new StackPanel { Margin = new Thickness(16, 11, 16, 12) };
            var head = new DockPanel();
            var amount = new TextBlock { Text = $"{Maintenance.FormatBytes(free)} free of {Maintenance.FormatBytes(total)}", FontSize = 12.5, Foreground = warning != null ? Brushes2.Warn : Brushes2.Get("Text") };
            DockPanel.SetDock(amount, Dock.Right);
            head.Children.Add(amount);
            head.Children.Add(new TextBlock { Text = $"{drives[i].Name[..2]}  {label}{(isSystem ? "  (Windows)" : "")}", Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(head);
            var bar = new ProgressBar { Height = 6, Maximum = 1, Value = total > 0 ? 1 - (double)free / total : 0, Margin = new Thickness(0, 8, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(bar, $"{drives[i].Name[..2]} space used");
            sp.Children.Add(bar);
            if (warning != null) sp.Children.Add(new TextBlock { Text = warning, Foreground = Brushes2.Warn, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) });
            rows.Children.Add(Layout.Line(sp, i == drives.Count - 1));
        }
        _drives.Children.Add(Layout.Panel(rows));
    }
}

/// <summary>What each disk reports about itself: health, wear and temperature. Only reads.</summary>
public sealed class DiskHealthPage : UserControl
{
    private readonly StackPanel _disks = new();
    private bool _read;

    public DiskHealthPage()
    {
        var (root, body, actions) = Layout.Page("Storage Health", "What each disk reports about its own health, wear and temperature. Nothing here changes a disk.");
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(), "Ask the disks again", "\uE72C"));
        actions.Children.Add(Layout.Button("Optimize Drives", "Secondary", (_, _) => Native.Open(ToolCatalog.Find("tool:optimize-drives")!), "TRIM and defragmentation, in Windows' own tool"));
        Content = root;
        body.Children.Add(_disks);
        Loaded += async (_, _) => { if (!_read) await LoadAsync(); };
    }

    private async Task LoadAsync()
    {
        _disks.Children.Clear();
        _disks.Children.Add(Layout.Empty("Asking the disks…", "\uE895"));
        try { ShowDisks(await Task.Run(StorageDevices.List)); }
        catch (Exception ex) { Log.Error("Disk health", ex); _disks.Children.Clear(); _disks.Children.Add(Components.Failed("The disks couldn't be read.", ex, LoadAsync)); }
    }

    private void ShowDisks(List<StorageDevice> disks)
    {
        _disks.Children.Clear();
        if (disks.Count == 0) { _disks.Children.Add(Layout.Empty("Windows didn't list any disk.", "\uEDA2")); return; }
        _read = true;
        var rows = new StackPanel();
        for (var i = 0; i < disks.Count; i++)
        {
            var d = disks[i];
            var text = Components.TwoLines(d.Model, string.Join(", ", new[] { d.Kind, Maintenance.FormatBytes(d.Bytes), d.Letters, d.Nvme?.TemperatureC is { } c ? $"{c} °C" : "", d.Nvme is { } n ? $"{n.WearPercent}% of rated life used" : "" }.Where(x => x.Length > 0)));
            var pill = d.Health switch
            {
                DiskHealth.Good => Layout.Pill("Good", Tone.Ok, d.HealthDetail), DiskHealth.Warning => Layout.Pill("Check it", Tone.Warn, d.HealthDetail),
                DiskHealth.Failing => Layout.Pill("Failing", Tone.Bad, d.HealthDetail), _ => Layout.Pill("Not reported", Tone.Neutral, d.HealthDetail),
            };
            rows.Children.Add(Layout.Expandable(text, pill, () => Layout.Detail(
            [
                ("Health", d.HealthDetail), ("Connection", d.Bus),
                ("Written so far", d.Nvme is { } w ? Maintenance.FormatBytes(w.BytesWritten) : ""),
                ("Powered on", d.Nvme is { } h ? $"{h.PowerOnHours:N0} hours" : ""),
                ("Spare capacity", d.Nvme is { } s ? $"{s.SparePercent}% left; the drive warns below {s.SpareThreshold}%" : ""),
                ("Data errors", d.Nvme is { } e ? e.MediaErrors.ToString("N0") : ""),
            ]), d.Model, i == disks.Count - 1));
        }
        _disks.Children.Add(Layout.Panel(rows));
        var note = Layout.Muted("Health is what the disk itself reports. A disk can fail without warning, so keep backups of what matters.", 12);
        note.Margin = new Thickness(0, 10, 0, 0);
        _disks.Children.Add(note);
    }
}
