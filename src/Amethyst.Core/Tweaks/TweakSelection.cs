namespace Amethyst.Core.Tweaks;

/// <summary>
/// What counts as applied, pending and needing attention. Shared by the dashboard, Pending Changes, the top bar and
/// One-Click Optimization, so every view agrees on the same state read from the PC.
/// </summary>
public static class TweakSelection
{
    public static (int Applied, int Total, int Todo, int Attention) Count(IEnumerable<(Tweak Tweak, TweakState State)> rows)
    {
        int applied = 0, total = 0, todo = 0, attention = 0;
        foreach (var (t, s) in rows)
        {
            if (t.Kind != TweakKind.Toggle || t.Retired) continue;
            if (s.Status != TweakStatus.Unavailable) total++;
            if (s.Status == TweakStatus.Applied) applied++;
            if (IsTodo(t, s)) todo++;
            if (s.Status is TweakStatus.Partial or TweakStatus.Error) attention++;
        }
        return (applied, total, todo, attention);
    }

    /// <summary>A recommended toggle that isn't fully in place: what "Pending Changes" lists.</summary>
    public static bool IsTodo(Tweak t, TweakState s) =>
        t.Kind == TweakKind.Toggle && !t.Retired && t.Recommended == true && s.Status is TweakStatus.NotApplied or TweakStatus.Partial;
}
