using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Elevation;
using Amethyst.Core.Network;

namespace Amethyst.App.Pages;

/// <summary>DNS servers per network adapter, shown above the Network tweaks.</summary>
public sealed class DnsSection : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _rows = new();

    public DnsSection(MainWindow main)
    {
        _main = main;
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = "DNS servers", Style = (Style)FindResource("SectionTitle") });
        panel.Children.Add(new TextBlock { Text = "Choose which resolver each connected adapter uses (IPv4). Changing DNS needs administrator rights.", Style = (Style)FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 3, 0, 10) });
        panel.Children.Add(new Border { Style = (Style)FindResource("Panel"), Child = _rows });
        Content = panel;
        Margin = new Thickness(0, 0, 0, 22);
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _rows.Children.Clear();
        _rows.Children.Add(new TextBlock { Text = "Reading adapters...", Style = (Style)FindResource("Muted"), Margin = new Thickness(16, 12, 16, 12) });
        try
        {
            var adapters = (await DnsService.ListAsync()).Where(a => a.Status == "Up").ToList();
            _rows.Children.Clear();
            if (adapters.Count == 0)
                _rows.Children.Add(new TextBlock { Text = "No connected physical adapters found.", Style = (Style)FindResource("Muted"), Margin = new Thickness(16, 12, 16, 12) });
            foreach (var a in adapters) _rows.Children.Add(Row(a));
        }
        catch (Exception ex)
        {
            _rows.Children.Clear();
            _rows.Children.Add(new TextBlock { Text = "Could not read adapters: " + ex.Message, Foreground = Brushes2.Bad, Margin = new Thickness(16, 12, 16, 12), TextWrapping = TextWrapping.Wrap });
        }
    }

    private UIElement Row(NetworkAdapter a)
    {
        var current = a.DhcpDns ? DnsService.Presets[0] : DnsService.Presets.FirstOrDefault(p => p.Servers.Length > 0 && p.Servers.SequenceEqual(a.DnsServers.Take(p.Servers.Length)));
        var grid = new Grid { Margin = new Thickness(16, 10, 16, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var info = new StackPanel();
        info.Children.Add(new TextBlock { Text = a.Name, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
        info.Children.Add(new TextBlock
        {
            Text = $"{a.Description}  ·  {(a.DnsServers.Count == 0 ? "no DNS servers" : string.Join(", ", a.DnsServers))}{(a.DhcpDns ? " (automatic)" : "")}",
            Style = (Style)FindResource("Muted"), FontSize = 12,
        });
        grid.Children.Add(info);
        var combo = new ComboBox { Width = 190, Height = 28, VerticalAlignment = VerticalAlignment.Center, DisplayMemberPath = "Name" };
        foreach (var p in DnsService.Presets) combo.Items.Add(p);
        if (current == null) combo.Items.Add(new DnsPreset("custom", "Custom (" + string.Join(", ", a.DnsServers) + ")", a.DnsServers.ToArray(), ""));
        combo.SelectedItem = current ?? combo.Items[^1];
        combo.SelectionChanged += async (_, _) =>
        {
            if (combo.SelectedItem is not DnsPreset p || p.Id == "custom" || p == current) return;
            if (!Dialog.Confirm(_main, $"Use {p.Name} on {a.Name}?", p.Note, "Change DNS")) { combo.SelectedItem = current ?? combo.Items[^1]; return; }
            var job = new CommandJob { Title = $"DNS: {p.Name} on {a.Name}", Kind = "setDns", Args = { ["interfaceIndex"] = a.InterfaceIndex.ToString(), ["servers"] = string.Join(",", p.Servers) } };
            var result = await Jobs.RunAsync(_main, job, needsAdmin: true, wantsRestorePoint: false);
            if (result != null)
            {
                Amethyst.Core.Infrastructure.OperationHistory.Add("Network", job.Title, result.AllSucceeded ? Amethyst.Core.Infrastructure.OperationOutcome.Success : Amethyst.Core.Infrastructure.OperationOutcome.Failed,
                    result.Error ?? result.Results.FirstOrDefault()?.Message);
                Jobs.ShowResults(_main, job.Title, result);
            }
            await LoadAsync();
        };
        Grid.SetColumn(combo, 1);
        grid.Children.Add(combo);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
    }
}
