using Amethyst.Core.Search;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Library;

/// <summary>The Playbook's tweaks and tools as search entries: name, place, tags, technical names and Windows versions.</summary>
public static class LibrarySearch
{
    /// <summary>The target of every tweak and tool result; the item id says which.</summary>
    public const string Target = "library";
    public const int TweakBoost = 12, ToolBoost = 8, PageBoost = 10;

    public static IEnumerable<SearchEntry> Entries() =>
        LibraryCatalog.All.Where(e => e.Tweak is not { Retired: true }).Select(e =>
            new SearchEntry(e.Tool is { Kind: not ToolKind.Page } t ? $"{e.Breadcrumb} · {t.KindLabel}" : e.Breadcrumb, e.Name, e.Description, Target, e.Id,
                $"{string.Join(' ', e.Tags)} {string.Join(' ', e.Also.Select(a => Taxonomy.Breadcrumb(a)))} {e.TechnicalNames} {Versions(e.Tweak)}", e.Tweak != null ? TweakBoost : ToolBoost));

    private static string Versions(Tweak? t) => t == null ? "" : (t.MinBuild > 0 ? $"build {t.MinBuild} " : "") + (t.MaxBuild > 0 ? $"build {t.MaxBuild}" : "");
}
