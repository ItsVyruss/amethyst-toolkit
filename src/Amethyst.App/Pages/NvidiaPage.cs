using System.IO;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Nvidia;
using Microsoft.Win32;

namespace Amethyst.App.Pages;

/// <summary>
/// Bundled and imported NVIDIA Profile Inspector (.nip) files. Profiles are applied directly through the
/// driver's settings API, verified by reading them back, and can be rolled back from the backups list.
/// </summary>
public sealed class NvidiaPage : UserControl
{
    private readonly MainWindow _main;
    private readonly ListBox _library = new();
    private readonly StackPanel _detail = new();
    private readonly StackPanel _backups = new();
    private readonly TextBlock _driver = new() { FontSize = 12 };
    private List<NipProfile> _profiles = [];
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);

    public NvidiaPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("NVIDIA Profiles",
            "Apply NVIDIA Profile Inspector (.nip) profiles to your driver. The bundled collection ships with each Amethyst release; you can also import your own. Drag .nip files anywhere onto this window.");
        actions.Children.Add(Layout.Button("Import .nip", "Secondary", (_, _) => PickAndImport()));
        Content = root;
        AllowDrop = true;
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) { ImportFiles(f); e.Handled = true; } };

        body.Children.Add(_driver);
        var grid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        _library.Style = (Style)FindResource("SelectList");
        _library.SelectionChanged += (_, _) => ShowDetail();
        grid.Children.Add(Layout.Panel(_library, new Thickness(4)));
        var right = Layout.Panel(_detail);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        body.Children.Add(grid);
        body.Children.Add(Layout.Section("Applied profiles and backups", 22));
        body.Children.Add(Layout.Panel(_backups));
        Loaded += (_, _) => { LoadDriver(); LoadLibrary(_select); LoadBackups(); };
    }

    private string? _select;

    /// <summary>Selects a profile in the library (from search). Works before or after the page has loaded.</summary>
    public void Select(string id)
    {
        _select = id;
        if (IsLoaded) LoadLibrary(id);
    }

    private void LoadDriver()
    {
        if (NvidiaDriver.IsAvailable(out var reason))
        {
            _driver.Text = $"NVIDIA driver {NvidiaDriver.Version} detected. Applying profiles needs administrator rights.";
            _driver.Foreground = Brushes2.Muted;
        }
        else
        {
            _driver.Text = reason + " You can still browse, import, compare and export profiles.";
            _driver.Foreground = Brushes2.Warn;
        }
    }

    private void LoadLibrary(string? selectId = null)
    {
        var manifest = NvidiaLibrary.BundledManifest();
        var items = new List<object>();
        items.Add(Header($"BUNDLED  ·  COLLECTION {manifest.Version}"));
        var bundled = NvidiaLibrary.Bundled();
        if (bundled.Count == 0) items.Add(Header("No profiles in this release", muted: true));
        items.AddRange(bundled.Select(Item));
        items.Add(Header("IMPORTED"));
        var imported = NvidiaLibrary.Imported();
        if (imported.Count == 0) items.Add(Header("Nothing imported yet", muted: true));
        items.AddRange(imported.Select(Item));
        _library.ItemsSource = items;
        var selectable = items.OfType<ListBoxItem>().Where(i => i.Tag is NipLibraryItem).ToList();
        var select = selectable.FirstOrDefault(i => ((NipLibraryItem)i.Tag).Id == selectId) ?? selectable.FirstOrDefault();
        _library.SelectedItem = select;
        if (select == null) ShowDetail();
    }

    private static ListBoxItem Header(string text, bool muted = false) => new()
    {
        Content = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["Eyebrow"], FontSize = muted ? 11.5 : 10.5, FontFamily = muted ? (System.Windows.Media.FontFamily)Application.Current.Resources["Font.Ui"] : (System.Windows.Media.FontFamily)Application.Current.Resources["Font.Mono"] },
        IsEnabled = false, Margin = new Thickness(0, 6, 0, 0),
    };

    private static ListBoxItem Item(NipLibraryItem i)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = i.Title, Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis });
        sp.Children.Add(new TextBlock { Text = i.Bundled ? i.FileName : $"Imported {i.Imported:d}", Foreground = Brushes2.Muted, FontSize = 11.5 });
        var li = new ListBoxItem { Content = sp, Tag = i };
        System.Windows.Automation.AutomationProperties.SetName(li, i.Title);
        return li;
    }

    private NipLibraryItem? Current => (_library.SelectedItem as ListBoxItem)?.Tag as NipLibraryItem;

    private void ShowDetail()
    {
        _detail.Children.Clear();
        var item = Current;
        if (item == null)
        {
            _detail.Children.Add(new TextBlock { Text = "Select a profile file, or import one.", Style = (Style)FindResource("Muted"), Margin = new Thickness(16) });
            return;
        }
        try { _profiles = NipFile.Load(item.Path); }
        catch (Exception ex)
        {
            _detail.Children.Add(new TextBlock { Text = "This file can't be read: " + ex.Message, Foreground = Brushes2.Bad, Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap });
            return;
        }
        _selected.Clear();
        foreach (var p in _profiles) _selected.Add(p.Name);

        var head = new StackPanel { Margin = new Thickness(16, 14, 16, 10) };
        head.Children.Add(new TextBlock { Text = item.Title, Style = (Style)FindResource("SectionTitle") });
        if (!string.IsNullOrWhiteSpace(item.Description)) head.Children.Add(Layout.Muted(item.Description));
        head.Children.Add(new TextBlock { Text = $"{item.FileName}  ·  SHA-256 {item.Sha256[..16]}…", Style = (Style)FindResource("Mono"), Foreground = Brushes2.Muted, FontSize = 11, Margin = new Thickness(0, 6, 0, 0) });
        var buttons = new WrapPanel { Margin = new Thickness(-8, 12, 0, 0) };
        buttons.Children.Add(Layout.Button("Apply selected profiles", "Primary", async (_, _) => await ApplyAsync(item)));
        buttons.Children.Add(Layout.Button("Export…", "Secondary", (_, _) => Export(item)));
        buttons.Children.Add(Layout.Button("Compare with…", "Secondary", (_, _) => Compare(item)));
        buttons.Children.Add(Layout.Button("Export current driver values…", "Ghost", (_, _) => ExportFromDriver(), "Saves what your driver currently has for these profiles, e.g. as a personal backup."));
        if (!item.Bundled) buttons.Children.Add(Layout.Button("Remove", "Danger", (_, _) => Remove(item)));
        head.Children.Add(buttons);
        _detail.Children.Add(head);

        if (item.Bundled && NvidiaLibrary.PreviousBundledVersion() is { } prev && File.Exists(NvidiaLibrary.BundledPathForVersion(prev, item.FileName)))
        {
            var diff = NipDiff.Compare(NipFile.Load(NvidiaLibrary.BundledPathForVersion(prev, item.FileName)), _profiles);
            if (diff.Count > 0)
            {
                var b = new Button { Content = $"{diff.Count} change(s) since collection {prev}. Show", Style = (Style)FindResource("Link"), Margin = new Thickness(16, 0, 16, 10), HorizontalAlignment = HorizontalAlignment.Left };
                b.Click += (_, _) => ShowDiff($"Changes since collection {prev}", diff);
                _detail.Children.Add(b);
            }
        }

        foreach (var p in _profiles)
        {
            var border = new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 10, 16, 10) };
            var sp = new StackPanel();
            var cb = new CheckBox { IsChecked = true, Content = new TextBlock { Text = p.Name, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold } };
            var name = p.Name;
            cb.Click += (_, _) => { if (cb.IsChecked == true) _selected.Add(name); else _selected.Remove(name); };
            sp.Children.Add(cb);
            sp.Children.Add(new TextBlock
            {
                Text = (p.IsBaseProfile ? "Global: changes the driver's settings for every game and program that has no setting of its own."
                    : p.Executables.Count > 0 ? "Only these programs: " + string.Join(", ", p.Executables) + "." : "Only the programs NVIDIA lists in this profile.")
                    + $" {p.Settings.Count} setting{(p.Settings.Count == 1 ? "" : "s")}."
                    + (p.Settings.Count(s => string.IsNullOrWhiteSpace(s.Name)) is > 0 and var unnamed ? $" {unnamed} {(unnamed == 1 ? "has" : "have")} no public name, so what {(unnamed == 1 ? "it does" : "they do")} isn't documented." : ""),
                Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(24, 2, 0, 0), TextWrapping = TextWrapping.Wrap,
            });
            var toggle = new System.Windows.Controls.Primitives.ToggleButton { Style = (Style)FindResource("DetailsToggle"), Content = "Settings", Margin = new Thickness(24, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            var table = SettingsTable(p);
            table.Visibility = Visibility.Collapsed;
            toggle.Click += (_, _) => table.Visibility = toggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            sp.Children.Add(toggle);
            sp.Children.Add(table);
            border.Child = sp;
            _detail.Children.Add(border);
        }
    }

    private static Border SettingsTable(NipProfile p)
    {
        var grid = new Grid { Margin = new Thickness(8, 6, 8, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var row = 0;
        foreach (var s in p.Settings)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            void Cell(string text, int col, bool mono = false)
            {
                var t = new TextBlock { Text = text, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 8, 2), Foreground = col == 0 ? Brushes2.Get("Text") : Brushes2.Get("Text.Soft") };
                if (mono) t.FontFamily = (System.Windows.Media.FontFamily)Application.Current.Resources["Font.Mono"];
                Grid.SetRow(t, row); Grid.SetColumn(t, col); grid.Children.Add(t);
            }
            Cell(string.IsNullOrWhiteSpace(s.Name) ? "No public name" : s.Name.Trim(), 0);
            Cell($"0x{s.Id:X8}", 1, true);
            Cell(s.DisplayValue, 2, true);
            row++;
        }
        return new Border { Background = Brushes2.Get("Bg.Input"), CornerRadius = new CornerRadius(4), Margin = new Thickness(24, 6, 0, 0), Child = grid };
    }

    public void ImportFiles(IEnumerable<string> files)
    {
        var list = files.ToList();
        var problems = list.Where(f => !f.EndsWith(".nip", StringComparison.OrdinalIgnoreCase))
            .Select(f => $"Skipped: {Path.GetFileName(f)}. Only .nip files can be imported here.").ToList();
        var notes = new List<string>();
        string? last = null;
        foreach (var f in list.Where(f => f.EndsWith(".nip", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var item = NvidiaLibrary.Import(f, out var already);
                last = item.Id;
                if (already) notes.Add($"{Path.GetFileName(f)} is already in the library as \"{item.Title}\".");
            }
            catch (Exception ex) { problems.Add($"Failed: {Path.GetFileName(f)}. {ex.Message}"); }
        }
        LoadLibrary(last);
        if (problems.Count > 0) Dialog.Show(_main, "Some files were not imported", "Only valid NVIDIA Profile Inspector files can be imported. Nothing was applied.", DialogKind.Warning, problems.Concat(notes).ToList());
        else if (notes.Count > 0) Dialog.Show(_main, "Already imported", "Nothing new was added and nothing was applied.", DialogKind.Info, notes);
    }

    private void PickAndImport()
    {
        var dlg = new OpenFileDialog { Filter = "NVIDIA Profile Inspector profiles (*.nip)|*.nip", Multiselect = true, Title = "Import .nip profiles" };
        if (dlg.ShowDialog(_main) == true) ImportFiles(dlg.FileNames);
    }

    private async Task ApplyAsync(NipLibraryItem item)
    {
        var chosen = _profiles.Where(p => _selected.Contains(p.Name)).ToList();
        if (chosen.Count == 0) { Dialog.Show(_main, "Nothing selected", "Tick at least one profile to apply."); return; }
        if (!NvidiaDriver.IsAvailable(out var reason)) { Dialog.Show(_main, "No NVIDIA driver", reason, DialogKind.Error); return; }
        var notes = chosen.Select(p => $"{p.Name}: {p.Settings.Count} setting(s){(p.Executables.Count > 0 ? $", {p.Executables.Count} program(s)" : "")}").ToList();
        if (chosen.Any(p => p.IsBaseProfile)) notes.Insert(0, "The Base Profile is global: it changes defaults for every game without its own setting.");
        notes.Add("Only the listed settings are changed. Current values are backed up so you can roll back below.");
        if (!Dialog.Confirm(_main, $"Apply {chosen.Count} profile(s) from {item.Title}?", "Windows will ask for administrator permission.", "Apply", DialogKind.Question, notes)) return;

        var job = new NvidiaApplyJob { Title = "NVIDIA: " + item.Title, NipPath = item.Path, ProfileNames = chosen.Select(p => p.Name).ToList(), SourceLabel = item.Title };
        var result = await Jobs.RunAsync(_main, job, needsAdmin: true, wantsRestorePoint: false);
        if (result == null) return;
        Jobs.ShowResults(_main, "NVIDIA profiles", result, result.AllSucceeded ? "Restart running games for the new settings to take effect." : null);
        LoadBackups();
    }

    private void Export(NipLibraryItem item)
    {
        var dlg = new SaveFileDialog { Filter = "NVIDIA Profile Inspector profile (*.nip)|*.nip", FileName = Path.GetFileName(item.FileName) };
        if (dlg.ShowDialog(_main) != true) return;
        try
        {
            var chosen = _profiles.Where(p => _selected.Contains(p.Name)).ToList();
            if (chosen.Count == _profiles.Count) NvidiaLibrary.Export(item, dlg.FileName);
            else NipFile.Save(dlg.FileName, chosen);
            OperationHistory.Add("NVIDIA", $"Exported {Path.GetFileName(dlg.FileName)}", OperationOutcome.Success);
        }
        catch (Exception ex) { Dialog.Show(_main, "Export failed", ex.Message, DialogKind.Error); }
    }

    private void ExportFromDriver()
    {
        var names = _profiles.Where(p => _selected.Contains(p.Name)).Select(p => p.Name).ToList();
        var dlg = new SaveFileDialog { Filter = "NVIDIA Profile Inspector profile (*.nip)|*.nip", FileName = $"driver-values-{DateTime.Now:yyyyMMdd}.nip" };
        if (dlg.ShowDialog(_main) != true) return;
        try
        {
            var current = NvidiaApplier.ReadFromDriver(names);
            NipFile.Save(dlg.FileName, current);
            var missing = names.Except(current.Select(c => c.Name), StringComparer.OrdinalIgnoreCase).ToList();
            Dialog.Show(_main, "Exported", $"Saved {current.Count} profile(s) with their current user-set values.", DialogKind.Success,
                missing.Select(m => $"{m}: not present in the driver"));
        }
        catch (Exception ex) { Dialog.Show(_main, "Export failed", ex.Message, DialogKind.Error); }
    }

    private void Compare(NipLibraryItem item)
    {
        var dlg = new OpenFileDialog { Filter = "NVIDIA Profile Inspector profiles (*.nip)|*.nip", Title = "Compare with another .nip" };
        if (dlg.ShowDialog(_main) != true) return;
        try { ShowDiff($"{item.Title} vs {Path.GetFileName(dlg.FileName)}", NipDiff.Compare(_profiles, NipFile.Load(dlg.FileName))); }
        catch (Exception ex) { Dialog.Show(_main, "Can't compare", ex.Message, DialogKind.Error); }
    }

    private void ShowDiff(string title, List<NipDifference> diff)
    {
        if (diff.Count == 0) { Dialog.Show(_main, title, "The files are identical."); return; }
        Dialog.Show(_main, title, $"{diff.Count} difference(s).", DialogKind.Info, diff.Select(d => d.Kind switch
        {
            DiffKind.Added => $"+ {d.Profile}: {d.What} {(d.What == "Profile" ? "" : "= " + d.After)}",
            DiffKind.Removed => $"- {d.Profile}: {d.What} {(d.What == "Profile" ? "" : "(was " + d.Before + ")")}",
            _ => $"~ {d.Profile}: {d.What}: {d.Before} → {d.After}",
        }));
    }

    private void Remove(NipLibraryItem item)
    {
        if (!Dialog.Confirm(_main, $"Remove {item.Title}?", "This removes the file from Amethyst's library. Settings already applied to the driver stay as they are.", "Remove", DialogKind.Warning)) return;
        NvidiaLibrary.RemoveImported(item);
        LoadLibrary();
    }

    private void LoadBackups()
    {
        _backups.Children.Clear();
        var list = NvidiaApplier.ListBackups().Take(15).ToList();
        if (list.Count == 0) { _backups.Children.Add(new TextBlock { Text = "No profiles have been applied yet.", Style = (Style)FindResource("Muted"), Margin = new Thickness(16, 12, 16, 12) }); return; }
        for (var i = 0; i < list.Count; i++)
        {
            var b = list[i];
            var g = new Grid { Margin = new Thickness(16, 9, 16, 9) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = $"{b.Source}: {string.Join(", ", b.Profiles.Select(p => p.Name))}", Foreground = Brushes2.Get("Text"), TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock { Text = b.Created.ToString("g") + (b.RolledBack ? "  ·  rolled back" : ""), Foreground = Brushes2.Muted, FontSize = 11.5 });
            g.Children.Add(info);
            if (!b.RolledBack)
            {
                var btn = Layout.Button("Roll back", "Danger", async (_, _) =>
                {
                    if (!Dialog.Confirm(_main, "Roll back these NVIDIA settings?", "Settings are returned to the values they had before this apply. Profiles Amethyst created are removed.", "Roll back")) return;
                    var result = await Jobs.RunAsync(_main, new NvidiaRollbackJob { Title = "NVIDIA rollback", BackupId = b.Id }, needsAdmin: true, wantsRestorePoint: false);
                    if (result != null) Jobs.ShowResults(_main, "NVIDIA rollback", result);
                    LoadBackups();
                });
                Grid.SetColumn(btn, 1);
                g.Children.Add(btn);
            }
            _backups.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, i == list.Count - 1 ? 0 : 1), Child = g });
        }
    }
}
