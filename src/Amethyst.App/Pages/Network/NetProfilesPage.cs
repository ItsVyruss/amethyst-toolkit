using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Network;

namespace Amethyst.App.Pages.Network;

/// <summary>Network profiles: each is previewed against this PC (only supported settings) before anything is applied.</summary>
public sealed class NetProfilesPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _cards = new();
    private readonly StackPanel _preview = new();
    private readonly TextBlock _status = new() { Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis };

    public NetProfilesPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Network Profiles",
            "A profile is a set of intentions, matched against what your adapters and this Windows version actually support. Preview shows every change, from what to what, before anything is applied, and everything can be undone.");
        actions.Children.Add(_status);
        body.Children.Add(Layout.Notice("No profile turns off offloads or interrupt moderation, forces a link speed, disables IPv6 or changes DNS. Measure on the Latency page before and after: profiles remove known causes of trouble, they can't make a connection faster than it is.", Tone.Neutral));
        body.Children.Add(_cards);
        body.Children.Add(_preview);
        Content = root;
        BuildCards();
    }

    private void BuildCards()
    {
        _cards.Children.Clear();
        _cards.Children.Add(Layout.Section("Profiles"));
        var custom = NetworkProfiles.LoadCustom();
        foreach (var p in NetworkProfiles.All)
        {
            var g = new Grid { Margin = new Thickness(16, 14, 16, 14) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            text.Children.Add(new TextBlock { Text = p.Name, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
            text.Children.Add(new TextBlock { Text = p.Summary, Foreground = Brushes2.Get("Text"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            text.Children.Add(new TextBlock { Text = p.Details, Style = (Style)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            if (p.Id == NetProfile.Custom)
                text.Children.Add(Layout.Muted(custom == null ? "No Custom profile saved yet." : $"Saved {custom.Saved:g} with {custom.Values.Count} settings.", 12));
            g.Children.Add(text);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (p.Id == NetProfile.Custom)
            {
                buttons.Children.Add(Layout.Button("Import", "Ghost", (_, _) => ImportCustom(), "Read a Custom profile from a file. Nothing is applied."));
                if (custom != null) buttons.Children.Add(Layout.Button("Export", "Ghost", (_, _) => ExportCustom(custom), "Save the Custom profile to a file"));
                buttons.Children.Add(Layout.Button("Save current", "Secondary", async (_, _) => await SaveCustomAsync(), "Save the current values of every known setting as your Custom profile"));
            }
            var profile = p.Id;
            var preview = Layout.Button("Preview", "Secondary", async (_, _) => await PreviewAsync(profile), "See exactly what would change on this PC");
            preview.IsEnabled = p.Id != NetProfile.Custom || custom != null;
            buttons.Children.Add(preview);
            Grid.SetColumn(buttons, 1);
            g.Children.Add(buttons);
            _cards.Children.Add(new Border { Style = (Style)FindResource("Panel"), Margin = new Thickness(0, 0, 0, 10), Child = g });
        }
    }

    private const string FileFilter = "Amethyst network profile (*.json)|*.json";

    private void ImportCustom()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = FileFilter, Title = "Import a Custom network profile" };
        if (d.ShowDialog(_main) != true) return;
        try
        {
            var p = NetworkProfiles.ImportCustom(d.FileName);
            if (NetworkProfiles.LoadCustom() is { } existing && !Dialog.Confirm(_main, "Replace the saved Custom profile?", $"The one saved {existing.Saved:g} is replaced with the file's {p.Values.Count} settings. Nothing is applied until you preview and confirm it.", "Replace")) return;
            NetworkProfiles.SaveCustom(p);
            BuildCards();
        }
        catch (Exception ex) { Dialog.Show(_main, "The profile wasn't imported", ex.Message, DialogKind.Error); }
    }

    private void ExportCustom(CustomProfile profile)
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = FileFilter, FileName = "Amethyst network profile.json", Title = "Export the Custom network profile" };
        if (d.ShowDialog(_main) != true) return;
        try { Amethyst.Core.Infrastructure.Json.Save(d.FileName, profile); }
        catch (Exception ex) { Dialog.Show(_main, "The profile couldn't be exported", ex.Message, DialogKind.Error); }
    }

    private async Task SaveCustomAsync()
    {
        try
        {
            var s = await NetUi.SnapshotAsync(true);
            var existing = NetworkProfiles.LoadCustom();
            if (existing != null && !Dialog.Confirm(_main, "Replace the saved Custom profile?", $"The one saved {existing.Saved:g} is replaced with the current settings.", "Replace"))
                return;
            var profile = NetworkProfiles.Capture(s);
            NetworkProfiles.SaveCustom(profile);
            Dialog.Show(_main, "Custom profile saved", $"{profile.Values.Count} settings saved. Apply it later to put them back, for example after a driver update resets the adapter.", DialogKind.Success);
            BuildCards();
        }
        catch (Exception ex) { Dialog.Show(_main, "Could not save", ex.Message, DialogKind.Error); }
    }

    private async Task PreviewAsync(NetProfile profile)
    {
        _preview.Children.Clear();
        _preview.Children.Add(NetUi.Loading("Reading the current settings…"));
        NetworkSnapshot s;
        try { s = await NetUi.SnapshotAsync(true); }
        catch (Exception ex) { _preview.Children.Clear(); _preview.Children.Add(NetUi.Error("Could not read the network settings", ex)); return; }
        var info = NetworkProfiles.Info(profile);
        var plan = NetworkProfiles.Plan(profile, s, profile == NetProfile.Custom ? NetworkProfiles.LoadCustom() : null);
        _preview.Children.Clear();
        _preview.Children.Add(Layout.Section($"{info.Name}: preview"));
        if (plan.Changes.Count == 0)
            _preview.Children.Add(Layout.Notice($"Nothing to change: this PC already matches {info.Name}" + (plan.AlreadySet > 0 ? $" ({plan.AlreadySet} settings already set)." : "."), Tone.Ok));
        else
        {
            var list = new StackPanel();
            for (var i = 0; i < plan.Changes.Count; i++)
            {
                var c = plan.Changes[i];
                var g = new DockPanel { Margin = new Thickness(16, 9, 16, 9) };
                var to = new TextBlock { Text = $"{c.FromDisplay}  →  {c.ToDisplay}", Foreground = Brushes2.Accent, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 360, TextAlignment = TextAlignment.Right };
                DockPanel.SetDock(to, Dock.Right);
                g.Children.Add(to);
                var left = new StackPanel();
                left.Children.Add(new TextBlock { Text = c.Title, Foreground = Brushes2.Get("Text.Strong"), TextWrapping = TextWrapping.Wrap });
                if (c.AdapterName.Length > 0) left.Children.Add(Layout.Muted(c.AdapterName, 11.5));
                g.Children.Add(left);
                list.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, i == plan.Changes.Count - 1 ? 0 : 1), Child = g });
            }
            _preview.Children.Add(Layout.Panel(list));
            if (plan.AlreadySet > 0) _preview.Children.Add(Layout.Muted($"{plan.AlreadySet} other settings already match.", 12));
            var apply = Layout.Button($"Apply {info.Name}", "Primary", async (_, _) =>
            {
                if (await NetUi.ApplyAsync(_main, $"Network profile: {info.Name}", plan.Changes, s, NetRunKind.Profile, t => _status.Text = t ?? ""))
                    await PreviewAsync(profile);
            });
            apply.HorizontalAlignment = HorizontalAlignment.Left;
            apply.Margin = new Thickness(0, 12, 0, 0);
            _preview.Children.Add(apply);
        }
        if (plan.Skipped.Count > 0)
        {
            _preview.Children.Add(Layout.Section("Skipped on this PC"));
            _preview.Children.Add(NetUi.Findings(plan.Skipped.Select(x => new DiagnosticFinding(FindingLevel.Info, x, ""))));
        }
        _preview.BringIntoView();
    }
}
