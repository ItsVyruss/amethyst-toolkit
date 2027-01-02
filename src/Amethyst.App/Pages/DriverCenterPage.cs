using System.IO;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>The installed graphics driver, NVIDIA's compatible releases, installing one, and driver backups.</summary>
public sealed class DriverCenterPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _content = new();
    private readonly TaskPanel _task = new();
    private readonly InstallOptions _options = new();
    private readonly Button _check;
    private InstalledDriver? _installed;
    private List<GpuAdapter> _adapters = [];
    private bool _read;

    public DriverCenterPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Driver Center", $"Your graphics driver, and NVIDIA's releases for it. {DriverPlan.PreferredNvidia} is the preferred version where NVIDIA offers it.");
        actions.Children.Add(_check = Layout.Button("Check for drivers", "Primary", async (_, _) => await CheckAsync(), "Asks NVIDIA which drivers are for this graphics card and Windows version"));
        _check.Visibility = Visibility.Collapsed;
        body.Children.Add(_task);
        body.Children.Add(_content);
        Content = root;
        Loaded += async (_, _) => { if (!TaskPanel.Busy) await ReadAsync(); };
    }

    private async Task ReadAsync()
    {
        if (!_read) { _content.Children.Clear(); _content.Children.Add(Layout.Muted("Reading the graphics driver…")); }
        (_adapters, _installed) = await Task.Run(() => (GpuDetection.Adapters(), InstalledDriver.ReadNvidia()));
        _read = true;
        Render();
    }

    private void Render()
    {
        _content.Children.Clear();
        _check.Visibility = _installed != null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var a in _adapters.Where(a => a.Vendor != GpuVendor.Nvidia)) Other(a);
        if (_installed is not { } d)
        {
            if (_adapters.Count == 0) _content.Children.Add(Layout.Empty("No graphics card with its own driver was found. Windows may be using its basic display driver."));
            _content.Children.Add(Muted("This PC has no NVIDIA graphics card with a driver, so there are no NVIDIA releases to show.", 14));
            return;
        }
        var releases = DriverLookup.Releases;
        var title = Layout.Section(d.Adapter.Name, _content.Children.Count == 0 ? 0 : Layout.SectionGap);
        _content.Children.Insert(0, title);
        title.Margin = new Thickness(0, 0, 0, 10);
        _content.Children.Insert(1, Layout.Facts(
        [
            ("Installed version", d.Adapter.DisplayVersion), ("Branch", releases?.FirstOrDefault(r => r.Version == d.Adapter.VendorDriverVersion)?.Branch is { } listed ? listed + " in NVIDIA's list" + (d.Branch is { } own && own != listed ? $"; the driver calls itself {own}" : "") : d.Branch is { } b ? $"The driver calls itself {b}" : "Not reported by the driver"), ("Package type", d.PackageType ?? "Couldn't be told"),
            ("Edition", releases == null ? "Known after checking for drivers" : DriverPlan.EditionOf(d.Adapter.VendorDriverVersion, releases) ?? "Can't be told: Windows doesn't record it"),
            ("Signature", d.Signature is { } s ? s.Message : "Couldn't be checked"), ("Driver date", Date(d.Adapter)), ("Windows' version number", d.Adapter.WindowsDriverVersion), ("Hardware id", d.Adapter.DeviceId.ToUpperInvariant()),
        ], 170));

        Releases(d);
        _content.Children.Add(Layout.Section("Install options"));
        _content.Children.Add(_options.View());
        Backups();
        History();
    }

    private static string Date(GpuAdapter a) => Core.SystemInfo.DeviceInventory.ParseDate(a.DriverDate)?.ToString("yyyy-MM-dd") ?? "Not reported";

    private void Other(GpuAdapter a)
    {
        _content.Children.Add(Layout.Section(a.Name));
        _content.Children.Add(Layout.Facts([("Installed version", a.DisplayVersion), ("Driver date", Date(a)), ("Hardware id", a.DeviceId.ToUpperInvariant())], 170));
        if (a.Vendor != GpuVendor.Amd) return;
        var link = new Button { Style = (Style)FindResource("Link"), Content = "AMD drivers are installed from GPU Driver Debloat", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        link.Click += (_, _) => _main.Navigate("gpudebloat");
        _content.Children.Add(link);
    }

    // ---------- Releases ----------

    private void Releases(InstalledDriver d)
    {
        var releases = DriverLookup.Releases;
        _content.Children.Add(Layout.Section("Releases for this PC"));
        if (releases == null) { _content.Children.Add(Layout.Empty($"NVIDIA hasn't been asked yet. Check for drivers to see whether {DriverPlan.PreferredNvidia} is offered for this graphics card, and what is newest.")); return; }

        var suggested = DriverLookup.Suggested!;
        var list = new StackPanel();
        var latest = DriverLookup.Latest;
        var others = releases.Where(r => r != suggested.Release && r != latest).ToList();
        if (suggested.Release is { } s) list.Children.Add(Row(s, d, suggested.IsPreferred ? "Preferred" : "Suggested", suggested.Reason, latest == s && others.Count == 0));
        else list.Children.Add(Layout.Empty(suggested.Reason));
        if (latest != null && latest != suggested.Release) list.Children.Add(Row(latest, d, "Newest", "The newest release NVIDIA lists for this PC.", others.Count == 0));
        if (others.Count > 0)
            list.Children.Add(Layout.Expandable(new TextBlock { Text = $"{others.Count} other recent compatible version{(others.Count == 1 ? "" : "s")}", Foreground = Brushes2.Get("Text") }, null, () =>
            {
                var sp = new StackPanel();
                for (var i = 0; i < others.Count; i++) sp.Children.Add(Row(others[i], d, "", "", i == others.Count - 1));
                return sp;
            }, "Other compatible versions", last: true));
        _content.Children.Add(Layout.Panel(list));
        if (DriverLookup.PreferredProblem is { } gone) _content.Children.Add(Muted($"{DriverPlan.PreferredNvidia} is in NVIDIA's list, but its file can't be downloaded: {gone}", 8));
        if (DriverLookup.StudioProblem is { } studio) _content.Children.Add(Muted("The Studio list couldn't be read: " + studio, 8));
        _content.Children.Add(Muted($"From NVIDIA's driver service, {DriverLookup.Checked:t}. Compatible means NVIDIA lists it for this graphics card and Windows version; the package's own list is checked again before installing.", 8));
    }

    private Border Row(DriverRelease r, InstalledDriver d, string role, string why, bool last)
    {
        var step = DriverPlan.Compare(d.Adapter.VendorDriverVersion, r.Version);
        var known = DriverLookup.Server.TryGetValue(r.Url, out var server);
        var head = new StackPanel();
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap };
        line.Inlines.Add(new System.Windows.Documents.Run(r.Version) { Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
        line.Inlines.Add(new System.Windows.Documents.Run("  " + r.Edition) { Foreground = Brushes2.Get("Text") });
        if (role.Length > 0) line.Inlines.Add(new System.Windows.Documents.Run("  " + role) { Foreground = Brushes2.Accent, FontSize = 12 });
        head.Children.Add(line);
        var size = known && server.Bytes is { } b ? Maintenance.FormatBytes(b) : r.SizeText;
        head.Children.Add(new TextBlock { Text = string.Join(", ", new[] { r.Released?.ToString("yyyy-MM-dd"), size, r.Whql ? "WHQL certified" : "not WHQL certified" }.Where(x => !string.IsNullOrEmpty(x))), Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });

        var side = new StackPanel { Orientation = Orientation.Horizontal };
        side.Children.Add(Layout.Pill(DriverPlan.Describe(step, d.Adapter.VendorDriverVersion), step switch { DriverStep.Same => Tone.Ok, DriverStep.Downgrade => Tone.Warn, DriverStep.Update => Tone.Accent, _ => Tone.Neutral }));
        var gone = known && !server.Available;
        var customize = Layout.Button("Customize", "Ghost", (_, _) => { DriverFlow.ForBuilder = r; _main.Navigate("driverbuilder"); }, "Opens NVIDIA Driver Builder with this version");
        var install = Layout.Button(step == DriverStep.Same ? "Reinstall" : "Install", (step is DriverStep.Update or DriverStep.Fresh) && (role is "Preferred" or "Suggested") ? "Primary" : "Secondary", async (_, _) => await InstallAsync(r), "Downloads it from NVIDIA and checks it. You confirm before anything is installed.");
        customize.IsEnabled = install.IsEnabled = !gone;
        side.Children.Add(customize);
        side.Children.Add(install);

        return Layout.Expandable(head, side, () =>
        {
            var sp = new StackPanel();
            sp.Children.Add(Layout.Detail(
            [
                ("Why this one", why), ("Branch", r.Branch ?? ""), ("Compatibility", $"NVIDIA lists it for {d.Adapter.Name} on this Windows version"), ("Download", r.Url),
                ("Availability", known ? server.Message : "Checked when you download it"), ("Supports", string.Join(", ", r.Series)), ("Release notes", r.Notes.Length > 1500 ? r.Notes[..1500] + "…" : r.Notes),
            ]));
            var links = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            void Link(string text, string? url)
            {
                if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || !u.Host.EndsWith(".nvidia.com", StringComparison.OrdinalIgnoreCase)) return;
                var l = new Button { Style = (Style)FindResource("Link"), Content = text, Margin = new Thickness(0, 0, 18, 0), ToolTip = url };
                l.Click += (_, _) => Native.Open(u.AbsoluteUri);
                links.Children.Add(l);
            }
            Link("Release page", r.DetailsUrl);
            Link("Full release notes (PDF)", r.NotesUrl);
            sp.Children.Add(links);
            return sp;
        }, $"{r.Version} {r.Edition}", last);
    }

    private async Task CheckAsync()
    {
        if (_installed is not { } d) return;
        _check.IsEnabled = false;
        await _task.RunAsync("Checking NVIDIA's drivers for " + d.Adapter.Name, async ct =>
        {
            _task.Report("Asking NVIDIA's driver service…");
            await DriverLookup.FindAsync(d.Adapter.Name, ct);
            return $"{DriverLookup.Releases!.Count} compatible releases found.";
        });
        _check.IsEnabled = true;
        Render();
    }

    private async Task InstallAsync(DriverRelease r)
    {
        await _task.RunAsync($"Installing NVIDIA driver {r.Version}", async ct =>
        {
            var file = await DriverFlow.DownloadAsync(r, _task, ct);
            _task.Report("Checking NVIDIA's signature…");
            var signature = await Task.Run(() => Authenticode.Verify(file, Authenticode.ExpectedSigner(GpuVendor.Nvidia)), ct);
            if (!signature.Valid) { File.Delete(file); throw new InvalidDataException(signature.Message + " The download was deleted."); }
            _task.Report("Unpacking…");
            var folder = await Task.Run(() => DriverPackages.Extract(file, GpuVendor.Nvidia, r.Version, new Progress<double>(p => { if (TaskPanel.Busy) _task.Report($"Unpacking… {p * 100:0}%", p); }), ct), ct);
            var package = await Task.Run(() => NvidiaPackage.Analyse(folder), ct);
            if (package.Version != r.Version) throw new InvalidDataException($"The package holds {package.Version ?? "an unknown version"}, not {r.Version}.");
            var (compatible, message) = BuildPlan.Compatibility(package, await Task.Run(BuildHardware.Detect, ct));
            if (compatible == false) throw new InvalidDataException(message);
            return await DriverFlow.InstallAsync(_main, _task, folder, r.Version, [], _options);
        });
        await ReadAsync();
    }

    // ---------- Backups and history ----------

    private void Backups()
    {
        var add = Layout.Button("Back up now", "Secondary", async (_, _) =>
        {
            await _task.RunAsync("Backing up the display driver", async _ => await DriverFlow.RunJobAsync(_main, _task, new DriverBackupJob { Title = "Back up the NVIDIA display driver", Vendor = GpuVendor.Nvidia }, restorePoint: false));
            Render();
        }, "Copies the installed display driver out of Windows' driver store. Takes about 3 GB.");
        _content.Children.Add(Layout.Section("Driver backups", add));
        var all = DriverBackups.All();
        if (all.Count == 0) _content.Children.Add(Layout.Empty("No backups yet. One is made before each installation unless you turn that off."));
        else
        {
            var list = new StackPanel();
            for (var i = 0; i < all.Count; i++)
            {
                var b = all[i];
                var side = new StackPanel { Orientation = Orientation.Horizontal };
                side.Children.Add(Layout.Button("Delete", "Ghost", (_, _) => Delete(b)));
                side.Children.Add(Layout.Button("Roll back", "Secondary", async (_, _) => await RollBackAsync(b), "Installs this display driver again"));
                DockPanel.SetDock(side, Dock.Right);
                var row = new DockPanel { Margin = new Thickness(16, 10, 16, 10) };
                row.Children.Add(side);
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = $"{b.Version} for {b.Gpu}", Foreground = Brushes2.Get("Text.Strong"), TextWrapping = TextWrapping.Wrap });
                text.Children.Add(new TextBlock { Text = $"{b.Created:g}, {Maintenance.FormatBytes(b.Bytes)}. {b.Reason}.", Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
                row.Children.Add(text);
                list.Children.Add(Layout.Line(row, i == all.Count - 1));
            }
            _content.Children.Add(Layout.Panel(list));
        }
        _content.Children.Add(Muted("A backup holds the display driver only. PhysX, HD Audio and NVIDIA's apps are separate programs: to go back to an older version of those, install the older driver from the list above.", 8));
    }

    private async Task RollBackAsync(DriverBackup b)
    {
        var now = _installed?.Adapter.DisplayVersion ?? "the current driver";
        if (!Dialog.Confirm(_main, $"Roll back to {b.Version}?", "Windows installs the backed-up display driver over the current one. It asks for administrator permission first.", "Roll back", DialogKind.Warning,
                [$"Now: {now}. After: {b.Version}.", "The screen can go black for a moment. Close games first.", "PhysX, HD Audio and NVIDIA's apps stay as they are."], acknowledge: $"I want to replace {now} with {b.Version}")) return;
        await _task.RunAsync($"Rolling back to {b.Version}", async _ => await DriverFlow.RunJobAsync(_main, _task, new DriverRollbackJob { Title = $"Roll back to NVIDIA driver {b.Version}", BackupId = b.Id }, restorePoint: true));
        await ReadAsync();
    }

    private void Delete(DriverBackup b)
    {
        if (TaskPanel.Busy || !Dialog.Confirm(_main, $"Delete the backup of {b.Version}?", $"This frees {Maintenance.FormatBytes(b.Bytes)}. You can't roll back to it afterwards.", "Delete", DialogKind.Warning)) return;
        try { DriverBackups.Delete(b); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Dialog.Show(_main, "The backup couldn't be deleted completely", ex.Message, DialogKind.Error); }
        Render();
    }

    private void History()
    {
        var items = OperationHistory.Recent(400).Where(r => r.Area == DriverFlow.Area).Take(8).ToList();
        if (items.Count == 0) return;
        _content.Children.Add(Layout.Section("Driver history"));
        var list = new StackPanel();
        for (var i = 0; i < items.Count; i++)
        {
            var r = items[i];
            list.Children.Add(Layout.Expandable(new TextBlock { Text = $"{r.Time:g}  {r.Title}", Foreground = Brushes2.Get("Text"), TextWrapping = TextWrapping.Wrap }, Layout.Pill(r.Outcome.ToString(), r.Outcome == OperationOutcome.Success ? Tone.Ok : r.Outcome == OperationOutcome.Partial ? Tone.Warn : Tone.Bad),
                () => Layout.Detail([("Result", string.IsNullOrEmpty(r.Detail) ? "No details" : r.Detail)]), r.Title, i == items.Count - 1));
        }
        _content.Children.Add(Layout.Panel(list));
    }

    private static TextBlock Muted(string text, double top)
    {
        var t = Layout.Muted(text, 12);
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(0, top, 0, 0);
        return t;
    }
}
