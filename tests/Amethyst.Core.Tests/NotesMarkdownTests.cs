using Amethyst.Core.Text;

namespace Amethyst.Core.Tests;

public class NotesMarkdownTests
{
    [Fact]
    public void Parses_our_release_notes()
    {
        var blocks = NotesMarkdown.Parse("""
            ## Amethyst Toolkit 0.1.1

            A maintenance release, and the first update
            delivered through the built-in updater.

            - Release builds now use current GitHub Actions (Node 24).

            If you're on 0.1.0, open **Settings → Download and install**. Checked against `SHA256SUMS.txt`.
            """);

        Assert.Equal([NoteBlockKind.Heading, NoteBlockKind.Paragraph, NoteBlockKind.Bullet, NoteBlockKind.Paragraph], blocks.Select(b => b.Kind));
        Assert.Equal(2, blocks[0].Level);
        Assert.Equal("Amethyst Toolkit 0.1.1", string.Concat(blocks[0].Spans.Select(s => s.Text)));
        Assert.Equal("A maintenance release, and the first update delivered through the built-in updater.", string.Concat(blocks[1].Spans.Select(s => s.Text)));
        Assert.Contains(blocks[3].Spans, s => s.Bold && s.Text == "Settings → Download and install");
        Assert.Contains(blocks[3].Spans, s => s.Code && s.Text == "SHA256SUMS.txt");
        Assert.DoesNotContain(blocks.SelectMany(b => b.Spans), s => s.Text.Contains("**") || s.Text.Contains('`') || s.Text.StartsWith('#'));
    }

    [Fact]
    public void Parses_github_generated_notes()
    {
        var blocks = NotesMarkdown.Parse("""
            ## What's Changed
            * Fix a thing by @someone in https://github.com/o/r/pull/1
            * Add [docs](https://example.com/docs) and *notes*

            **Full Changelog**: https://github.com/o/r/compare/v0.1.0...v0.1.1
            """);

        Assert.Equal(NoteBlockKind.Bullet, blocks[1].Kind);
        Assert.Contains(blocks[1].Spans, s => s.Url == "https://github.com/o/r/pull/1");
        Assert.Contains(blocks[2].Spans, s => s.Text == "docs" && s.Url == "https://example.com/docs");
        Assert.Contains(blocks[2].Spans, s => s.Italic && s.Text == "notes");
        Assert.Contains(blocks[3].Spans, s => s.Bold && s.Text == "Full Changelog");
        Assert.Contains(blocks[3].Spans, s => s.Url == "https://github.com/o/r/compare/v0.1.0...v0.1.1");
    }

    [Fact]
    public void Leaves_unsafe_links_and_odd_text_alone()
    {
        var spans = NotesMarkdown.Inline("Run [this](file:///C:/evil.exe) with snake_case_names and 2 * 3 * 4.");
        Assert.Contains(spans, s => s.Text == "this" && s.Url == null);
        Assert.Equal("Run this with snake_case_names and 2 * 3 * 4.", string.Concat(spans.Select(s => s.Text)));
        Assert.DoesNotContain(spans, s => s.Italic || s.Bold);
    }

    [Fact]
    public void Handles_numbered_lists_code_blocks_and_empty_input()
    {
        Assert.Empty(NotesMarkdown.Parse(null));
        var blocks = NotesMarkdown.Parse("1. First\n2. Second\n   continued\n\n```\ncode **here**\n```");
        Assert.Equal([NoteBlockKind.Numbered, NoteBlockKind.Numbered, NoteBlockKind.Code], blocks.Select(b => b.Kind));
        Assert.Equal(2, blocks[1].Number);
        Assert.Equal("Second continued", string.Concat(blocks[1].Spans.Select(s => s.Text)));
        Assert.Equal("code **here**", blocks[2].Text);
    }
}
