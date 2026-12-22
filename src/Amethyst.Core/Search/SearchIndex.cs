namespace Amethyst.Core.Search;

/// <summary>One searchable thing. <see cref="Target"/> and <see cref="ItemId"/> say where it opens; the app decides
/// what they mean. <see cref="Boost"/> lifts things people act on (tweaks, tools, pages) above reference entries.</summary>
public sealed record SearchEntry(string Category, string Title, string Detail, string Target, string? ItemId = null, string? Keywords = null, int Boost = 0);

/// <summary>A match. <see cref="TitleMatches"/> are (start, length) ranges in the title, for highlighting.</summary>
public sealed record SearchHit(SearchEntry Entry, int Score, IReadOnlyList<(int Start, int Length)> TitleMatches);

/// <summary>
/// A small in-memory index for the global search. Every word of the query has to match an entry somewhere (title,
/// category, detail or keywords): as typed, anywhere in a word; as a related term (see <see cref="SearchVocabulary"/>);
/// or, when a word matches nothing at all, as a misspelling of a word that exists. Title matches rank first, exact
/// words above related ones, related ones above corrected ones. Built from the app's own definitions; a few thousand
/// entries search in a few milliseconds.
/// </summary>
public sealed class SearchIndex
{
    private readonly List<(SearchEntry Entry, string Title, string Other)> _items;
    /// <summary>Distinct words of titles and categories, for corrections and suggestions. Built on first need.</summary>
    private readonly Lazy<string[]> _vocabulary;

    public SearchIndex(IEnumerable<SearchEntry> entries)
    {
        _items = entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Title))
            .Select(e => (e, e.Title.ToLowerInvariant(), $"{e.Category} {e.Detail} {e.Keywords}".ToLowerInvariant()))
            .ToList();
        _vocabulary = new(() => _items.Where(i => i.Entry.Boost > 0).SelectMany(i => Words(i.Title + " " + i.Entry.Category)).Concat(SearchVocabulary.Words)
            .Where(w => w.Length >= 4).Distinct().ToArray());
    }

    public int Count => _items.Count;

    public static string[] Words(string query) =>
        query.ToLowerInvariant().Split([' ', '\t', ',', '/', '-', '_', '.', '(', ')', '\\', '›', '·', ':'], StringSplitOptions.RemoveEmptyEntries);

    public List<SearchHit> Search(string query, int max = 40) => Search(query, max, out _);

    /// <param name="corrected">The query with misspelt words replaced, or null when nothing had to be.</param>
    public List<SearchHit> Search(string query, int max, out string? corrected)
    {
        corrected = null;
        var words = Words(query);
        if (words.Length == 0) return [];
        var hits = Find(words, max);
        if (hits.Count > 0) return hits;
        // Nothing has all the words. If one of them isn't in the index at all, it may be misspelt.
        var fixedWords = words.Select(w => Known(w) ? w : Nearest(w) ?? w).ToArray();
        if (fixedWords.SequenceEqual(words)) return [];
        hits = Find(fixedWords, max);
        if (hits.Count > 0) corrected = string.Join(' ', fixedWords);
        return hits;
    }

    private bool Known(string w) => SearchVocabulary.For(w).Count > 0 || _items.Any(i => Match(i.Title, w) >= 0 || Match(i.Other, w) >= 0);

    private List<SearchHit> Find(string[] words, int max)
    {
        var phrase = string.Join(' ', words);
        var related = words.Select(SearchVocabulary.For).ToArray();
        var hits = new List<SearchHit>();
        foreach (var (entry, title, rest) in _items)
        {
            var score = 0;
            var ranges = new List<(int, int)>();
            var all = true;
            for (var n = 0; n < words.Length; n++)
            {
                var w = words[n];
                var s = Score(title, rest, w, ranges);
                foreach (var r in related[n]) s = Math.Max(s, Score(title, rest, r, null) * 2 / 5);
                if (s == 0) { all = false; break; }
                score += s;
            }
            if (!all) continue;
            if (title == phrase) score += 200; // exact title
            score -= Math.Min(title.Length, 60) / 6; // shorter titles first when otherwise equal
            hits.Add(new SearchHit(entry, score + entry.Boost, Merge(ranges)));
        }
        return hits.OrderByDescending(h => h.Score).ThenBy(h => h.Entry.Title, StringComparer.OrdinalIgnoreCase).Take(max).ToList();
    }

    private static int Score(string title, string rest, string word, List<(int, int)>? ranges)
    {
        var t = Match(title, word);
        if (t >= 0)
        {
            ranges?.Add((t, word.Length));
            return t == 0 ? 100 : WordStart(title, t) ? 60 : 30;
        }
        var r = Match(rest, word);
        return r < 0 ? 0 : WordStart(rest, r) ? 12 : 5;
    }

    /// <summary>
    /// Where a word occurs, preferring the start of a word. Up to four letters only count there: "ram" is memory, not
    /// part of "program", and "ping" is not part of "typing".
    /// </summary>
    private static int Match(string text, string word)
    {
        var first = -1;
        for (var i = text.IndexOf(word, StringComparison.Ordinal); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.Ordinal))
        {
            if (WordStart(text, i)) return i;
            if (first < 0) first = i;
        }
        return word.Length <= 4 ? -1 : first;
    }

    private static bool WordStart(string s, int i) => i == 0 || !char.IsLetterOrDigit(s[i - 1]);

    /// <summary>Completions for the word being typed, then the subjects related to it. For the buttons under the search box.</summary>
    public List<string> Suggest(string query, int max = 5)
    {
        var words = Words(query);
        if (words.Length == 0) return [];
        var last = words[^1];
        var before = string.Join(' ', words[..^1]);
        return _vocabulary.Value.Where(w => w.Length > last.Length && w.StartsWith(last, StringComparison.Ordinal)).OrderBy(w => w.Length).ThenBy(w => w, StringComparer.Ordinal).Take(3)
            .Select(w => before.Length > 0 ? before + " " + w : w).Concat(SearchVocabulary.For(last))
            .Distinct().Where(s => Find(Words(s), 1).Count > 0).Take(max).ToList();
    }

    /// <summary>The known word closest to a misspelt one: one edit away, or two for eight letters and up. Null when none is.</summary>
    private string? Nearest(string word)
    {
        if (word.Length < 4) return null;
        var allowed = word.Length >= 8 ? 2 : 1;
        return _vocabulary.Value.Where(v => Math.Abs(v.Length - word.Length) <= allowed).Select(v => (Word: v, Edits: Distance(word, v)))
            .Where(x => x.Edits <= allowed).OrderBy(x => x.Edits).ThenBy(x => x.Word[0] == word[0] ? 0 : 1).ThenBy(x => x.Word, StringComparer.Ordinal).Select(x => x.Word).FirstOrDefault();
    }

    /// <summary>Edits between two words, counting two swapped letters as one.</summary>
    internal static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
            {
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }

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
