using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

public class DefinitionTests
{
    [Fact]
    public void Embedded_definitions_load_without_problems()
    {
        var catalog = DefinitionCatalog.LoadEmbedded();
        Assert.Empty(catalog.Problems);
        Assert.Contains(catalog.Categories, c => c.Id == "privacy");
        Assert.Contains(catalog.Categories, c => c.Id == "brave" && c.App != null);
        Assert.True(catalog.Categories.Sum(c => c.Tweaks.Count) > 40);
    }

    [Fact]
    public void Every_toggle_has_impact_and_valid_paths()
    {
        foreach (var t in DefinitionCatalog.LoadEmbedded().Categories.SelectMany(c => c.Tweaks))
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Impact), t.Id + " has no impact text");
            foreach (var r in t.AllRegistryChanges()) Registry.RegistryLocation.Parse(r.Path);
        }
    }

    [Fact]
    public void Validation_catches_common_mistakes()
    {
        var bad = new TweakCategory
        {
            SourceFile = "bad.json",
            Tweaks =
            [
                new Tweak { Id = "x", Name = "X", Description = "d", Registry = [new RegistryChange { Path = "HKXX\\Foo", Name = "a", Value = "1" }] },
                new Tweak { Id = "x", Name = "", Description = "d", Registry = [new RegistryChange { Path = "HKCU\\Foo", Name = "a", Value = "1", Default = "1" }] },
                new Tweak { Id = "y", Name = "Y", Description = "d", Kind = TweakKind.Action },
            ],
        };
        var problems = DefinitionCatalog.Validate([bad]);
        Assert.Contains(problems, p => p.Contains("Unknown registry root"));
        Assert.Contains(problems, p => p.Contains("duplicate id"));
        Assert.Contains(problems, p => p.Contains("missing name"));
        Assert.Contains(problems, p => p.Contains("equals its default"));
        Assert.Contains(problems, p => p.Contains("action needs steps"));
    }
}
