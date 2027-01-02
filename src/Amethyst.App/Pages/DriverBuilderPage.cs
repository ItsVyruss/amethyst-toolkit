using System.IO;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>NVIDIA Driver Builder: pick an installer, choose its parts, and save a new package made of them.</summary>
public sealed class DriverBuilderPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _content = new(), _choice = new();
    private readonly TaskPanel _task = new();
    private readonly InstallOptions _options = new();
    private readonly NvidiaBuilder _builder = new();
    private GpuAdapter? _gpu;
    private BuildHardware _pc = new();
    private DriverSource? _source;
    private NvidiaPackage? _package;
    private BuildPlan? _plan;
    private DriverRelease? _release;
    private bool _read, _reading;

    public DriverBuilderPage(MainWindow main)
    {
        _main = main;
        var (root, body, _) = Layout.Page("NVIDIA Driver Builder", "Makes a driver package with only the parts you choose, from NVIDIA's own installer. The original isn't changed, and nothing is installed until you say so.");
        body.Children.Add(_task);
        body.Children.Add(_content);
        Content = root;
        Loaded += async (_, _) => await ReadAsync();
    }

    private async Task ReadAsync()
    {
        if (_reading) return;
        if (DriverFlow.ForBuilder is { } wanted) { _release = wanted; DriverFlow.ForBuilder = null; if (_source != null && _source.Version != wanted.Version) (_source, _package, _plan) = (null, null, null); }
        else if (_read) { if (!TaskPanel.Busy) Render(); return; }
        if (_read && TaskPanel.Busy) return;
        _reading = true;
        try
        {
            if (!_read) _content.Children.Add(Layout.Muted("Reading this PC…"));
            (_gpu, _pc) = await Task.Run(() => (GpuDetection.Adapters().FirstOrDefault(a => a.Vendor == GpuVendor.Nvidia), BuildHardware.Detect()));
            _read = true;
            // Carry on with the package that was unpacked last, unless another version was asked for.
            if (_source == null && NvidiaBuilder.Sources().FirstOrDefault(s => _release == null || s.Version == _release.Version) is { } last) await OpenAsync(last);
        }
        catch (Exception ex) { Log.Error("Driver Builder", ex); }
        finally { _reading = false; }
        Render();
    }

    private async Task OpenAsync(DriverSource source)
    {
        var package = await Task.Run(() => NvidiaPackage.Analyse(source.Folder));
        (_source, _package) = (source, package);
        _plan = BuildPlan.FromPreset(package, package.NotCustomizable == null ? BuildPreset.Gaming : BuildPreset.Full, _pc);
    }

    private void Render()
    {
        _content.Children.Clear();
        Step("1", "Driver package", 0);
        if (_package == null) Picker(); else Package(_package, _source!);
        if (_package != null)
        {
            Step("2", "Parts");
            _content.Children.Add(_choice);
            RenderChoice();
        }
        Saved();
    }

    private void Step(string number, string text, double top = Layout.SectionGap) => _content.Children.Add(Layout.Section($"{number}. {text}", top));

    // ---------- Step 1 ----------

    private void Picker()
    {
        var sp = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        var releases = DriverLookup.Releases;
        if (_gpu == null) sp.Children.Add(Text("This PC has no NVIDIA graphics card with a driver, so Amethyst can't look up a compatible release. You can still import an installer and build a package for another PC.", "Text"));
        else if (releases == null && _release == null) sp.Children.Add(Text($"Ask NVIDIA which drivers are for your {_gpu.Name}, or use an installer you already downloaded.", "Text"));
        var buttons = new WrapPanel { Margin = new Thickness(-8, 12, 0, 0) };
        if (_gpu != null && (releases != null || _release != null))
        {
            var options = (releases ?? []).ToList();
            if (_release != null && options.All(r => r.Url != _release.Url)) options.Insert(0, _release);
            _release ??= DriverLookup.Suggested?.Release ?? options.FirstOrDefault();
            var box = new ComboBox { Width = 420, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(box, "Driver version");
            foreach (var r in options)
            {
                var step = DriverPlan.Compare(_gpu.VendorDriverVersion, r.Version);
                var mark = r == DriverLookup.Suggested?.Release ? DriverLookup.Suggested.IsPreferred ? ", preferred" : ", suggested" : r == DriverLookup.Latest ? ", newest" : "";
                box.Items.Add(new ComboBoxItem { Content = $"{r.Version} {r.Edition}{mark}{(step == DriverStep.Same ? ", installed" : step == DriverStep.Downgrade ? ", older than yours" : "")}", Tag = r, IsSelected = r == _release });
            }
            var about = Text("", "Text.Muted");
            void Describe() => about.Text = _release is { } r ? string.Join(", ", new[] { r.Released?.ToString("yyyy-MM-dd"), DriverLookup.Server.TryGetValue(r.Url, out var s) && s.Bytes is { } b ? Maintenance.FormatBytes(b) : r.SizeText, "from " + new Uri(r.Url).Host }.Where(x => !string.IsNullOrEmpty(x))) : "";
            box.SelectionChanged += (_, _) => { _release = (box.SelectedItem as ComboBoxItem)?.Tag as DriverRelease; Describe(); };
            Describe();
            sp.Children.Add(box);
            sp.Children.Add(about);
            buttons.Children.Add(Layout.Button("Download and unpack", "Primary", async (_, _) => { if (_release is { } r) await PrepareAsync(r, null); }, "Downloads it from NVIDIA, checks the signature and unpacks it. Nothing in it is run."));
        }
        else if (_gpu != null) buttons.Children.Add(Layout.Button("Find official drivers", "Primary", async (_, _) => await FindAsync()));
        buttons.Children.Add(Layout.Button("Import installer…", "Secondary", async (_, _) => await ImportAsync(), "An NVIDIA driver .exe you downloaded. It is only used if NVIDIA's signature on it is valid."));
        sp.Children.Add(buttons);
        _content.Children.Add(Layout.Panel(sp));

        var unpacked = NvidiaBuilder.Sources();
        if (unpacked.Count == 0) return;
        var list = new StackPanel();
        for (var i = 0; i < unpacked.Count; i++)
        {
            var s = unpacked[i];
            var row = new DockPanel { Margin = new Thickness(16, 8, 16, 8) };
            var use = Layout.Button("Use", "Secondary", async (_, _) => await UseAsync(s));
            DockPanel.SetDock(use, Dock.Right);
            row.Children.Add(use);
            row.Children.Add(new TextBlock { Text = $"{s.Version ?? "Unknown version"}, already unpacked from {s.FileName}", Foreground = Brushes2.Get("Text"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            list.Children.Add(Layout.Line(row, i == unpacked.Count - 1));
        }
        var panel = Layout.Panel(list);
        panel.Margin = new Thickness(0, 10, 0, 0);
        _content.Children.Add(panel);
    }

    private async Task UseAsync(DriverSource s)
    {
        if (TaskPanel.Busy) return;
        try { await OpenAsync(s); }
        catch (Exception ex) { Log.Error("Opening " + s.Folder, ex); Dialog.Show(_main, "That package can't be opened", ex.Message, DialogKind.Error); }
        Render();
    }

    private async Task FindAsync()
    {
        await _task.RunAsync("Finding drivers for " + _gpu!.Name, async ct =>
        {
            _task.Report("Asking NVIDIA's driver service…");
            await DriverLookup.FindAsync(_gpu.Name, ct);
            return DriverLookup.Suggested!.Reason;
        });
        Render();
    }

    private async Task ImportAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose an NVIDIA driver installer", Filter = "NVIDIA installers (*.exe)|*.exe" };
        if (dialog.ShowDialog(_main) == true) await PrepareAsync(null, dialog.FileName);
    }

    private async Task PrepareAsync(DriverRelease? release, string? import)
    {
        await _task.RunAsync(release != null ? $"Getting NVIDIA driver {release.Version}" : "Opening " + Path.GetFileName(import), async ct =>
        {
            var file = import ?? await DriverFlow.DownloadAsync(release!, _task, ct);
            var progress = _task.Progress;
            var source = await Task.Run(() => _builder.Prepare(file, release?.Url ?? "Imported by you", progress, ct), ct);
            if (release != null && source.Version != release.Version) throw new InvalidDataException($"The package holds {source.Version ?? "an unknown version"}, not {release.Version}.");
            _task.Report("Reading its parts…");
            await OpenAsync(source);
            OperationHistory.Add(DriverFlow.Area, $"Unpacked NVIDIA driver {source.Version}", OperationOutcome.Success, source.FileName);
            return "Ready. Choose what to keep below.";
        });
        Render();
    }

    private void Package(NvidiaPackage p, DriverSource s)
    {
        var (compatible, message) = BuildPlan.Compatibility(p, _pc);
        _content.Children.Add(Layout.Facts(
        [
            ("Version", p.Version ?? "Couldn't be read"), ("Package type", p.Dch ? "DCH" : "Standard, or not stated"), ("Comes with", p.Generation),
            ("Signature", $"Valid, signed by {s.Signer}"), ("This PC", message), ("Source", s.FileName), ("SHA-256", s.Sha256),
        ], 130));
        if (compatible == false) { var n = Layout.Notice(message + " You can still build it for another PC.", Tone.Warn); n.Margin = new Thickness(0, 10, 0, 0); _content.Children.Add(n); }
        var other = new Button { Style = (Style)FindResource("Link"), Content = "Use another package", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        other.Click += (_, _) => { if (TaskPanel.Busy) return; (_source, _package, _plan) = (null, null, null); Render(); };
        _content.Children.Add(other);
    }

    // ---------- Step 2 and 3 ----------

    private static string Help(BuildPreset p) => p switch
    {
        BuildPreset.Minimal => "The display driver and what it requires, plus sound or USB-C when this PC uses them.",
        BuildPreset.Gaming => "The driver, PhysX, and sound or USB-C when this PC uses them. No companion app, recording or telemetry packages.",
        BuildPreset.Full => "Everything NVIDIA put in the package. Nothing is left out.",
        _ => "Your own choice.",
    };

    private void RenderChoice()
    {
        var (package, plan) = (_package!, _plan!);
        _choice.Children.Clear();
        var chips = new WrapPanel();
        foreach (var preset in Enum.GetValues<BuildPreset>())
        {
            var chip = new RadioButton { Style = (Style)FindResource("FilterChip"), GroupName = "builderPreset", Content = preset == BuildPreset.Custom ? "Custom" : preset + " Driver", IsChecked = plan.Preset == preset, ToolTip = Help(preset), IsEnabled = package.NotCustomizable == null || preset == BuildPreset.Full };
            chip.Click += (_, _) => { _plan = preset == BuildPreset.Custom ? BuildPlan.FromSelection(package, plan.Kept, _pc) : BuildPlan.FromPreset(package, preset, _pc); RenderChoice(); };
            chips.Children.Add(chip);
        }
        _choice.Children.Add(chips);
        _choice.Children.Add(Text(Help(plan.Preset), "Text.Muted", 2));

        var list = new StackPanel();
        for (var i = 0; i < plan.Parts.Count; i++) list.Children.Add(Part(plan.Parts[i], i == plan.Parts.Count - 1));
        var panel = Layout.Panel(list);
        panel.Margin = new Thickness(0, 12, 0, 0);
        _choice.Children.Add(panel);
        foreach (var w in plan.Warnings) { var n = Layout.Notice(w, Tone.Warn); n.Margin = new Thickness(0, 10, 0, 0); _choice.Children.Add(n); }

        _choice.Children.Add(Layout.Section("3. Build"));
        var row = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        var build = Layout.Button("Build package", "Primary", async (_, _) => await BuildAsync(), "Copies the chosen parts to a new package. Nothing is installed.");
        DockPanel.SetDock(build, Dock.Right);
        row.Children.Add(build);
        var removed = plan.Removed;
        row.Children.Add(Text(removed.Count == 0 ? $"All {plan.Parts.Count} parts are kept, {Maintenance.FormatBytes(package.Bytes)}. This package is the same as NVIDIA's."
            : $"Keeps {plan.Parts.Count - removed.Count} of {plan.Parts.Count} parts. Leaves out {string.Join(", ", removed.Select(p => p.Name))}: {Maintenance.FormatBytes(plan.RemovedBytes)} of {Maintenance.FormatBytes(package.Bytes)}.", "Text"));
        _choice.Children.Add(Layout.Panel(row));
        if (plan.Reduced) _choice.Children.Add(Text(NvidiaBuilder.SignatureNote, "Text.Muted", 8));
    }

    private Border Part(PartDecision d, bool last)
    {
        var p = d.Part;
        var box = new CheckBox { IsChecked = d.Keep, IsEnabled = p.Removable, VerticalAlignment = VerticalAlignment.Center, ToolTip = p.Locked };
        System.Windows.Automation.AutomationProperties.SetName(box, "Keep " + p.Name);
        box.Click += (_, _) =>
        {
            var before = _plan!.Kept;
            _plan = _plan.With(p.Id, box.IsChecked == true, _pc);
            // Say so when switching one part also switched others.
            var also = _plan.Kept.Except(before).Concat(before.Except(_plan.Kept)).Where(id => id != p.Id).Select(id => _package!.Part(id)!.Name).ToList();
            RenderChoice();
            if (also.Count > 0) { var n = Layout.Notice($"{string.Join(", ", also)} {(also.Count == 1 ? "was" : "were")} {(box.IsChecked == true ? "added, because " + p.Name + " needs " + (also.Count == 1 ? "it" : "them") : "left out too, because " + (also.Count == 1 ? "it needs " : "they need ") + p.Name)}."); n.Margin = new Thickness(0, 10, 0, 0); _choice.Children.Insert(2, n); }
        };
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = p.Name, Foreground = Brushes2.Get(d.Keep ? "Text.Strong" : "Text.Muted"), TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = (p.Removable ? "" : "Always kept. ") + d.Reason, Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        var side = new StackPanel { Orientation = Orientation.Horizontal };
        if (p.Bytes > 0) side.Children.Add(new TextBlock { Text = Maintenance.FormatBytes(p.Bytes), Foreground = Brushes2.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) });
        side.Children.Add(box);
        var needs = p.Needs.Select(n => $"{_package!.Part(n.Key)?.Name ?? n.Key} ({n.Value})").ToList();
        var neededBy = _package!.Parts.Where(o => o.Needs.ContainsKey(p.Id)).Select(o => o.Name).ToList();
        return Layout.Expandable(text, side, () => Layout.Detail(
        [
            ("What it is", p.Description), ("Without it", p.Removable ? p.Consequence : ""), ("Always kept", p.Locked ?? ""), ("Needs", needs.Count > 0 ? string.Join("\n", needs) : "No other part of this package"), ("Needed by", string.Join(", ", neededBy)),
            ("Version", p.Version ?? ""), ("Folders", string.Join(", ", p.Folders)), ("Installer names", string.Join(", ", p.Packages)), ("Files", p.Files.ToString("N0")),
        ]), p.Name, last);
    }

    private async Task BuildAsync()
    {
        var (source, plan) = (_source!, _plan!);
        await _task.RunAsync($"Building {plan.Package.Version} ({(plan.Preset == BuildPreset.Custom ? "Custom" : plan.Preset + " Driver")})", async ct =>
        {
            var progress = _task.Progress;
            var build = await Task.Run(() => _builder.Build(source, plan, AppInfo.Version, progress, ct), ct);
            OperationHistory.Add(DriverFlow.Area, $"Built {build.Id}", OperationOutcome.Success, build.Reduced ? "Left out: " + string.Join(", ", build.Parts.Where(p => !p.Kept).Select(p => p.Name)) : "Nothing was left out");
            return $"Saved to {build.Folder}. It is listed under Saved packages.";
        });
        Render();
    }

    // ---------- Saved packages ----------

    private void Saved()
    {
        var builds = NvidiaBuilder.Builds();
        if (builds.Count > 0)
        {
            _content.Children.Add(Layout.Section("Saved packages"));
            var list = new StackPanel();
            for (var i = 0; i < builds.Count; i++) list.Children.Add(Build(builds[i], i == builds.Count - 1));
            _content.Children.Add(Layout.Panel(list));
            _content.Children.Add(Layout.Section("Install options"));
            _content.Children.Add(_options.View());
        }
        var temporary = NvidiaBuilder.TemporaryBytes();
        if (temporary == 0) return;
        var clean = Layout.Button("Delete unpacked files", "Ghost", async (_, _) => await CleanAsync(), "Saved packages and downloaded installers stay.");
        var n = Layout.Notice($"Unpacked driver files take {Maintenance.FormatBytes(temporary)}. They are only needed while you build or install.", Tone.Neutral, clean);
        n.Margin = new Thickness(0, Layout.SectionGap, 0, 0);
        _content.Children.Add(n);
    }

    private Border Build(BuildManifest b, bool last)
    {
        var left = b.Parts.Where(p => !p.Kept).ToList();
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = $"{b.Version} {(b.Preset == BuildPreset.Custom ? "Custom" : b.Preset + " Driver")}", Foreground = Brushes2.Get("Text.Strong") });
        text.Children.Add(new TextBlock { Text = $"{b.Created:g}, {Maintenance.FormatBytes(b.Bytes)}. {(b.Reduced ? $"{left.Count} part{(left.Count == 1 ? "" : "s")} left out" : "Nothing left out")}.", Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        var side = new StackPanel { Orientation = Orientation.Horizontal };
        side.Children.Add(Layout.Button("Open folder", "Ghost", (_, _) => Native.OpenFolder(b.Folder)));
        var install = Layout.Button("Install…", "Secondary", async (_, _) => await InstallAsync(b), "Checks the package, then asks before it starts NVIDIA's installer");
        install.IsEnabled = _gpu != null;
        side.Children.Add(install);
        return Layout.Expandable(text, side, () =>
        {
            var sp = new StackPanel();
            sp.Children.Add(Layout.Detail(
            [
                ("Kept", string.Join(", ", b.Parts.Where(p => p.Kept).Select(p => p.Name))), ("Left out", left.Count == 0 ? "Nothing" : string.Join("\n", left.Select(p => $"{p.Name}: {p.Reason}"))), ("Edited", b.Edits.Count == 0 ? "No file" : string.Join("\n", b.Edits)),
                ("Made from", b.SourceFile), ("Source SHA-256", b.SourceSha256), ("Downloaded from", b.SourceOrigin), ("Files", $"{b.Files.Count:N0}, each with its SHA-256 in {NvidiaBuilder.ManifestName}"), ("Warnings", string.Join("\n", b.Warnings)),
            ]));
            var links = new WrapPanel { Margin = new Thickness(-8, 10, 0, 0) };
            links.Children.Add(Layout.Button("Check again", "Ghost", async (_, _) => await VerifyAsync(b), "Compares every file with the manifest and checks the signatures"));
            links.Children.Add(Layout.Button("Save as ZIP…", "Ghost", async (_, _) => await ExportAsync(b)));
            links.Children.Add(Layout.Button("Delete", "Ghost", (_, _) => Delete(b)));
            sp.Children.Add(links);
            return sp;
        }, b.Id, last);
    }

    private async Task InstallAsync(BuildManifest b)
    {
        await _task.RunAsync($"Installing {b.Version} from a saved package", async ct =>
        {
            _task.Report("Checking that it fits this PC…");
            var package = await Task.Run(() => NvidiaPackage.Analyse(b.Folder), ct);
            if (BuildPlan.Compatibility(package, _pc) is { Compatible: false } c) throw new InvalidDataException(c.Message);
            return await DriverFlow.InstallAsync(_main, _task, b.Folder, b.Version ?? throw new InvalidDataException("The package's version isn't known."), b.Parts.Where(p => !p.Kept).Select(p => p.Name).ToList(), _options);
        });
        _gpu = await Task.Run(() => GpuDetection.Adapters().FirstOrDefault(a => a.Vendor == GpuVendor.Nvidia));
        Render();
    }

    private Task VerifyAsync(BuildManifest b) => _task.RunAsync("Checking " + b.Id, async ct =>
    {
        var progress = _task.Progress;
        var problems = await Task.Run(() => _builder.Verify(b.Folder, progress, ct), ct);
        foreach (var p in problems.Take(10)) _task.Result(new TweakResult("", "Package", false, p));
        return problems.Count == 0 ? $"All {b.Files.Count:N0} files match the manifest, and the signatures are valid." : $"{problems.Count} problem{(problems.Count == 1 ? "" : "s")} found. Don't install this package; build it again.";
    });

    private async Task ExportAsync(BuildManifest b)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Save package", FileName = $"nvidia-{b.Id}.zip", Filter = "ZIP archives (*.zip)|*.zip" };
        if (dialog.ShowDialog(_main) != true) return;
        await _task.RunAsync("Saving " + Path.GetFileName(dialog.FileName), async ct =>
        {
            var progress = _task.Progress;
            await Task.Run(() => NvidiaBuilder.ExportZip(b, dialog.FileName, progress, ct), ct);
            return $"Saved to {dialog.FileName}. NVIDIA's license doesn't let you hand its driver on, so keep it for your own PCs.";
        });
    }

    private void Delete(BuildManifest b)
    {
        if (TaskPanel.Busy || !Dialog.Confirm(_main, "Delete this package?", $"{b.Id}, {Maintenance.FormatBytes(b.Bytes)}. The installed driver isn't affected.", "Delete", DialogKind.Warning)) return;
        try { NvidiaBuilder.Delete(b); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Dialog.Show(_main, "It couldn't be deleted completely", ex.Message, DialogKind.Error); }
        Render();
    }

    private async Task CleanAsync()
    {
        await _task.RunAsync("Deleting unpacked files", async _ =>
        {
            _task.NoCancel();
            var freed = await Task.Run(NvidiaBuilder.CleanTemporary);
            (_source, _package, _plan) = (null, null, null);
            return $"Freed {Maintenance.FormatBytes(freed)}.";
        });
        Render();
    }

    private static TextBlock Text(string text, string brush, double top = 0) => new() { Text = text, Foreground = Brushes2.Get(brush), FontSize = brush == "Text" ? 13 : 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, top, 0, 0) };
}
