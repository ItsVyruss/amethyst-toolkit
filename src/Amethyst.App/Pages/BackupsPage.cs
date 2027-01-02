using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;
using Amethyst.Core.Services;
using Amethyst.Core.Tweaks;
using Microsoft.Win32;

namespace Amethyst.App.Pages;

/// <summary>The original values Amethyst saved before each change, and rolling them back one at a time or together.</summary>
public sealed class BackupsPage : UserControl
{
    private const string FileFilter = "Amethyst backup (*.json)|*.json";

    private readonly MainWindow _main;
    private readonly StackPanel _body;
    private readonly Button _rollback;
    private readonly HashSet<string> _selected = [];
    private Dictionary<string, TweakBackup> _tweaks = [];
    private Dictionary<string, ServiceBackup> _services = [];
    private CheckBox? _all;
    private readonly List<CheckBox> _boxes = [];

    public BackupsPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Backups",
            "The values Windows had before Amethyst first changed them. Rolling back writes these exact values, then removes the backup. Network, NVIDIA, G-SYNC and BIOS backups are on their own pages.");
        _body = body;
        actions.Children.Add(Layout.Button("Import", "Secondary", (_, _) => Import(), "Add backups from a file. Nothing changes until you roll something back.", "\uE8B5"));
        actions.Children.Add(Layout.Button("Export", "Secondary", (_, _) => Export(), "Save a copy of every backup to a file", "\uEDE1"));
        _rollback = Layout.Button("Roll back selected", "Primary", async (_, _) => await RollBackAsync());
        actions.Children.Add(_rollback);
        Content = root;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try { (_tweaks, _services) = await Task.Run(() => (BackupStore.All(), ServiceBackups.All())); }
        catch (Exception ex) { _body.Children.Clear(); _body.Children.Add(Layout.Notice("The backups couldn't be read. " + ex.Message, Tone.Bad)); return; }
        _selected.Clear();
        _boxes.Clear();
        _body.Children.Clear();
        if (_tweaks.Count + _services.Count == 0)
            _body.Children.Add(Layout.Empty("No backups yet. Amethyst saves the original values automatically before it changes anything.", "\uE81C"));
        else
        {
            _all = new CheckBox { Content = "Select all", VerticalAlignment = VerticalAlignment.Center };
            _all.Click += (_, _) => { var on = _all.IsChecked == true; foreach (var b in _boxes) b.IsChecked = on; };
            _body.Children.Add(Layout.Section($"{_tweaks.Count + _services.Count} saved original{(_tweaks.Count + _services.Count == 1 ? "" : "s")}", _all, 0));
            var rows = new List<Func<bool, Border>>();
            foreach (var (id, b) in _tweaks.OrderByDescending(t => t.Value.Captured)) rows.Add(last => TweakRow(id, b, last));
            foreach (var (name, b) in _services.OrderByDescending(s => s.Value.Captured)) rows.Add(last => ServiceRow(name, b, last));
            var list = new StackPanel();
            for (var i = 0; i < rows.Count; i++) list.Children.Add(rows[i](i == rows.Count - 1));
            _body.Children.Add(Layout.Panel(list));
        }
        UpdateButton();
    }

    private Border TweakRow(string id, TweakBackup b, bool last)
    {
        var tweak = DefinitionCatalog.Default.Find(id);
        return Row("tweak:" + id, tweak?.Name ?? id, tweak?.AreaTitle ?? "Not in this version of Amethyst", b.Captured, tweak != null, last, () =>
        {
            var reg = new RegistryAccess();
            string Value(bool existed, string? data) => !existed ? "not set" : string.IsNullOrEmpty(data) ? "(empty)" : data.Length > 120 ? data[..120] + "…" : data;
            var rows = b.Values.Select(v =>
            {
                string now;
                try { var c = reg.Read(v.Path, v.Name); now = Value(c.Existed, c.Data); } catch (Exception) { now = "can't be read"; }
                return ($"{(v.Name.Length == 0 ? "(default)" : v.Name)}", $"Original: {Value(v.Existed, v.Data)}    Now: {now}\n{v.Path}");
            }).ToList();
            rows.Add(("Saved by", b.AppVersion.Length > 0 ? $"Amethyst {b.AppVersion} on Windows build {b.WindowsBuild}" : "An earlier version of Amethyst"));
            if (b.WindowsBuild > 0 && b.WindowsBuild != WindowsVersion.Build)
                rows.Add(("Note", $"Windows has been updated since (build {b.WindowsBuild} then, {WindowsVersion.Build} now). The values can still be restored, but Windows may treat them differently."));
            if (tweak == null) rows.Add(("Note", "This version of Amethyst no longer has this tweak, so it can't check these values and won't write them. The backup is kept."));
            return Layout.Detail(rows, 190);
        });
    }

    private Border ServiceRow(string name, ServiceBackup b, bool last) =>
        Row("service:" + name, b.DisplayName.Length > 0 ? b.DisplayName : name, "Service", b.Captured, true, last, () => Layout.Detail(
        [
            ("Original startup", ServiceStartNames.Label(b.Start)),
            ("Service name", name),
            ("Saved by", b.AppVersion.Length > 0 ? $"Amethyst {b.AppVersion} on Windows build {b.WindowsBuild}" : ""),
        ], 190));

    private Border Row(string key, string title, string area, DateTime captured, bool canRestore, bool last, Func<UIElement> details)
    {
        var text = new Grid();
        text.ColumnDefinitions.Add(new ColumnDefinition());
        text.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        text.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        string[] cells = [title, area, captured == default ? "" : captured.ToString("g")];
        for (var i = 0; i < 3; i++)
        {
            var t = new TextBlock { Text = cells[i], FontSize = i == 0 ? 13 : 12.5, Foreground = i == 0 ? Brushes2.Get("Text.Strong") : Brushes2.Muted, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(t, i); text.Children.Add(t);
        }
        var box = new CheckBox { IsEnabled = canRestore, ToolTip = canRestore ? "Select to roll back" : "This version of Amethyst can't roll it back" };
        System.Windows.Automation.AutomationProperties.SetName(box, "Select " + title);
        void Changed()
        {
            if (box.IsChecked == true) _selected.Add(key); else _selected.Remove(key);
            _all!.IsChecked = _selected.Count == _boxes.Count;
            UpdateButton();
        }
        box.Checked += (_, _) => Changed();
        box.Unchecked += (_, _) => Changed();
        if (canRestore) _boxes.Add(box);
        return Layout.Expandable(text, box, details, title, last);
    }

    private void UpdateButton()
    {
        _rollback.IsEnabled = _selected.Count > 0;
        _rollback.Content = _selected.Count > 0 ? $"Roll back {_selected.Count}" : "Roll back selected";
    }

    private async Task RollBackAsync()
    {
        var tweaks = _selected.Where(k => k.StartsWith("tweak:", StringComparison.Ordinal)).Select(k => DefinitionCatalog.Default.Find(k[6..])).OfType<Tweak>().ToList();
        var services = _selected.Where(k => k.StartsWith("service:", StringComparison.Ordinal)).Select(k => k[8..]).ToList();
        _rollback.IsEnabled = false;
        if (tweaks.Count > 0 && !await TweakRunner.RunAsync(_main, "Backups", [], tweaks, [])) { UpdateButton(); return; }
        if (services.Count > 0 && Dialog.Confirm(_main, $"Restore {services.Count} service{(services.Count == 1 ? "" : "s")}?", "Puts back how they started before Amethyst changed them. Running services aren't stopped or started.", "Restore",
                details: services.Select(s => $"{_services[s].DisplayName}: {ServiceStartNames.Label(_services[s].Start)}")))
            await ServicesPage.RunJobAsync(_main, new ServiceJob { Title = services.Count == 1 ? $"Restore {_services[services[0]].DisplayName}" : $"Restore {services.Count} services", Restore = services });
        await LoadAsync();
    }

    private void Export()
    {
        var d = new SaveFileDialog { Filter = FileFilter, FileName = $"Amethyst backup {DateTime.Now:yyyy-MM-dd}.json", Title = "Export backups" };
        if (d.ShowDialog(_main) != true) return;
        try
        {
            var a = BackupArchive.Export(d.FileName);
            Dialog.Show(_main, "Backups exported", $"{a.Tweaks.Count + a.Services.Count} backups saved. The file holds the original setting values, no personal details or passwords.", DialogKind.Success);
        }
        catch (Exception ex) { Dialog.Show(_main, "The backups couldn't be exported", ex.Message, DialogKind.Error); }
    }

    private async void Import()
    {
        var d = new OpenFileDialog { Filter = FileFilter, Title = "Import backups" };
        if (d.ShowDialog(_main) != true) return;
        try
        {
            var r = BackupArchive.Import(d.FileName);
            OperationHistory.Add("Backups", $"Imported {r.Added} backup(s)", r.Skipped.Count == 0 ? OperationOutcome.Success : OperationOutcome.Partial, string.Join("; ", r.Skipped));
            Dialog.Show(_main, "Backups imported", $"{r.Added} added, {r.Kept} already here and kept. Nothing on this PC has changed.\n\nOnly roll these back if they came from this PC: another PC's original values may not suit it.",
                r.Skipped.Count == 0 ? DialogKind.Success : DialogKind.Warning, r.Skipped);
        }
        catch (Exception ex) { Dialog.Show(_main, "The backups weren't imported", ex.Message, DialogKind.Error); }
        await LoadAsync();
    }
}
