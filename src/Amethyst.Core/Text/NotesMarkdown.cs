using System.Text;
using System.Text.RegularExpressions;

namespace Amethyst.Core.Text;

public enum NoteBlockKind { Heading, Paragraph, Bullet, Numbered, Code }

public sealed record NoteSpan(string Text, bool Bold = false, bool Italic = false, bool Code = false, string? Url = null);

public sealed class NoteBlock
{
    public NoteBlockKind Kind { get; init; }
    /// <summary>Heading level (1-6), list nesting depth (0-based), or the item number for numbered lists.</summary>
    public int Level { get; init; }
    public int Number { get; init; }
    public List<NoteSpan> Spans { get; } = [];
    /// <summary>Raw text for code blocks.</summary>
    public string Text { get; init; } = "";
}

/// <summary>
/// A small Markdown reader for release notes: headings, paragraphs, bullet and numbered lists, fenced code,
/// **bold**, *italic*, `code` and [links](https://...). Anything else stays as plain text, so nothing is lost.
/// It never produces markup or runs anything; links are returned for the UI to open only if they are http(s).
/// </summary>
public static partial class NotesMarkdown
{
    public static List<NoteBlock> Parse(string? markdown)
    {
        var blocks = new List<NoteBlock>();
        if (string.IsNullOrWhiteSpace(markdown)) return blocks;
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var paragraph = new StringBuilder();

        void Flush()
        {
            if (paragraph.Length == 0) return;
            var b = new NoteBlock { Kind = NoteBlockKind.Paragraph };
            b.Spans.AddRange(Inline(paragraph.ToString()));
            blocks.Add(b);
            paragraph.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                Flush();
                var code = new StringBuilder();
                for (i++; i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal); i++)
                    code.Append(code.Length > 0 ? "\n" : "").Append(lines[i]);
                blocks.Add(new NoteBlock { Kind = NoteBlockKind.Code, Text = code.ToString() });
                continue;
            }
            if (trimmed.Length == 0 || trimmed.StartsWith("<!--", StringComparison.Ordinal) || HorizontalRule().IsMatch(trimmed)) { Flush(); continue; }

            var heading = Heading().Match(trimmed);
            if (heading.Success)
            {
                Flush();
                var b = new NoteBlock { Kind = NoteBlockKind.Heading, Level = heading.Groups[1].Length };
                b.Spans.AddRange(Inline(heading.Groups[2].Value.TrimEnd('#', ' ')));
                blocks.Add(b);
                continue;
            }

            var indent = line.Length - line.TrimStart().Length;
            var bullet = Bullet().Match(trimmed);
            var numbered = Numbered().Match(trimmed);
            if (bullet.Success || numbered.Success)
            {
                Flush();
                var b = bullet.Success
                    ? new NoteBlock { Kind = NoteBlockKind.Bullet, Level = Math.Min(indent / 2, 3) }
                    : new NoteBlock { Kind = NoteBlockKind.Numbered, Level = Math.Min(indent / 2, 3), Number = int.Parse(numbered.Groups[1].Value) };
                b.Spans.AddRange(Inline(bullet.Success ? bullet.Groups[1].Value : numbered.Groups[2].Value));
                blocks.Add(b);
                continue;
            }

            // A continuation line of a list item joins that item; otherwise it extends the paragraph.
            if (indent > 0 && paragraph.Length == 0 && blocks.Count > 0 && blocks[^1].Kind is NoteBlockKind.Bullet or NoteBlockKind.Numbered)
            {
                blocks[^1].Spans.Add(new NoteSpan(" "));
                blocks[^1].Spans.AddRange(Inline(trimmed));
                continue;
            }
            paragraph.Append(paragraph.Length > 0 ? " " : "").Append(trimmed);
        }
        Flush();
        return blocks;
    }

    /// <summary>Splits text into styled spans. Unmatched markers are left as literal text.</summary>
    public static List<NoteSpan> Inline(string text)
    {
        var spans = new List<NoteSpan>();
        var pos = 0;
        foreach (Match m in InlineToken().Matches(text))
        {
            if (m.Index > pos) spans.Add(new NoteSpan(text[pos..m.Index]));
            var t = m.Value;
            if (m.Groups["code"].Success) spans.Add(new NoteSpan(m.Groups["code"].Value, Code: true));
            else if (m.Groups["bold"].Success) spans.AddRange(Inline(m.Groups["bold"].Value).Select(s => s with { Bold = true }));
            else if (m.Groups["bold2"].Success) spans.AddRange(Inline(m.Groups["bold2"].Value).Select(s => s with { Bold = true }));
            else if (m.Groups["italic"].Success) spans.AddRange(Inline(m.Groups["italic"].Value).Select(s => s with { Italic = true }));
            else if (m.Groups["label"].Success)
            {
                var url = m.Groups["url"].Value;
                var safe = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
                spans.AddRange(Inline(m.Groups["label"].Value).Select(s => s with { Url = safe ? url : null }));
            }
            else if (m.Groups["bare"].Success) spans.Add(new NoteSpan(t, Url: t));
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) spans.Add(new NoteSpan(text[pos..]));
        return spans;
    }

    /// <summary>Plain text with the Markdown markers removed, e.g. for logs or tooltips.</summary>
    public static string ToPlainText(string? markdown) => string.Join("\n", Parse(markdown).Select(b => b.Kind switch
    {
        NoteBlockKind.Code => b.Text,
        NoteBlockKind.Bullet => new string(' ', b.Level * 2) + "• " + string.Concat(b.Spans.Select(s => s.Text)),
        NoteBlockKind.Numbered => new string(' ', b.Level * 2) + b.Number + ". " + string.Concat(b.Spans.Select(s => s.Text)),
        _ => string.Concat(b.Spans.Select(s => s.Text)),
    }));

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")] private static partial Regex Heading();
    [GeneratedRegex(@"^[-*+]\s+(.*)$")] private static partial Regex Bullet();
    [GeneratedRegex(@"^(\d{1,3})[.)]\s+(.*)$")] private static partial Regex Numbered();
    [GeneratedRegex(@"^([-*_])(\s*\1){2,}$")] private static partial Regex HorizontalRule();
    [GeneratedRegex(@"`(?<code>[^`]+)`|\*\*(?<bold>.+?)\*\*|__(?<bold2>.+?)__|(?<![\w*])\*(?<italic>[^*\s](?:[^*]*?[^*\s])?)\*(?![\w*])|\[(?<label>[^\]]+)\]\((?<url>[^)\s]+)\)|(?<bare>https?://[^\s)<>]+)")]
    private static partial Regex InlineToken();
}
