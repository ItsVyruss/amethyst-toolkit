using Amethyst.Core.Registry;

namespace Amethyst.Core.Tweaks;

/// <param name="Original">What was there before Amethyst changed it; null when it hasn't.</param>
public sealed record TweakValue(string Where, string Now, string Sets, string? Original, bool InPlace);

/// <summary>Each value a tweak changes: what it is now, what the tweak sets, and the saved original.</summary>
public static class TweakValues
{
    public static List<TweakValue> Read(Tweak tweak, RegistryAccess? registry = null)
    {
        registry ??= new RegistryAccess();
        var backup = BackupStore.Get(tweak.Id);
        var list = new List<TweakValue>();
        foreach (var c in tweak.AllRegistryChanges())
        {
            var where = $"{c.Path}\\{(c.Name.Length == 0 ? "(Default)" : c.Name)}";
            // The first capture is the true original when a tweak lists a value twice.
            var saved = backup?.Values.FirstOrDefault(v => v.Path.Equals(c.Path, StringComparison.OrdinalIgnoreCase) && v.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase));
            var sets = c.Delete ? "not set" : c.Value ?? "";
            try
            {
                var now = registry.Read(c.Path, c.Name);
                var inPlace = c.Delete ? !now.Existed : now.Existed && RegistryAccess.SameData(c.Type, now.Data, c.Value);
                list.Add(new(where, Text(now), sets, saved == null ? null : Text(saved), inPlace));
            }
            catch (Exception ex) { list.Add(new(where, "couldn't be read: " + TweakEngine.Friendly(ex), sets, saved == null ? null : Text(saved), false)); }
        }
        return list;
    }

    public static string Describe(IEnumerable<TweakValue> values) => string.Join("\n", values.Select(v =>
        $"{v.Where}\n    Now: {v.Now}{(v.InPlace ? " (what this tweak sets)" : $"   Tweak sets: {v.Sets}")}{(v.Original == null ? "" : $"   Original: {v.Original}")}"));

    private static string Text(RegistrySnapshot s) => !s.Existed ? "not set" : string.IsNullOrEmpty(s.Data) ? "empty" : s.Data.Length > 80 ? s.Data[..80] + "…" : s.Data;
}
