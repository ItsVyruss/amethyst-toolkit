using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Power;

namespace Amethyst.App.Pages;

public sealed class PowerPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;

    public PowerPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Power Plans", "Choose how Windows balances performance and power use. Windows' own plans can't be deleted here, so you can always go back.");
        _body = body;
        actions.Children.Add(Layout.Button("Add Ultimate Performance", "Secondary", async (_, _) => await Do("Added Ultimate Performance plan", async () => { await PowerService.AddUltimateAsync(); }),
            "Adds Windows' hidden Ultimate Performance plan. Best for desktops; it keeps the CPU at higher clocks and uses more power."));
        actions.Children.Add(Layout.Button("Windows power settings", "Ghost", (_, _) => Native.Open("ms-settings:powersleep"), "Open Settings > System > Power", "\uE8A7"));
        Content = root;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _body.Children.Clear();
        List<PowerPlan> plans;
        try { plans = await PowerService.ListAsync(); }
        catch (Exception ex) { _body.Children.Add(new TextBlock { Text = ex.Message, Foreground = Brushes2.Bad, TextWrapping = TextWrapping.Wrap }); return; }

        var list = new StackPanel();
        for (var i = 0; i < plans.Count; i++)
        {
            var p = plans[i];
            var g = new Grid { Margin = new Thickness(16, 12, 16, 12) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = p.Name, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
            info.Children.Add(new TextBlock { Text = p.Id.ToString(), Style = (Style)FindResource("Mono"), Foreground = Brushes2.Muted, FontSize = 11 });
            g.Children.Add(info);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (p.Active) buttons.Children.Add(Layout.Pill("Active", Tone.Ok, "This plan is in use now"));
            else
            {
                buttons.Children.Add(Layout.Button("Activate", "Secondary", async (_, _) => await Do($"Activated {p.Name}", () => PowerService.SetActiveAsync(p.Id))));
                if (p.Id != PowerService.Balanced && p.Id != PowerService.HighPerformance && p.Id != PowerService.PowerSaver)
                    buttons.Children.Add(Layout.Button("Delete", "Danger", async (_, _) =>
                    {
                        if (Dialog.Confirm(_main, $"Delete {p.Name}?", "This removes the plan and its settings.", "Delete", DialogKind.Warning))
                            await Do($"Deleted {p.Name}", () => PowerService.DeleteAsync(p.Id));
                    }));
            }
            Grid.SetColumn(buttons, 1);
            g.Children.Add(buttons);
            list.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, i == plans.Count - 1 ? 0 : 1), Child = g });
        }
        _body.Children.Add(Layout.Panel(list));

        var active = plans.FirstOrDefault(p => p.Active);
        if (active == null) return;
        var state = await PowerService.GetProcessorStateAsync(active.Id);
        // Desktops have no battery, so only their plugged-in limits matter.
        var battery = PowerService.HasBattery;
        _body.Children.Add(Layout.Section($"Processor limits for {active.Name}" + (battery ? "" : " (plugged in)")));
        if (state == null) { _body.Children.Add(Layout.Muted("This plan does not expose processor limits.")); return; }
        var panel = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        if (battery) panel.Children.Add(new TextBlock { Text = "Plugged in", Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
        var min = Slider(panel, "Minimum processor state", state.MinAc, "Lower lets the CPU idle down. 5% is Windows' default for Balanced; 100% keeps clocks high at all times.");
        var max = Slider(panel, "Maximum processor state", state.MaxAc, "Below 100% caps boost clocks, which lowers heat and fan noise but costs performance.");
        Slider? minDc = null, maxDc = null;
        if (battery)
        {
            panel.Children.Add(new TextBlock { Text = "On battery", Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 0) });
            minDc = Slider(panel, "Minimum processor state", state.MinDc, "Lower values save battery.");
            maxDc = Slider(panel, "Maximum processor state", state.MaxDc, "Below 100% saves battery and keeps the laptop cooler.");
        }
        var save = new Button { Content = "Save processor limits", Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        save.Click += async (_, _) => await Do($"Set processor limits on {active.Name} to {(int)min.Value}%-{(int)max.Value}%"
                + (minDc != null ? $" plugged in, {(int)minDc.Value}%-{(int)maxDc!.Value}% on battery" : ""),
            () => PowerService.SetProcessorStateAsync(active.Id, (int)min.Value, (int)max.Value, (int?)minDc?.Value, (int?)maxDc?.Value));
        panel.Children.Add(save);
        _body.Children.Add(Layout.Panel(panel));
    }

    private static Slider Slider(Panel into, string label, int value, string help)
    {
        var head = new DockPanel { Margin = new Thickness(0, 8, 0, 2), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left, Width = 520 };
        var valueText = new TextBlock { Text = value + "%", Foreground = Brushes2.Get("Text.Strong") };
        DockPanel.SetDock(valueText, Dock.Right);
        head.Children.Add(valueText);
        head.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Get("Text") });
        into.Children.Add(head);
        var s = new Slider { Minimum = 0, Maximum = 100, Value = value, IsSnapToTickEnabled = true, TickFrequency = 1, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left, Width = 520 };
        System.Windows.Automation.AutomationProperties.SetName(s, label);
        s.ValueChanged += (_, e) => valueText.Text = (int)e.NewValue + "%";
        into.Children.Add(s);
        into.Children.Add(Layout.Muted(help, 11.5));
        return s;
    }

    private async Task Do(string title, Func<Task> action)
    {
        try
        {
            await action();
            OperationHistory.Add("Power", title, OperationOutcome.Success);
        }
        catch (Exception ex)
        {
            OperationHistory.Add("Power", title, OperationOutcome.Failed, ex.Message);
            Dialog.Show(_main, "Power plan change failed", ex.Message, DialogKind.Error);
        }
        await LoadAsync();
    }
}
