using System.Text;

namespace Amethyst.Core.Checkup;

/// <summary>The scan and the playbook verification as text, to keep or to share. Written only where you say.</summary>
public static class ScanText
{
    public static string Report(ScanReport r)
    {
        var s = new StringBuilder();
        s.AppendLine("# PC Checker report").AppendLine();
        s.AppendLine($"{r.Finished:f}, Amethyst Toolkit {r.AppVersion}, Windows build {r.WindowsBuild}").AppendLine();
        s.AppendLine($"**Score: {(r.Score.Percent is { } p ? p + "%" : "none")}.** {r.Score.Working} Comfort settings and privacy are not part of it.").AppendLine();
        s.AppendLine($"Master Profile: {r.Master.Applied} of {r.Master.Included} settings in place.").AppendLine();
        s.AppendLine("| Category | Checked | In place | Recommended | Unsupported | Unable to verify |").AppendLine("|---|---|---|---|---|---|");
        foreach (var a in r.Areas)
            s.AppendLine($"| {CheckText.Title(a.Area)} | {(a.Unavailable != null ? "Not read" : a.Completed)} | {a.InPlace} | {a.Recommended} | {a.Count(CheckStatus.Unsupported)} | {a.Unverified} |");
        foreach (var a in r.Areas)
        {
            s.AppendLine().AppendLine($"## {CheckText.Title(a.Area)}").AppendLine();
            if (a.Unavailable != null) s.AppendLine(a.Unavailable).AppendLine();
            foreach (var i in a.Items.OrderBy(Order)) Line(s, i);
        }
        return s.ToString();
    }

    public static string Report(PlaybookVerification v)
    {
        var s = new StringBuilder();
        s.AppendLine($"# {v.Title} {v.Version}: playbook verification").AppendLine();
        s.AppendLine($"Checked {v.Checked:f}.").AppendLine();
        foreach (var (label, value, note) in Stages(v)) s.AppendLine($"- {label}: {value}. {note}");
        s.AppendLine().AppendLine($"Options: {(v.Options.Count == 0 ? "none" : string.Join(", ", v.Options))}. {v.OptionsOrigin}");
        foreach (var g in v.Checks.GroupBy(c => c.File))
        {
            s.AppendLine().AppendLine($"## {g.Key}").AppendLine();
            foreach (var c in g) Line(s, c.Item, c.Selected ? c.ReplacedBy != null ? $"replaced by a later entry: {c.ReplacedBy}" : "" : "not selected");
        }
        return s.ToString();
    }

    /// <summary>How far each entry got. That it exists, was chosen or has run says nothing about the PC; only the last ones do.</summary>
    public static IReadOnlyList<(string Label, string Value, string Note)> Stages(PlaybookVerification v)
    {
        var used = v.Selected.ToList();
        int Count(CheckStatus s) => used.Count(c => c.Item.Status == s && !c.Item.OneTime);
        var plain = used.Count(c => c.Item.Status == CheckStatus.Applied && !c.Item.Counts);
        var once = used.Count(c => c.Item.OneTime);
        return
        [
            ("In the playbook", v.Checks.Count.ToString("N0"), "Separate things its files ask for. One script can hold many."),
            ("Imported", v.Imported ? "Yes" : "No", v.Imported ? $"Version {v.Version} is in Amethyst's library." : "Read from the copy that came with Amethyst."),
            ("Selected", used.Count.ToString("N0"), "Belong to the chosen options and this Windows build, and aren't replaced by a later entry."),
            ("Recorded as applied", v.LastRun is { } t ? used.Count(c => c.Recorded).ToString("N0") : "None", v.LastRun is { } u ? $"From {v.RunOrigin}, {u:g}. A record is not proof." : "There is no record that it ran here."),
            ("Verified in place", Count(CheckStatus.Applied).ToString("N0"), "Read back from this PC." + (plain > 0 ? $" {plain:N0} of them only confirm a Windows default or a removal, which a clean PC passes too, so the score leaves them out." : "")),
            ("Not in place", (Count(CheckStatus.NotApplied) + Count(CheckStatus.Incorrect) + Count(CheckStatus.Conflicting)).ToString("N0"), $"{Count(CheckStatus.NotApplied)} missing, {Count(CheckStatus.Incorrect)} set differently, {Count(CheckStatus.Conflicting)} in conflict."),
            ("Unsupported here", Count(CheckStatus.Unsupported).ToString("N0"), "For other hardware or another Windows version."),
            ("Unable to verify", Count(CheckStatus.Unverifiable).ToString("N0"), "Only administrators may read them, or they run code with no known way to check it. Neither passed nor failed."),
            ("Ran once", once.ToString("N0"), "Steps such as closing a program, which leave nothing to read."),
        ];
    }

    /// <summary>Problems first, then what can't be told, then the rest.</summary>
    public static int Order(CheckItem i) => i.IsProblem && !i.UserChoice ? i.Status switch { CheckStatus.Conflicting => 0, CheckStatus.Incorrect => 1, _ => 2 } : i.IsProblem ? 3 : i.Status == CheckStatus.Unverifiable ? i.OneTime ? 7 : 4 : i.Status == CheckStatus.Applied ? 5 : 6;

    private static void Line(StringBuilder s, CheckItem i, string note = "")
    {
        static string One(string t) => t.Replace("\r", "").Replace('\n', ';');
        s.Append($"- **{(i.OneTime ? "Ran once" : i.UserChoice ? "Your choice" : CheckText.Label(i.Status))}** {One(i.Title)}");
        if (i.Expected.Length > 0 || i.Current.Length > 0) s.Append($". Should be: {One(i.Expected)}. Now: {One(i.Current)}");
        if (i.Detail.Length > 0) s.Append(". " + One(i.Detail));
        if (note.Length > 0) s.Append($" ({One(note)})");
        s.AppendLine();
    }
}
