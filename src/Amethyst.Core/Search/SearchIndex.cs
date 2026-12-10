namespace Amethyst.Core.Search;

/// <summary>One searchable thing. <see cref="Target"/> and <see cref="ItemId"/> say where it opens; the app decides
/// what they mean.</summary>
public sealed record SearchEntry(string Category, string Title, string Detail, string Target, string? ItemId = null, string? Keywords = null);

/// <summary>A match. <see cref="TitleMatches"/> are (start, length) ranges in the title, for highlighting.</summary>
public sealed record SearchHit(SearchEntry Entry, int Score, IReadOnlyList<(int Start, int Length)> TitleMatches);

/// <summary>
/// A small in-memory index for the global search. Every word of the query has to occur somewhere in an entry
/// (title, category, detail or keywords), anywhere in a word, case-insensitively, so partial names work. Matches
/// in the title rank above matches elsewhere, and a match at the start of a word above one inside it.
/// Built once per session from the app's own definitions; a few thousand entries search in well under a millisecond.
/// </summary>
public sealed class SearchIndex
{
    private readonly List<(SearchEntry Entry, string Title, string Other)> _items;

    public SearchIndex(IEnumerable<SearchEntry> entries)
    {
        _items = entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Title))
            .Select(e => (e, e.Title.ToLowerInvariant(), $"{e.Category} {e.Detail} {e.Keywords}".ToLowerInvariant()))
            .ToList();
    }

    public int Count => _items.Count;

    public static string[] Words(string query) =>
        query.ToLowerInvariant().Split([' ', '\t', ',', '/', '-', '_', '.', '(', ')'], StringSplitOptions.RemoveEmptyEntries);

    public List<SearchHit> Search(string query, int max = 40)
    {
        var words = Words(query);
        if (words.Length == 0) return [];
        var hits = new List<SearchHit>();
        foreach (var (entry, title, rest) in _items)
        {
            var score = 0;
            var ranges = new List<(int, int)>();
            var all = true;
            foreach (var w in words)
            {
                var t = title.IndexOf(w, StringComparison.Ordinal);
                if (t >= 0)
                {
                    score += t == 0 ? 100 : WordStart(title, t) ? 60 : 30;
                    ranges.Add((t, w.Length));
                    continue;
                }
                var r = rest.IndexOf(w, StringComparison.Ordinal);
                if (r < 0) { all = false; break; }
                score += WordStart(rest, r) ? 12 : 5;
            }
            if (!all) continue;
            if (title == string.Join(' ', words)) score += 200; // exact title
            score -= Math.Min(title.Length, 60) / 6; // shorter titles first when otherwise equal
            hits.Add(new SearchHit(entry, score, Merge(ranges)));
        }
        return hits.OrderByDescending(h => h.Score).ThenBy(h => h.Entry.Title, StringComparer.OrdinalIgnoreCase).Take(max).ToList();
    }

    private static bool WordStart(string s, int i) => i == 0 || !char.IsLetterOrDigit(s[i - 1]);

    /// <summary>Sorted, non-overlapping ranges, so highlighting can walk the title once.</summary>
    internal static List<(int Start, int Length)> Merge(List<(int Start, int Length)> ranges)
    {
        var merged = new List<(int Start, int Length)>();
        foreach (var (s, l) in ranges.OrderBy(r => r.Start))
        {
            if (merged.Count > 0 && s <= merged[^1].Start + merged[^1].Length)
            {
                var last = merged[^1];
                merged[^1] = (last.Start, Math.Max(last.Start + last.Length, s + l) - last.Start);
            }
            else merged.Add((s, l));
        }
        return merged;
    }
}
