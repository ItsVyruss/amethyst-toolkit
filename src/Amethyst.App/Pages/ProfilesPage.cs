using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.Tweaks;
using Microsoft.Win32;

namespace Amethyst.App.Pages;

/// <summary>
/// Named sets of tweaks. A profile only switches on what it lists; anything else Amethyst applied is reverted only
/// if the user says so, and settings Amethyst didn't change are never touched.
/// </summary>
public sealed class ProfilesPage : UserControl
{
    private const string FileFilter = "Amethyst profile (*.json)|*.json";

    private readonly MainWindow _main;
    private readonly StackPanel _body;
    private Dictionary<string, TweakState> _states = [];
    private HashSet<string> _backups = [];

    public ProfilesPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Profiles",
            "Sets of Windows tweaks you can review and apply together. Applying one switches on the tweaks it lists and leaves the rest alone unless you choose otherwise.");
        _body = body;
        actions.Children.Add(Layout.Button("Import", "Secondary", (_, _) => Import(), "Read a profile file. Nothing is applied.", "\uE8B5"));
        actions.Children.Add(Layout.Button("Save current as profile", "Primary", (_, _) => SaveCurrent(), "Save the tweaks applied on this PC now as a profile"));
        Content = root;
        _body.Children.Add(Layout.Empty("Reading this PC…", "\uE895"));
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        List<TweakProfile> saved;
        try
        {
            (_states, _backups, saved) = await Task.Run(() =>
            {
                var engine = new TweakEngine();
                return (DefinitionCatalog.Default.Categories.SelectMany(c => c.Tweaks).Where(t => t.Kind == TweakKind.Toggle).ToDictionary(t => t.Id, engine.Evaluate),
                    BackupStore.All().Keys.ToHashSet(), TweakProfiles.Saved());
            });
        }
        catch (Exception ex) { _body.Children.Clear(); _body.Children.Add(Layout.Notice("Profiles couldn't be read. " + ex.Message, Tone.Bad)); return; }
        var builtIn = TweakProfiles.BuiltIn();
        var current = _states.Values.Any(s => s.Status == TweakStatus.Applied) ? TweakProfiles.Detect(_states, [.. builtIn, .. saved])?.Id : TweakProfiles.DefaultId;
        _body.Children.Clear();
        _body.Children.Add(Layout.Section("Built in", 0));
        _body.Children.Add(List(builtIn, current));
        _body.Children.Add(Layout.Section("Your profiles"));
        _body.Children.Add(saved.Count == 0 ? Layout.Empty("Save the tweaks applied now as a profile, or import one from a file.", "\uE8FD") : List(saved, current));
    }

    private Border List(List<TweakProfile> profiles, string? current)
    {
        var rows = new StackPanel();
        for (var i = 0; i < profiles.Count; i++) rows.Children.Add(Row(profiles[i], profiles[i].Id == current, i == profiles.Count - 1));
        return Layout.Panel(rows);
    }

    private Border Row(TweakProfile p, bool current, bool last)
    {
        var plan = TweakProfiles.Plan(p, _states, _backups);
        var text = new StackPanel();
        var name = new TextBlock { Foreground = Brushes2.Get("Text.Strong") };
        name.Inlines.Add(new Run(p.Name));
        if (current) name.Inlines.Add(new Run("   Matches this PC") { Foreground = Brushes2.Ok, FontSize = 12 });
        var restorable = TweakProfiles.Restorable(p, _states, _backups);
        text.Children.Add(name);
        if (p.Description.Length > 0) text.Children.Add(new TextBlock { Text = p.Description, Foreground = Brushes2.Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        if (!p.IsDefault || UserLibrary.Current.ProfilesApplied.ContainsKey(p.Id))
            text.Children.Add(new TextBlock { Text = string.Join("  ·  ", Summary(p, plan)), Foreground = Brushes2.Get("Text.Soft"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });

        var side = new StackPanel { Orientation = Orientation.Horizontal };
        var available = plan.Apply.Count + plan.AlreadyApplied.Count;
        side.Children.Add(new TextBlock
        {
            Text = p.IsDefault ? (plan.Undo.Count == 0 ? "Nothing to undo" : $"{plan.Undo.Count} to undo") : (plan.AlreadyApplied.Count == 0 ? "Not applied" : plan.AlreadyApplied.Count == available ? "Applied" : $"{plan.AlreadyApplied.Count} of {available} applied"),
            Foreground = Brushes2.Muted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
        });
        var apply = Layout.Button(p.IsDefault ? "Review and undo" : "Review and apply", "Secondary", async (_, _) => await ApplyAsync(p));
        apply.IsEnabled = plan.HasChanges || plan.Extra.Count > 0;
        apply.Width = 144;
        side.Children.Add(apply);
        return Layout.Expandable(text, side, () => Details(p, plan, restorable), p.Name, last);
    }

    /// <summary>Risk, whether it fits this PC, and when it was last applied from here.</summary>
    private static IEnumerable<string> Summary(TweakProfile p, ProfilePlan plan)
    {
        var tweaks = p.Tweaks.Select(DefinitionCatalog.Default.Find).OfType<Tweak>().ToList();
        if (tweaks.Count > 0)
        {
            var (moderate, high) = (tweaks.Count(t => t.Risk == Risk.Moderate), tweaks.Count(t => t.Risk == Risk.Advanced));
            yield return high > 0 ? $"High risk ({high} of {tweaks.Count})" : moderate > 0 ? $"Moderate risk ({moderate} of {tweaks.Count})" : "Low risk";
            yield return plan.Unavailable.Count == 0 ? "Everything in it works on this PC" : $"{plan.Unavailable.Count} not available on this PC";
        }
        if (UserLibrary.Current.ProfilesApplied.TryGetValue(p.Id, out var when)) yield return $"Last applied {when:g}";
    }

    private StackPanel Details(TweakProfile p, ProfilePlan plan, List<Tweak> restorable)
    {
        var sp = new StackPanel();
        static string Names(IEnumerable<Tweak> t) => string.Join("\n", t.Select(x => x.Name));
        sp.Children.Add(Layout.Detail(
        [
            ("Would apply", Names(plan.Apply)),
            ("Would undo", Names(plan.Undo)),
            ("Already applied", Names(plan.AlreadyApplied)),
            ("Not on this PC", string.Join("\n", plan.Unavailable.Select(u => $"{u.Tweak.Name}: {u.Reason}"))),
            ("Not in Amethyst", string.Join("\n", plan.Unknown)),
            ("Created", p.Created is { } c ? $"{c:g} with Amethyst {p.AppVersion}" : ""),
        ]));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 10, 0, 0) };
        if (restorable.Count > 0)
            buttons.Children.Add(Layout.Button("Restore originals", "Secondary", async (_, _) =>
            {
                await TweakRunner.RunAsync(_main, "Profile " + p.Name, [], restorable, _states.Where(s => s.Value.Status == TweakStatus.Applied).Select(s => s.Key));
                await LoadAsync();
            }, $"Undo the {restorable.Count} of its tweaks that Amethyst applied, using the values it saved"));
        if (!p.IsDefault) buttons.Children.Add(Layout.Button("Export", "Secondary", (_, _) => Export(p), "Save this profile to a file"));
        if (!p.BuiltIn)
            buttons.Children.Add(Layout.Button("Delete", "Danger", async (_, _) =>
            {
                if (!Dialog.Confirm(_main, $"Delete the profile \"{p.Name}\"?", "Only the saved list is deleted. Tweaks stay as they are.", "Delete", DialogKind.Warning)) return;
                Try("The profile couldn't be deleted", () => TweakProfiles.Delete(p));
                await LoadAsync();
            }));
        sp.Children.Add(buttons);
        return sp;
    }

    private async Task ApplyAsync(TweakProfile p)
    {
        var plan = TweakProfiles.Plan(p, _states, _backups);
        if (!p.IsDefault && plan.Extra.Count > 0)
        {
            var keep = Dialog.Ask(_main, "Keep your other tweaks?", $"Amethyst has applied {plan.Extra.Count} tweak{(plan.Extra.Count == 1 ? "" : "s")} that {p.Name} doesn't include.",
                "Keep them", "Undo them too", details: plan.Extra.Select(t => t.Name));
            if (keep == null) return;
            if (keep == false) plan = TweakProfiles.Plan(p, _states, _backups, revertOthers: true);
        }
        if (!plan.HasChanges) { Dialog.Show(_main, p.Name, "Nothing to change: everything in it is already applied."); return; }
        if (await TweakRunner.RunAsync(_main, "Profile " + p.Name, plan.Apply, plan.Undo, _states.Where(s => s.Value.Status == TweakStatus.Applied).Select(s => s.Key))) UserLibrary.Current.ProfileApplied(p.Id);
        await LoadAsync();
    }

    private async void SaveCurrent()
    {
        var applied = _states.Where(s => s.Value.Status == TweakStatus.Applied && DefinitionCatalog.Default.Find(s.Key) is { Retired: false }).Select(s => s.Key).ToList();
        if (applied.Count == 0) { Dialog.Show(_main, "Nothing to save", "No tweaks are applied on this PC."); return; }
        var name = Dialog.Prompt(_main, "Save profile", $"Saves the {applied.Count} tweaks applied now. Name:", "My profile");
        if (string.IsNullOrWhiteSpace(name)) return;
        Try("The profile couldn't be saved", () => TweakProfiles.Save(TweakProfiles.Create(name, $"{applied.Count} tweaks saved from this PC.", applied)));
        await LoadAsync();
    }

    private async void Import()
    {
        var d = new OpenFileDialog { Filter = FileFilter, Title = "Import a profile" };
        if (d.ShowDialog(_main) != true) return;
        Try("The profile wasn't imported", () =>
        {
            var p = TweakProfiles.Import(d.FileName, out var notes);
            Dialog.Show(_main, "Profile imported", $"\"{p.Name}\" has {p.Tweaks.Count} tweaks. Nothing has been applied.", notes.Count > 0 ? DialogKind.Warning : DialogKind.Success, notes);
        });
        await LoadAsync();
    }

    private void Export(TweakProfile p)
    {
        var safe = string.Concat(p.Name.Split(Path.GetInvalidFileNameChars()));
        var d = new SaveFileDialog { Filter = FileFilter, FileName = $"Amethyst profile - {safe}.json", Title = "Export profile" };
        if (d.ShowDialog(_main) == true) Try("The profile couldn't be exported", () => TweakProfiles.Export(p, d.FileName));
    }

    private void Try(string title, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Warn($"{title}: {ex.Message}"); Dialog.Show(_main, title, ex.Message, DialogKind.Error); }
    }
}
