using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Services;

namespace Amethyst.App.Pages;

/// <summary>
/// Windows services: what each one is, what needs it, and how it starts. Only services Amethyst can explain can be
/// changed; the rest are listed with the reason they are locked. Changes affect the startup type, never a running
/// service, and the original is kept.
/// </summary>
public sealed class ServicesPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _list = new();
    private readonly TextBox _search;
    private readonly TextBlock _count = new() { Foreground = Brushes2.Muted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private List<ServiceInfo> _all = [];
    private Dictionary<string, ServiceBackup> _backups = [];
    private string _filter = "changeable";

    public ServicesPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Windows Services",
            "Programs Windows runs in the background. Most use nothing while idle, so turning them off rarely makes a PC faster. Turn one off only if you don't use what it does.");
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(), "Read the services again", "\uE72C"));
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(_count, Dock.Right);
        bar.Children.Add(_count);
        var tools = new WrapPanel();
        var box = Layout.SearchBox("Search services", out _search, 230);
        box.Margin = new Thickness(0, 0, 12, 4);
        tools.Children.Add(box);
        tools.Children.Add(Layout.Filters(
        [
            ("changeable", "Can be changed", "Optional Windows services and those installed by other programs"),
            ("changed", "Changed by Amethyst", "Services with a saved original startup type"),
            ("thirdParty", "Other programs", "Services installed by other programs"),
            ("hardware", "Hardware", "Bluetooth, audio, printing, Wi-Fi and services from hardware makers"),
            ("running", "Running", "Running now"),
            ("all", "All", "Every service, including the ones Amethyst won't change"),
        ], f => { _filter = f; Fill(); }));
        _filters = (WrapPanel)tools.Children[^1];
        bar.Children.Add(tools);
        body.Children.Add(bar);
        body.Children.Add(_list);
        Content = root;
        _search.TextChanged += (_, _) => Fill();
        _list.Children.Add(Layout.Empty("Reading services…", "\uE895"));
        Loaded += async (_, _) => await LoadAsync();
    }

    private readonly WrapPanel _filters;

    /// <summary>Opens on one of the filters, from a tool link.</summary>
    public void ShowFilter(string key)
    {
        var i = key switch { "thirdParty" => 2, "hardware" => 3, _ => 0 };
        ((RadioButton)_filters.Children[i]).IsChecked = true;
    }

    private async Task LoadAsync()
    {
        try { (_all, _backups) = await Task.Run(() => (ServiceManager.List(), ServiceBackups.All())); }
        catch (Exception ex) { _list.Children.Clear(); _list.Children.Add(Components.Failed("The services couldn't be read.", ex, LoadAsync)); return; }
        Fill();
    }

    private void Fill()
    {
        if (_all.Count == 0) return;
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _all.Where(s => _filter switch
        {
            "changeable" => s.Advice.Safety != ServiceSafety.Locked, "changed" => _backups.ContainsKey(s.Name),
            "thirdParty" => !s.IsMicrosoft, "hardware" => ServiceCatalog.IsHardware(s), "running" => s.Running, _ => true,
        } && words.All(w => $"{s.DisplayName} {s.Name} {s.Description}".Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        _count.Text = $"{shown.Count} of {_all.Count}";
        _list.Children.Clear();
        if (shown.Count == 0)
        {
            _list.Children.Add(Layout.Empty(_filter == "changed" ? "Amethyst hasn't changed any service." : "No service matches.", "\uE7E8"));
            return;
        }
        var rows = new StackPanel();
        for (var i = 0; i < shown.Count; i++) rows.Children.Add(Row(shown[i], i == shown.Count - 1));
        _list.Children.Add(Layout.Panel(rows));
    }

    private Border Row(ServiceInfo s, bool last)
    {
        var text = new StackPanel();
        var name = new TextBlock { Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis };
        name.Inlines.Add(new Run(s.DisplayName));
        name.Inlines.Add(new Run("   " + s.Name) { Foreground = Brushes2.Muted, FontSize = 12 });
        text.Children.Add(name);
        var about = s.Advice.Safety == ServiceSafety.Optional || s.Description.Length == 0 ? s.Advice.Reason : s.Description;
        text.Children.Add(new TextBlock { Text = about.ReplaceLineEndings(" "), Foreground = Brushes2.Muted, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });

        var side = new StackPanel { Orientation = Orientation.Horizontal };
        side.Children.Add(new TextBlock { Text = s.Running ? "Running" : "Stopped", Width = 64, FontSize = 12.5, Foreground = s.Running ? Brushes2.Get("Text") : Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center });
        if (s.Advice.Safety == ServiceSafety.Locked)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Width = 170, ToolTip = s.Advice.Reason, Background = System.Windows.Media.Brushes.Transparent };
            label.Children.Add(new TextBlock { Text = "\uE72E", Style = (Style)FindResource("Icon"), FontSize = 11, Foreground = Brushes2.Muted, Margin = new Thickness(10, 0, 8, 0) });
            label.Children.Add(new TextBlock { Text = ServiceStartNames.Label(s.Start), FontSize = 12.5, Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center });
            side.Children.Add(label);
        }
        else
        {
            var combo = new ComboBox { Width = 170 };
            System.Windows.Automation.AutomationProperties.SetName(combo, "Startup type of " + s.DisplayName);
            foreach (var start in Enum.GetValues<ServiceStart>()) combo.Items.Add(new ComboBoxItem { Content = ServiceStartNames.Label(start), Tag = start, IsSelected = start == s.Start });
            combo.SelectionChanged += async (_, _) =>
            {
                if (combo.SelectedItem is not ComboBoxItem { Tag: ServiceStart to } || to == s.Start) return;
                combo.IsEnabled = false;
                if (!await ChangeAsync(s, to)) combo.SelectedIndex = (int)s.Start;
                combo.IsEnabled = true;
            };
            side.Children.Add(combo);
        }
        return Layout.Expandable(text, side, () => Details(s), s.DisplayName, last);
    }

    private StackPanel Details(ServiceInfo s)
    {
        var sp = new StackPanel();
        var backup = _backups.GetValueOrDefault(s.Name);
        sp.Children.Add(Layout.Detail(
        [
            ("Description", s.Description),
            (s.Advice.Safety switch { ServiceSafety.Locked => "Why it's locked", ServiceSafety.Optional => "Used for", _ => "Caution" }, s.Advice.Reason),
            ("Risk", s.Advice.Safety switch
            {
                ServiceSafety.Locked => "", ServiceSafety.Optional => "Moderate. The feature above stops working until you set it back.",
                _ => "Moderate. Amethyst can't know what the program does without it.",
            }),
            ("Needs", string.Join(", ", s.DependsOn)),
            ("Needed by", string.Join(", ", s.RequiredBy)),
            ("Program", s.BinaryPath),
            ("Original", backup == null ? "" : $"{ServiceStartNames.Label(backup.Start)}, saved {backup.Captured:g}"),
        ]));
        if (backup != null)
        {
            var b = Layout.Button("Restore original", "Secondary", async (x, _) => { ((Button)x).IsEnabled = false; await RunAsync(new ServiceJob { Title = $"Restore {s.DisplayName}", Restore = [s.Name] }); });
            b.HorizontalAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 10, 0, 0);
            sp.Children.Add(b);
        }
        return sp;
    }

    /// <summary>False when nothing was changed, so the row can go back to what it showed.</summary>
    private async Task<bool> ChangeAsync(ServiceInfo s, ServiceStart to)
    {
        var notes = new List<string>();
        if (to == ServiceStart.Disabled && s.RequiredBy.Count > 0) notes.Add("These need it and won't start: " + string.Join(", ", s.RequiredBy));
        if (to == ServiceStart.Disabled) notes.Add("Manual is usually the better choice: it stays off until something asks for it.");
        if (s.Running) notes.Add("It keeps running until the PC restarts.");
        notes.Add("The original startup type is saved, so you can restore it here or under Backups.");
        notes.Add("Windows will ask for administrator permission.");
        if (!Dialog.Confirm(_main, $"Set {s.DisplayName} to {ServiceStartNames.Label(to)}?", s.Advice.Reason, "Change", to == ServiceStart.Disabled ? DialogKind.Warning : DialogKind.Question, notes)) return false;
        return await RunAsync(new ServiceJob { Title = $"{s.DisplayName}: {ServiceStartNames.Label(s.Start)} to {ServiceStartNames.Label(to)}", Set = { [s.Name] = to } });
    }

    private async Task<bool> RunAsync(ServiceJob job)
    {
        var ok = await RunJobAsync(_main, job);
        await LoadAsync();
        return ok;
    }

    /// <summary>Runs a service job, records it and shows only what went wrong. Also used by the Backups page.</summary>
    public static async Task<bool> RunJobAsync(MainWindow main, ServiceJob job)
    {
        var r = await Jobs.RunAsync(main, job, needsAdmin: true, wantsRestorePoint: false);
        if (r == null) return false;
        OperationHistory.Add("Services", job.Title, r.AllSucceeded ? OperationOutcome.Success : r.Results.Any(x => x.Success) ? OperationOutcome.Partial : OperationOutcome.Failed,
            r.Error ?? string.Join("; ", r.Results.Where(x => !x.Success).Select(x => $"{x.Name}: {x.Message}")));
        if (!r.AllSucceeded) Jobs.ShowResults(main, job.Title, r);
        return r.AllSucceeded;
    }
}
