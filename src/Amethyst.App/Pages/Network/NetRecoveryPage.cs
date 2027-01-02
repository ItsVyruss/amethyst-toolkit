using System.IO;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Network;

namespace Amethyst.App.Pages.Network;

/// <summary>
/// Network change history with per-setting and per-run undo, a full restore, an exportable backup, and recovery
/// commands. Nothing here runs without a click and a confirmation.
/// </summary>
public sealed class NetRecoveryPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _history = new();
    private readonly StackPanel _tools = new();
    private readonly TextBlock _status = new() { Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis };

    public NetRecoveryPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Reset and Recovery",
            "Every network change Amethyst made, with its original value, new value, time and adapter. Undo one setting, one run, or everything. Recovery commands are here too, and none of them ever runs on its own.");
        actions.Children.Add(_status);
        actions.Children.Add(Layout.Button("Export backup", "Secondary", async (_, _) => await ExportAsync(), "Save the baseline, the full change history and the current configuration to a JSON file", "\uE78C"));
        actions.Children.Add(Layout.Button("Open folder", "Ghost", (_, _) => Native.OpenFolder(NetworkBackupStore.Folder), "Network backups are kept here", "\uE838"));
        actions.Children.Add(Layout.Button("Restore original settings", "Primary", async (_, _) => await RestoreAllAsync(), "Put every setting Amethyst changed back to its value before Amethyst first changed it"));
        body.Children.Add(Layout.Section("Change history", 0));
        body.Children.Add(_history);
        body.Children.Add(Layout.Section("Recovery tools"));
        body.Children.Add(_tools);
        body.Children.Add(Layout.Section("If an adapter disappears"));
        body.Children.Add(Layout.Panel(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 12, 16, 14), Foreground = Brushes2.Get("Text"), LineHeight = 20,
            Text = "1. Wait a minute: an adapter restarting after a change can take up to 30 seconds to come back.\n" +
                   "2. Click \"Scan for hardware changes\" below (or Device Manager > Action > Scan for hardware changes).\n" +
                   "3. In Device Manager, choose View > Show hidden devices and look under Network adapters. If the adapter is disabled, right-click > Enable device.\n" +
                   "4. If it's still missing or shows an error, reinstall its driver from the PC or motherboard maker, then restart.\n" +
                   "5. Once it's back, use \"Restore original settings\" above. Amethyst finds the adapter again even if reinstalling gave it a new id, by matching its model.\n" +
                   "6. Last resort: Settings > Network & internet > Advanced network settings > Network reset. It reinstalls every adapter and clears all network settings, including VPNs and static addresses.",
        }));
        Content = root;
        Loaded += async (_, _) => { LoadHistory(); await BuildToolsAsync(); };
    }

    private void LoadHistory()
    {
        _history.Children.Clear();
        var runs = NetworkBackupStore.Runs();
        if (runs.Count == 0)
        {
            _history.Children.Add(Layout.Empty("Amethyst hasn't changed any network setting on this PC yet. Changes appear here, each with an Undo.", "\uE81C"));
            return;
        }
        var baseline = File.Exists(NetworkBackupStore.BaselineFile);
        if (baseline) _history.Children.Add(Layout.Muted($"The configuration before Amethyst's first change is kept as a baseline ({File.GetCreationTime(NetworkBackupStore.BaselineFile):g}); it is never overwritten.", 12));
        var reverted = NetworkBackupStore.RevertedEntryIds(runs);
        foreach (var run in runs.Take(60)) _history.Children.Add(RunCard(run, reverted));
    }

    private UIElement RunCard(NetRun run, HashSet<string> reverted)
    {
        var sp = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(16, 12, 16, 8) };
        var applied = run.Entries.Where(e => e.Status == NetEntryStatus.Applied).ToList();
        var open = applied.Where(e => !reverted.Contains(e.Id)).ToList();
        if (run.Kind is not (NetRunKind.Rollback or NetRunKind.Restore or NetRunKind.Reset) && open.Count > 0)
        {
            var undo = Layout.Button(open.Count == 1 ? "Undo" : $"Undo all {open.Count}", "Secondary", async (_, _) =>
            {
                var s = await NetUi.SnapshotAsync(true);
                var skipped = new List<string>();
                var plan = NetworkRollback.ForRun(run, s, skipped).Where(c => !reverted.Contains(c.RevertsEntryId ?? "")).ToList();
                if (plan.Count == 0) { Dialog.Show(_main, "Nothing to undo", string.Join("\n", skipped.DefaultIfEmpty("Every setting is already back.")), DialogKind.Info); return; }
                if (await NetUi.ApplyAsync(_main, $"Undo: {run.Title}", plan, s, NetRunKind.Rollback, t => _status.Text = t ?? "",
                        skipped.Count > 0 ? "Skipped: " + string.Join(" ", skipped) : null))
                    LoadHistory();
            }, "Set every setting of this run back to its value before the run");
            DockPanel.SetDock(undo, Dock.Right);
            head.Children.Add(undo);
        }
        var title = new StackPanel();
        title.Children.Add(new TextBlock { Text = run.Title, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
        var failed = run.Entries.Count(e => e.Status == NetEntryStatus.Failed);
        title.Children.Add(Layout.Muted($"{run.Started:g} · {Kind(run.Kind)} · {applied.Count} applied" + (failed > 0 ? $", {failed} failed" : "") + (run.Finished == null ? " · did not finish (the values recorded before it started are kept)" : ""), 12));
        head.Children.Add(title);
        sp.Children.Add(head);

        var details = new StackPanel { Margin = new Thickness(16, 0, 16, 12) };
        foreach (var note in run.Notes) details.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes2.Get("Text.Soft"), Margin = new Thickness(0, 2, 0, 2) });
        foreach (var e in run.Entries)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            if (e.Status == NetEntryStatus.Applied && run.Kind is not (NetRunKind.Rollback or NetRunKind.Restore) && !reverted.Contains(e.Id))
            {
                var entry = e;
                var undo = new Button { Style = (Style)FindResource("Link"), Content = "Undo", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
                undo.Click += async (_, _) =>
                {
                    var s = await NetUi.SnapshotAsync(true);
                    var skipped = new List<string>();
                    var c = NetworkRollback.ForEntry(run, entry, s, skipped);
                    if (c == null) { Dialog.Show(_main, "Nothing to undo", string.Join("\n", skipped), DialogKind.Info); return; }
                    if (await NetUi.ApplyAsync(_main, $"Undo: {entry.Title}", [c], s, NetRunKind.Rollback, t => _status.Text = t ?? "")) LoadHistory();
                };
                DockPanel.SetDock(undo, Dock.Right);
                row.Children.Add(undo);
            }
            else if (reverted.Contains(e.Id))
            {
                var pill = Layout.Pill("Undone", Tone.Neutral);
                DockPanel.SetDock(pill, Dock.Right);
                row.Children.Add(pill);
            }
            var tone = e.Status switch { NetEntryStatus.Applied => Tone.Ok, NetEntryStatus.Failed => Tone.Bad, NetEntryStatus.Unsupported => Tone.Warn, _ => Tone.Neutral };
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
            line.Inlines.Add(new System.Windows.Documents.Run((e.AdapterName.Length > 0 ? e.AdapterName + ": " : "") + e.Title + "  ") { Foreground = Brushes2.Get("Text") });
            line.Inlines.Add(new System.Windows.Documents.Run($"{e.OriginalDisplay} → {e.NewDisplay}") { Foreground = Brushes2.Accent });
            line.Inlines.Add(new System.Windows.Documents.Run($"  · {e.Time:T} · {StatusText(e.Status)}" + (e.Message != null ? $" · {e.Message}" : "")) { Foreground = Layout.ToneBrush(tone) });
            row.Children.Add(line);
            details.Children.Add(row);
        }
        sp.Children.Add(Wrap(NetUi.DetailsToggle(details, $"{run.Entries.Count} setting{(run.Entries.Count == 1 ? "" : "s")}")));
        sp.Children.Add(details);
        return new Border { Style = (Style)FindResource("Panel"), Margin = new Thickness(0, 0, 0, 10), Child = sp };

        static UIElement Wrap(UIElement t) => new Border { Margin = new Thickness(16, 0, 16, 8), Child = t };
    }

    private static string Kind(NetRunKind k) => k switch
    {
        NetRunKind.Profile => "profile",
        NetRunKind.Rollback => "undo",
        NetRunKind.Restore => "full restore",
        NetRunKind.Reset => "reset record",
        _ => "change",
    };

    private static string StatusText(NetEntryStatus s) => s switch
    {
        NetEntryStatus.Applied => "applied",
        NetEntryStatus.AlreadySet => "already set",
        NetEntryStatus.Unsupported => "not supported",
        NetEntryStatus.Failed => "failed",
        _ => "pending",
    };

    private async Task RestoreAllAsync()
    {
        var runs = NetworkBackupStore.Runs();
        if (runs.Count == 0) { Dialog.Show(_main, "Nothing to restore", "Amethyst hasn't changed any network setting yet.", DialogKind.Info); return; }
        NetworkSnapshot s;
        try { s = await NetUi.SnapshotAsync(true); }
        catch (Exception ex) { Dialog.Show(_main, "The network settings couldn't be read", ex.Message, DialogKind.Error); return; }
        var skipped = new List<string>();
        var plan = NetworkRollback.FullRestore(runs, s, skipped);
        if (plan.Count == 0) { Dialog.Show(_main, "Already restored", "Every setting Amethyst changed is at its original value.", DialogKind.Success, skipped); return; }
        if (await NetUi.ApplyAsync(_main, "Restore original network settings", plan, s, NetRunKind.Restore, t => _status.Text = t ?? "",
                "Each setting goes back to the value it had before Amethyst first changed it." + (skipped.Count > 0 ? $" {skipped.Count} can't be restored (listed in the results)." : "")))
            LoadHistory();
    }

    private async Task ExportAsync()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"amethyst-network-backup-{DateTime.Now:yyyyMMdd-HHmm}.json",
            Filter = "JSON backup (*.json)|*.json",
            Title = "Export network backup",
        };
        if (dialog.ShowDialog(_main) != true) return;
        try
        {
            NetworkSnapshot? current = null;
            try { current = await NetUi.SnapshotAsync(true); } catch (Exception ex) { Log.Warn("Export: current settings not included: " + ex.Message); }
            await Task.Run(() => NetworkBackupStore.Export(dialog.FileName, current));
            OperationHistory.Add("Network", "Exported network backup", OperationOutcome.Success, dialog.FileName);
            Dialog.Show(_main, "Backup exported", dialog.FileName + "\n\nIt holds the baseline, every recorded change with its original value, and the current configuration.", DialogKind.Success);
        }
        catch (Exception ex) { Dialog.Show(_main, "Export failed", ex.Message, DialogKind.Error); }
    }

    private async Task BuildToolsAsync()
    {
        _tools.Children.Clear();
        NetworkSnapshot? s = null;
        try { s = await NetUi.SnapshotAsync(); } catch (Exception ex) { var failed = (FrameworkElement)NetUi.Error("The adapters couldn't be read.", ex); failed.Margin = new Thickness(0, 0, 0, 12); _tools.Children.Add(failed); }
        var adapters = s?.Adapters ?? [];
        var list = new StackPanel();
        void Tool(string title, string text, string button, Func<Task> run, bool last = false, string style = "Secondary")
        {
            var g = new Grid { Margin = new Thickness(16, 12, 16, 12) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var t = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            t.Children.Add(new TextBlock { Text = title, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
            t.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            g.Children.Add(t);
            Button? b = null;
            b = Layout.Button(button, style, async (_, _) => { b!.IsEnabled = false; try { await run(); } finally { b.IsEnabled = true; } });
            b.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(b, 1);
            g.Children.Add(b);
            list.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g });
        }

        NetAdapterInfo? Pick(string what)
        {
            var up = adapters.Where(a => a.Kind != ConnectionKind.Other).OrderByDescending(a => a.IsUp).ToList();
            if (up.Count == 0) { Dialog.Show(_main, what, "No adapter found.", DialogKind.Info); return null; }
            if (up.Count == 1) return up[0];
            var choice = Dialog.Ask(_main, what, $"Which adapter?", up[0].Name, up[1].Name);
            return choice == null ? null : choice.Value ? up[0] : up[1];
        }

        async Task Run(string title, string command, string? guid = null)
        {
            var r = await NetUi.CommandAsync(_main, title, command, guid);
            if (r != null) Jobs.ShowResults(_main, title, r);
            LoadHistory();
        }

        Tool("Flush DNS cache", "Clears Windows' cache of name lookups. Harmless; fixes sites that moved or stale lookups.", "Flush", async () =>
        {
            var r = await NetUi.CommandAsync(_main, "Flush DNS cache", NetworkCommands.FlushDns, needsAdmin: false);
            if (r != null && !r.AllSucceeded) r = await NetUi.CommandAsync(_main, "Flush DNS cache", NetworkCommands.FlushDns);
            if (r != null) Jobs.ShowResults(_main, "Flush DNS cache", r);
        });
        Tool("Renew DHCP lease", "Asks the router for the address again. The connection may pause for a moment.", "Renew", async () =>
        {
            if (Pick("Renew DHCP lease") is not { } a) return;
            if (!Dialog.Confirm(_main, $"Renew the address on {a.Name}?", "The connection may pause briefly while the router answers.", "Renew")) return;
            await Run($"Renew DHCP on {a.Name}", NetworkCommands.RenewDhcp, a.Guid);
        });
        Tool("Restart adapter", "Turns the adapter off and on again. Disconnects for a few seconds.", "Restart", async () =>
        {
            if (Pick("Restart adapter") is not { } a) return;
            if (!Dialog.Confirm(_main, $"Restart {a.Name}?", "The connection drops for a few seconds. Downloads, calls and games in progress will disconnect.", "Restart", DialogKind.Warning)) return;
            await Run($"Restart {a.Name}", NetworkCommands.RestartAdapter, a.Guid);
        });
        Tool("Scan for hardware changes", "Makes Windows look for devices again (pnputil /scan-devices). Use it when an adapter has disappeared.", "Scan", async () =>
            await Run("Scan for hardware changes", NetworkCommands.ScanDevices));
        Tool("Reset Winsock", "Rebuilds the Windows Sockets catalog (netsh winsock reset). Fixes connections broken by old VPN or security software. Needs a restart; may remove third-party network filters.", "Reset", async () =>
        {
            if (!Dialog.Confirm(_main, "Reset Winsock?", "Windows rebuilds its network socket catalog. Some VPN, proxy or security software may need reinstalling afterwards. You need to restart the PC to finish.", "Reset Winsock", DialogKind.Warning,
                    acknowledge: "I understand this needs a restart and may affect VPN or security software.")) return;
            await Run("Reset Winsock", NetworkCommands.ResetWinsock);
        }, style: "Danger");
        Tool("Reset TCP/IP", "Returns TCP/IP to Windows' defaults (netsh int ip reset). Clears static IP addresses and DNS servers on every adapter. Needs a restart.", "Reset", async () =>
        {
            if (!Dialog.Confirm(_main, "Reset TCP/IP?", "Every adapter goes back to automatic addressing: static IP addresses, gateways and DNS servers are cleared. Amethyst records the current addresses in the history first so you can re-enter them. You need to restart the PC to finish.", "Reset TCP/IP", DialogKind.Warning,
                    acknowledge: "I understand static IP and DNS settings will be cleared and a restart is needed.")) return;
            await Run("Reset TCP/IP", NetworkCommands.ResetIp);
        }, style: "Danger");
        Tool("Windows network reset", "Windows' own full reset: reinstalls all adapters and clears every network setting, VPNs included. Opens Settings; Windows asks before doing anything.", "Open Settings", () =>
        {
            Native.Open("ms-settings:network-advancedsettings");
            return Task.CompletedTask;
        }, last: true);
        _tools.Children.Add(Layout.Panel(list));
    }
}
