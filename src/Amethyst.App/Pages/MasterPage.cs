using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Checkup;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>The Amethyst Master Profile: what is in it for this PC, what isn't and why, and applying or restoring it.</summary>
public sealed class MasterPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;
    private readonly Button _apply, _restore;
    private readonly HashSet<string> _extra = [];
    private MasterPlan? _plan;
    private List<MasterRun> _runs = [];
    private MasterUse _tab = MasterUse.Included;

    public MasterPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Master Profile", "Every other profile merged into one: each setting once, only what fits this PC's hardware. Overclocking, undervolting and BIOS settings are never part of it.");
        _body = body;
        _restore = Layout.Button("Restore", "Secondary", async (_, _) => await RestoreAsync(_runs.First(r => r.Restored == null)), "Puts back what the last application changed", "\uE7A7");
        _apply = Layout.Button("Apply profile", "Primary", async (_, _) => await ApplyAsync(), "Shows every change and asks first");
        _apply.IsEnabled = _restore.IsEnabled = false;
        actions.Children.Add(_restore);
        actions.Children.Add(_apply);
        Content = root;
        _body.Children.Add(Layout.Empty("Detecting the hardware and reading this PC…", "\uE895"));
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            await BundledPlaybooks.Ready;
            (_plan, _runs) = await Task.Run(() =>
            {
                PlaybookCatalog? catalog = null;
                try { if (PcScan.Choose() is { } p) catalog = PlaybookCatalog.Load(System.IO.Path.Combine(PlaybookLibrary.ExtractedDir(p.Id, p.ActiveVersion), "Executables")); }
                catch (Exception ex) { Log.Warn("Master Profile, playbook profiles: " + ex.Message); }
                return (MasterProfile.Current(new WindowsReader(), catalog), MasterProfile.Runs());
            });
            Build();
        }
        catch (Exception ex)
        {
            Log.Error("Master Profile", ex);
            _body.Children.Clear();
            _body.Children.Add(Layout.Notice("The profile couldn't be worked out: " + ex.Message, Tone.Bad));
        }
    }

    private void Build()
    {
        var p = _plan!;
        _body.Children.Clear();
        var latest = _runs.FirstOrDefault(r => r.Restored == null);
        _restore.IsEnabled = latest != null;
        CountApply();

        var missing = p.Missing.Count();
        _body.Children.Add(Layout.Facts(
        [
            ("Status", missing == 0 ? $"All {p.IncludedCount} included settings are in place" : $"{p.AppliedCount} of {p.IncludedCount} included settings are in place, {missing} missing"),
            ("Last applied", latest != null ? $"{latest.Applied:g} with Amethyst {latest.AppVersion}" : _runs.Count > 0 ? "Restored since" : "Never with this button"),
            ("Made from", $"{p.Sources.Count} profiles. {p.Duplicates} repeated settings were merged"),
            ("Power plan now", p.ActivePlan ?? "A custom plan"),
            ("Optional", $"{p.In(MasterUse.Optional).Count(i => i.Available)} more settings you can tick"),
            ("Hardware", string.Join("\n", p.HardwareNotes)),
        ]));

        _body.Children.Add(Layout.Section("Settings"));
        var filters = Layout.Filters(
        [
            (nameof(MasterUse.Included), $"Included ({p.In(MasterUse.Included).Count()})", "Applied by the profile on this PC"),
            (nameof(MasterUse.Optional), $"Optional ({p.In(MasterUse.Optional).Count()})", "A matter of taste: only applied if you tick them"),
            (nameof(MasterUse.Excluded), $"Left out ({p.In(MasterUse.Excluded).Count()})", "Not for this PC, not recommended, or in conflict, with the reason"),
        ], k => { _tab = Enum.Parse<MasterUse>(k); Fill(); });
        var tab = _tab;
        ((RadioButton)filters.Children[(int)tab]).IsChecked = true;
        _body.Children.Add(filters);
        _body.Children.Add(_list);
        Fill();

        _body.Children.Add(Layout.Section("Applied before"));
        if (_runs.Count == 0) _body.Children.Add(Layout.Empty("Not applied yet. Each time appears here and can be restored.", "\uE81C"));
        else
        {
            var list = new StackPanel();
            for (var i = 0; i < _runs.Count; i++)
            {
                var r = _runs[i];
                var d = new DockPanel { Margin = new Thickness(16, 9, 10, 9) };
                if (r.Restored == null) { var b = Layout.Button("Restore", "Secondary", async (_, _) => await RestoreAsync(r)); DockPanel.SetDock(b, Dock.Right); d.Children.Add(b); }
                d.Children.Add(new TextBlock
                {
                    Text = $"{r.Applied:g}  ·  {r.Tweaks.Count} setting{(r.Tweaks.Count == 1 ? "" : "s")}{(r.NewPlan != null ? " and the power plan" : "")}{(r.Restored is { } t ? $"  ·  restored {t:g}" : "")}",
                    Foreground = Brushes2.Get(r.Restored == null ? "Text" : "Text.Muted"), VerticalAlignment = VerticalAlignment.Center, ToolTip = string.Join("\n", r.Tweaks.Select(id => DefinitionCatalog.Default.Find(id)?.Name ?? id)),
                });
                list.Children.Add(Layout.Line(d, i == _runs.Count - 1));
            }
            _body.Children.Add(Layout.Panel(list));
        }
        Motion.Reveal(_body, 120);
    }

    private readonly StackPanel _list = new() { Margin = new Thickness(0, 6, 0, 0) };

    private void Fill()
    {
        _list.Children.Clear();
        var items = _plan!.In(_tab).OrderBy(i => i.Applied).ThenBy(i => i.Id.StartsWith("playbook:", StringComparison.Ordinal)).ThenBy(i => i.Name).ToList();
        var rows = new StackPanel();
        for (var n = 0; n < items.Count; n++) rows.Children.Add(Row(items[n], n == items.Count - 1));
        _list.Children.Add(Layout.Panel(rows));
    }

    private Border Row(MasterItem i, bool last)
    {
        var text = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        text.Children.Add(new TextBlock { Text = i.Name, Foreground = Brushes2.Get("Text"), TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = i.Reason, Foreground = Brushes2.Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
        var side = new StackPanel { Orientation = Orientation.Horizontal };
        if (i.Id.StartsWith("playbook:", StringComparison.Ordinal)) side.Children.Add(Layout.Pill("In the playbook", Tone.Neutral));
        else if (!i.Available) side.Children.Add(Layout.Pill(i.State.Status == TweakStatus.Error ? "Unable to verify" : "Unsupported", Tone.Neutral, i.State.Reason));
        else side.Children.Add(Layout.Pill(i.Applied ? "Applied" : i.State.Status == TweakStatus.Partial ? "Partly applied" : "Not applied", i.Applied ? Tone.Ok : i.Use == MasterUse.Included ? Tone.Bad : Tone.Neutral));
        if (i is { Use: MasterUse.Optional, Available: true, Applied: false })
        {
            var box = new CheckBox { IsChecked = _extra.Contains(i.Id), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Apply this one too" };
            System.Windows.Automation.AutomationProperties.SetName(box, "Also apply " + i.Name);
            box.Click += (_, _) => { if (box.IsChecked == true) _extra.Add(i.Id); else _extra.Remove(i.Id); CountApply(); };
            side.Children.Add(box);
        }
        return Layout.Expandable(text, side, () =>
        {
            var sp = new StackPanel();
            sp.Children.Add(Layout.Detail([("What it does", i.Description), (i.Use == MasterUse.Excluded ? "Left out because" : "In the profile because", i.Reason), ("Trade-off", i.Tweak?.Impact ?? ""), ("Comes from", string.Join(", ", i.From))], 160));
            if (i.Tweak != null || i.IsPowerPlan)
            {
                var b = Layout.Button(i.IsPowerPlan ? "Open Power Plans" : "Open this setting", "Secondary", (_, _) => { if (i.IsPowerPlan) _main.Navigate("power"); else _main.OpenItem(i.Id); });
                b.HorizontalAlignment = HorizontalAlignment.Left;
                b.Margin = new Thickness(0, 8, 0, 0);
                sp.Children.Add(b);
            }
            return sp;
        }, i.Name, last);
    }

    private List<MasterItem> Chosen() => [.. _plan!.Missing, .. _plan.In(MasterUse.Optional).Where(i => _extra.Contains(i.Id) && i.Available && !i.Applied)];

    private void CountApply()
    {
        var n = Chosen().Count;
        _apply.IsEnabled = n > 0;
        _apply.Content = n == 0 ? "Already in place" : $"Apply {n} setting{(n == 1 ? "" : "s")}";
        System.Windows.Automation.AutomationProperties.SetName(_apply, (string)_apply.Content);
    }

    private async Task ApplyAsync()
    {
        var chosen = Chosen();
        var tweaks = chosen.Where(i => i.Tweak != null).Select(i => i.Tweak!).ToList();
        var admin = tweaks.Any(t => t.RequiresAdmin);
        var notes = chosen.Select(i => i.Name + (i.Use == MasterUse.Optional ? " (you ticked it)" : "")).ToList();
        notes.AddRange(tweaks.Where(t => t.Risk != Risk.Safe).Select(t => $"{t.Risk} risk: {t.Name}. {t.Impact}"));
        var restart = Jobs.RestartNote(tweaks);
        if (restart.Length > 0) notes.Add(restart);
        if (!Dialog.Confirm(_main, "Apply the Master Profile?", "These settings change. Their current values are backed up first, and Restore puts them back." + (admin ? " Windows will ask for administrator permission." : ""), $"Apply {chosen.Count}", DialogKind.Question, notes)) return;
        await RunAsync(new MasterProfileJob { Title = "Apply the Master Profile", Tweaks = tweaks.Select(t => t.Id).ToList(), PowerPlan = chosen.Any(i => i.IsPowerPlan) }, admin, admin || tweaks.Any(t => t.Risk != Risk.Safe), restart);
    }

    private async Task RestoreAsync(MasterRun run)
    {
        var tweaks = run.Tweaks.Select(DefinitionCatalog.Default.Find).OfType<Tweak>().ToList();
        var lines = tweaks.Select(t => t.Name).ToList();
        if (run.NewPlan != null) lines.Add("Power plan, unless you chose another one since");
        if (!Dialog.Confirm(_main, "Restore the settings from before?", $"Puts back what applying the profile on {run.Applied:g} changed. Settings that were already in place then stay.", "Restore", DialogKind.Warning, lines)) return;
        await RunAsync(new MasterRestoreJob { Title = "Restore the Master Profile", RunId = run.Id }, tweaks.Any(t => t.RequiresAdmin), false, Jobs.RestartNote(tweaks));
    }

    private async Task RunAsync(OperationJob job, bool admin, bool restorePoint, string note)
    {
        _apply.IsEnabled = _restore.IsEnabled = false;
        var r = await Jobs.RunAsync(_main, job, admin, restorePoint);
        if (r != null) Jobs.ShowResults(_main, job.Title, r, note.Length > 0 ? note : null);
        _extra.Clear();
        await LoadAsync();
    }
}
