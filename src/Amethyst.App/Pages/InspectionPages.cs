using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.SystemInfo;

namespace Amethyst.App.Pages;

/// <summary>Connected devices and their drivers. Read-only: Device Manager makes changes.</summary>
public sealed class DevicesPage : UserControl
{
    private readonly ContentControl _list = new() { Focusable = false };
    private readonly WrapPanel _filterHost = new();
    private readonly TextBox _search;
    private List<DeviceInfo> _devices = [];
    private string _filter = "main";

    public DevicesPage()
    {
        var (root, body, actions) = Layout.Page("Devices and Drivers", "Connected devices with their driver, and any problem Windows reports. Nothing here changes a device.");
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(), "Read the devices again", "\uE72C"));
        actions.Children.Add(Layout.Button("Open Device Manager", "Secondary", (_, _) => Native.Open(ToolCatalog.Find("tool:device-manager")!)));
        Content = root;
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var box = Layout.SearchBox("Search devices, makers, driver versions", out _search, 290);
        _search.TextChanged += (_, _) => Render();
        box.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(box, Dock.Right);
        bar.Children.Add(box);
        bar.Children.Add(_filterHost);
        body.Children.Add(bar);
        body.Children.Add(_list);
        _list.Content = Layout.Empty("Reading the devices…", "\uE895");
        Loaded += async (_, _) => { if (_devices.Count == 0) await LoadAsync(); };
    }

    public static string KindTitle(DeviceKind k) => k switch
    {
        DeviceKind.Usb => "USB", DeviceKind.Input => "Keyboards, mice and controllers", DeviceKind.Network => "Network adapters", DeviceKind.Display => "Monitors",
        DeviceKind.Camera => "Cameras and scanners", DeviceKind.System => "System devices", _ => k.ToString(),
    };

    private async Task LoadAsync()
    {
        try { _devices = await Task.Run(DeviceInventory.List); }
        catch (Exception ex) { Log.Error("Devices", ex); _list.Content = Components.Failed("The devices couldn't be read.", ex, LoadAsync); return; }
        var filters = new List<(string, string, string)> { ("main", "Hardware", "Everything except Windows' own system devices") };
        var problems = _devices.Count(d => d.Problem != null);
        if (problems > 0) filters.Add(("problem", $"Problems  {problems}", "Devices Windows reports a problem with"));
        filters.AddRange(_devices.GroupBy(d => d.Kind).Select(g => (g.Key.ToString(), $"{(g.Key == DeviceKind.Input ? "Input" : KindTitle(g.Key))}  {g.Count()}", KindTitle(g.Key))));
        _filter = "main";
        _filterHost.Children.Clear();
        _filterHost.Children.Add(Layout.Filters(filters, k => { _filter = k; Render(); }));
        Render();
    }

    private void Render()
    {
        if (_devices.Count == 0) return;
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _devices.Where(d => _filter switch
        {
            "main" => words.Length > 0 || d.Kind is not (DeviceKind.System or DeviceKind.Other), "problem" => d.Problem != null, _ => d.Kind.ToString() == _filter,
        } && words.All(w => $"{d.Name} {d.Maker} {d.DriverProvider} {d.DriverVersion} {d.Class} {d.InstanceId}".Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        if (shown.Count == 0) { _list.Content = Layout.Empty("No device matches.", "\uE721"); return; }
        var sp = new StackPanel();
        foreach (var g in shown.GroupBy(d => d.Kind))
        {
            sp.Children.Add(Layout.Section(KindTitle(g.Key), sp.Children.Count == 0 ? 12 : Layout.SectionGap));
            var rows = new StackPanel();
            var items = g.ToList();
            for (var i = 0; i < items.Count; i++) rows.Children.Add(Row(items[i], i == items.Count - 1));
            sp.Children.Add(Layout.Panel(rows));
        }
        _list.Content = sp;
    }

    private static Border Row(DeviceInfo d, bool last)
    {
        var name = new TextBlock { Text = d.Name, Foreground = Brushes2.Get("Text"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = d.Name };
        FrameworkElement side = d.Problem != null ? Layout.Pill("Problem", Tone.Warn, d.Problem) : new TextBlock
        {
            Text = d.DriverVersion.Length == 0 ? "No driver of its own" : d.DriverDate is { } t ? $"{d.DriverVersion}, {t:d}" : d.DriverVersion, FontSize = 12, Foreground = Brushes2.Muted,
        };
        return Layout.Expandable(name, side, () => Layout.Detail(
        [
            ("Problem", d.Problem ?? ""), ("Maker", d.Maker), ("Driver version", d.DriverVersion), ("Driver date", d.DriverDate?.ToString("d") ?? ""), ("Driver from", d.DriverProvider), ("Class", d.Class), ("Device id", d.InstanceId),
        ]), d.Name, last);
    }
}

/// <summary>Whether virtualization and Windows' optional components are on. Windows' own dialog makes changes.</summary>
public sealed class FeaturesPage : UserControl
{
    public FeaturesPage(MainWindow main)
    {
        var (root, body, actions) = Layout.Page("Feature Status", "Whether virtualization and Windows' optional components are on. Read-only: Windows' own dialog turns them on and off, and usually needs a restart.");
        actions.Children.Add(Layout.Button("Open Windows Features", "Primary", (_, _) => main.OpenTool(ToolCatalog.Find("tool:optional-features")!), "Windows' dialog for turning features on or off"));
        Content = root;

        var v = WindowsFeatures.Virtualization();
        static string Yes(bool? b, string on, string off, string unknown) => b switch { true => on, false => off, _ => unknown };
        body.Children.Add(Layout.Section("Virtualization", 0));
        body.Children.Add(Layout.Facts(
        [
            ("In the BIOS", v.FirmwareEnabled ? "On" : "Off, or not supported by this processor"),
            ("Hypervisor", v.HypervisorRunning ? "Running. Windows itself runs on top of it" : "Not running"),
            ("Memory integrity", Yes(v.MemoryIntegrity, "Configured on", "Configured off", "Not configured")),
            ("VBS", Yes(v.VbsConfigured, "Configured on", "Configured off", "Not configured; Windows decides")),
        ], 150));
        var note = Layout.Muted("Memory integrity and VBS (virtualization-based security) protect Windows against malicious drivers. Amethyst shows their state and doesn't change security features.", 12);
        note.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(note);

        body.Children.Add(Layout.Section("Optional components"));
        var list = new ContentControl { Focusable = false, Content = Layout.Empty("Asking Windows which components are on. This takes a few seconds.", "\uE895") };
        body.Children.Add(list);
        var leave = new CancellationTokenSource();
        Unloaded += (_, _) => leave.Cancel();
        var loaded = false;
        Loaded += async (_, _) =>
        {
            if (loaded) return;
            loaded = true;
            try { list.Content = Render(await WindowsFeatures.ListAsync(leave.Token)); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Warn("Windows features: " + ex.Message); list.Content = Layout.Notice("The components couldn't be read. " + ex.Message, Tone.Warn); }
        };
    }

    private static StackPanel Render(List<WindowsFeature> features)
    {
        static Border Table(List<WindowsFeature> list)
        {
            var rows = new StackPanel();
            for (var i = 0; i < list.Count; i++)
            {
                var f = list[i];
                var row = new DockPanel { Margin = new Thickness(16, 9, 16, 9) };
                var state = new TextBlock
                {
                    Text = f.State switch { FeatureState.On => "On", FeatureState.Off => "Off", FeatureState.Removed => "Removed from Windows", _ => "Unknown" }, FontSize = 12.5,
                    Foreground = f.State == FeatureState.On ? Brushes2.Ok : Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0),
                };
                DockPanel.SetDock(state, Dock.Right);
                row.Children.Add(state);
                var text = new TextBlock { TextWrapping = TextWrapping.Wrap, ToolTip = f.Name };
                text.Inlines.Add(new Run(f.Title) { Foreground = Brushes2.Get("Text.Strong") });
                if (f.About.Length > 0) text.Inlines.Add(new Run("   " + f.About) { Foreground = Brushes2.Muted, FontSize = 12.5 });
                row.Children.Add(text);
                rows.Children.Add(Layout.Line(row, i == list.Count - 1));
            }
            return Layout.Panel(rows);
        }
        var sp = new StackPanel();
        sp.Children.Add(Table(features.Where(f => f.About.Length > 0).ToList()));
        var other = features.Where(f => f.About.Length == 0).ToList();
        if (other.Count > 0)
        {
            var more = Layout.Expandable(new TextBlock { Text = $"{other.Count} other components, {other.Count(f => f.State == FeatureState.On)} on", Foreground = Brushes2.Get("Text") }, null, () => Table(other), "Other components", true);
            var panel = Layout.Panel(more);
            panel.Margin = new Thickness(0, 16, 0, 0);
            sp.Children.Add(panel);
        }
        return sp;
    }
}
