using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

/// <summary>Tweaks removed from the Optimization tab stay in the catalog only so PCs that have them can undo them.</summary>
[Collection("registry")]
public class RetiredTweakTests
{
    private static readonly string[] RetiredIds =
    [
        "performance.startup-delay", "performance.sysmain", "performance.retail-demo", "performance.fax",
        "gaming.game-mode", "gaming.game-dvr", "gaming.system-responsiveness", "gaming.games-priority", "gaming.fso",
        "network.throttling-index", "network.wifi-sense",
        "updates.no-auto-restart", "performance.maps-broker",
        "gaming.hags", "performance.search-indexing",
    ];

    [Fact]
    public void Retired_tweaks_are_marked_explained_and_never_recommended()
    {
        var catalog = DefinitionCatalog.LoadEmbedded();
        var retired = catalog.Categories.SelectMany(c => c.Tweaks).Where(t => t.Retired).Select(t => t.Id).Order().ToList();
        Assert.Equal(RetiredIds.Order(), retired);
        foreach (var id in RetiredIds)
        {
            var t = catalog.Find(id)!;
            Assert.False(string.IsNullOrWhiteSpace(t.RetiredReason), id);
            Assert.NotEqual(true, t.Recommended);
            Assert.Equal(TweakKind.Toggle, t.Kind);
        }
    }

    [Fact]
    public void Validation_rejects_retired_without_reason_recommended_or_in_a_preset()
    {
        var t = new Tweak { Id = "x.old", Name = "Old", Description = "d", Retired = true, Recommended = true,
            Registry = [new RegistryChange { Path = @"HKCU\Software\X", Name = "V", Value = "1" }] };
        var cat = new TweakCategory { Id = "x", SourceFile = "x.json", Tweaks = [t], Presets = [new Preset { Id = "p", Tweaks = ["x.old"] }] };
        var problems = DefinitionCatalog.Validate([cat]);
        Assert.Contains(problems, p => p.Contains("needs a retiredReason"));
        Assert.Contains(problems, p => p.Contains("cannot be recommended"));
        Assert.Contains(problems, p => p.Contains("lists retired tweak"));
    }

    [Fact]
    public void A_retired_tweak_is_never_applied_but_its_backup_can_still_be_undone()
    {
        using var env = new TestEnv();
        var reg = new RegistryAccess();
        reg.Write(env.RegKey, "Value", "dword", "20");
        var tweak = new Tweak
        {
            Id = "test.retired", Name = "Old tweak",
            Registry = [new RegistryChange { Path = env.RegKey, Name = "Value", Type = "dword", Value = "10", Default = "20" }],
        };
        var engine = new TweakEngine(reg);

        // Applied by an older Amethyst while it was still offered.
        Assert.True(engine.Apply(tweak).Success);
        tweak.Retired = true;
        tweak.RetiredReason = "No measured benefit.";

        // Re-applying is refused and changes nothing; the original stays in the backup.
        reg.Write(env.RegKey, "Value", "dword", "20");
        var again = engine.Apply(tweak);
        Assert.False(again.Success);
        Assert.Contains("can only be undone", again.Message);
        Assert.Equal("20", reg.Read(env.RegKey, "Value").Data);

        reg.Write(env.RegKey, "Value", "dword", "10");
        Assert.Equal(TweakStatus.Applied, engine.Evaluate(tweak).Status);
        var undo = engine.Undo(tweak);
        Assert.True(undo.Success, undo.Message);
        Assert.Equal("20", reg.Read(env.RegKey, "Value").Data);
        Assert.Null(BackupStore.Get("test.retired"));
    }
}
