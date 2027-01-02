using System.Security.Cryptography;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Bios;

/// <summary>What would be written: the script, and the lines in it that differ from the export.</summary>
public sealed record BiosPlan(NvramScript Script, List<string> Lines);

/// <summary>The checks around a write. Each one stops before anything has reached the BIOS.</summary>
public static class BiosTransaction
{
    /// <summary>AMISCE 5 wrote the files this format was learned from. Another generation may mean something else by them.</summary>
    public const int ScriptGeneration = 5;

    /// <summary>Why this export must not be used as the basis of a write, or null.</summary>
    /// <param name="expected">How many settings the read had that the changes were chosen from.</param>
    public static string? Incomplete(NvramScript s, int? expected = null)
    {
        if (string.IsNullOrEmpty(s.HiiCrc32)) return "the export has no checksum (HIICrc32), so it can't be told which BIOS it belongs to";
        if (s.UtilityVersion == null || !int.TryParse(s.UtilityVersion.Split('.')[0], out var major) || major != ScriptGeneration)
            return $"it was written by SCEWIN {s.UtilityVersion ?? "of an unknown version"}, and Amethyst only knows the file format of version {ScriptGeneration}";
        if (s.Settings.FirstOrDefault(q => q.Token.Length == 0 || q.Offset.Length == 0) is { } bad) return $"\"{bad.Name}\" has no token or offset, so the export is incomplete";
        if (s.Settings[^1].Width.Length == 0) return "it stops in the middle of a setting";
        return expected is > 0 && s.Settings.Count < expected * 0.9 ? $"it has only {s.Settings.Count} settings, where {expected} were read before" : null;
    }

    /// <summary>Settings that no longer have the value they had when the change was reviewed.</summary>
    public static List<string> Drift(NvramScript now, IEnumerable<BiosChange> changes, IReadOnlyDictionary<string, string>? watch = null)
    {
        static string? Value(NvramSetting? s) => s == null ? null : s.Kind == NvramKind.Options ? s.CurrentCode : s.Value;
        static bool Same(NvramSetting s, string was) => s.Kind == NvramKind.Options ? s.CurrentCode != null && NvramSetting.SameCode(s.CurrentCode, was) : s.Value == was;
        var list = new List<string>();
        foreach (var c in changes.Where(c => c.FromCode != null))
            if (now.Find(c.Key) is { } s && !Same(s, c.FromCode!)) list.Add($"{c.Name} was {c.From} and is now {s.CurrentLabel}");
        foreach (var (key, was) in watch ?? new Dictionary<string, string>())
            if (now.Find(key) is { } s && Value(s) != null && !Same(s, was)) list.Add($"{s.Name} has changed to {s.CurrentLabel}");
        return list.Distinct().ToList();
    }

    /// <summary>
    /// Builds the script and proves what is in it: read back from text, it has the same settings as the export, the chosen
    /// ones with their new value and every other one, and every other line, exactly as it was.
    /// </summary>
    public static BiosPlan Plan(NvramScript export, IReadOnlyCollection<BiosChange> changes)
    {
        foreach (var g in changes.GroupBy(c => c.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) throw new InvalidOperationException($"{g.First().Name} would be changed twice. Nothing was written.");
        var script = export.Clone();
        foreach (var c in changes)
            if (!script.Apply(c)) throw new InvalidOperationException($"{c.Name} can't be set to {c.To} on this BIOS. Nothing was written.");
        return new BiosPlan(script, Validate(export, script.ToText(), changes));
    }

    internal static List<string> Validate(NvramScript export, string text, IReadOnlyCollection<BiosChange> changes)
    {
        InvalidOperationException Wrong(string what) => new($"The file to import failed its own check ({what}). Nothing was written.");
        var after = NvramScript.Parse(text);
        if (after.HiiCrc32 != export.HiiCrc32) throw Wrong("checksum");
        if (after.Settings.Count != export.Settings.Count) throw Wrong("number of settings");
        foreach (var c in changes) if (!after.Holds(c)) throw Wrong(c.Name);
        var changed = changes.Select(c => (c.Key, c.Name)).ToHashSet(Pair.Instance);
        for (var i = 0; i < after.Settings.Count; i++)
        {
            var (a, b) = (export.Settings[i], after.Settings[i]);
            if (a.Key != b.Key || a.Name != b.Name || a.Kind != b.Kind || (!changed.Contains((a.Key, a.Name)) && (a.CurrentCode != b.CurrentCode || a.Value != b.Value))) throw Wrong("other settings");
        }
        var (x, y) = (export.ToText().Split('\n'), text.Split('\n'));
        if (x.Length != y.Length) throw Wrong("number of lines");
        var lines = new List<string>();
        for (var i = 0; i < x.Length; i++)
        {
            if (x[i] == y[i]) continue;
            var t = y[i].TrimStart();
            if (!t.StartsWith("Options", StringComparison.Ordinal) && !t.StartsWith("Value", StringComparison.Ordinal) && !t.StartsWith('[') && !t.StartsWith("*[", StringComparison.Ordinal)) throw Wrong("a line that isn't a value");
            lines.Add($"{i + 1}: {y[i].Trim()}");
        }
        return lines;
    }

    /// <summary>Settings nobody asked to change that are different after the import. Some boards adjust one setting when another changes.</summary>
    public static List<string> SideEffects(NvramScript written, NvramScript after)
    {
        var list = new List<string>();
        foreach (var g in after.Settings.GroupBy(s => s.Key + "|" + s.Name))
            if (written.Find(g.First().Key) is { } w && w.Name == g.First().Name && w.Kind != NvramKind.Raw && (w.CurrentCode != g.First().CurrentCode || w.Value != g.First().Value)) list.Add($"{w.Name}: {w.CurrentLabel} → {g.First().CurrentLabel}");
        return list;
    }

    private sealed class Pair : IEqualityComparer<(string, string)>
    {
        public static readonly Pair Instance = new();
        public bool Equals((string, string) a, (string, string) b) => a.Item1.Equals(b.Item1, StringComparison.OrdinalIgnoreCase) && a.Item2.Equals(b.Item2, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string, string) p) => HashCode.Combine(p.Item1.ToUpperInvariant(), p.Item2.ToUpperInvariant());
    }

    // ---------- Undo ----------

    public sealed record Undo(List<BiosChange> Changes, List<string> LeftAlone);

    /// <summary>
    /// The changes that take one apply back, and only that: a setting that has another value by now was changed by someone
    /// since and is left alone. Needs a BIOS with the same setup checksum.
    /// </summary>
    public static Undo PlanUndo(BiosApplyRecord run, NvramScript now)
    {
        if (run.HiiCrc32 == null || !string.Equals(run.HiiCrc32, now.HiiCrc32, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The BIOS was updated since, so its settings can't be matched for certain. Use Review restore on the backup instead, which matches them by name.");
        NvramScript? backup = null;
        if (run.BackupId != null && File.Exists(BiosStore.BackupPath(run.BackupId)))
        {
            BiosStore.CheckBackup(run.BackupId);
            backup = NvramScript.Load(BiosStore.BackupPath(run.BackupId));
        }
        var changes = new List<BiosChange>();
        var left = new List<string>();
        // An interrupted apply may have written any of them, so what is in the BIOS now decides.
        foreach (var c in run.Changes.Where(c => c.Status != BiosChangeStatus.Missing).Select(c => c.Change))
        {
            var s = now.Find(c.Key);
            var old = backup?.Find(c.Key) is { } b && b.Name == c.Name ? (b.Kind == NvramKind.Options ? b.CurrentCode : b.Value) : c.FromCode;
            if (s == null || s.Name != c.Name || old == null) { left.Add($"{c.Name}: its earlier value isn't known"); continue; }
            if (!now.Holds(c)) { if (s.Kind != NvramKind.Options || !NvramSetting.SameCode(s.CurrentCode ?? "", old)) left.Add($"{c.Name}: now {s.CurrentLabel}, changed since"); continue; }
            if (BiosChange.For(s, s.Kind == NvramKind.Options ? "[" + old + "]" : old, $"Undo of {run.Started:g}") is { } change) changes.Add(change);
        }
        return new Undo(changes, left);
    }

    internal static string Hash(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s));
    }
}
