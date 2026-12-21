using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

[Collection("registry")]
public class AuditTests
{
    private static List<Tweak> Offered => DefinitionCatalog.LoadEmbedded().Categories.SelectMany(c => c.Tweaks).Where(t => !t.Retired).ToList();

    [Fact]
    public void Every_offered_tweak_is_audited_and_explained()
    {
        foreach (var t in Offered)
        {
            Assert.True(t.Audit is AuditClass.Verified or AuditClass.Situational or AuditClass.Unverified, t.Id);
            Assert.True(t.Technical.Length > 20 && t.Effect.Length > 10, t.Id);
        }
    }

    [Fact]
    public void Nothing_unverified_is_recommended() =>
        Assert.DoesNotContain(Offered, t => t.Audit == AuditClass.Unverified && t.Recommended == true);

    [Fact]
    public void Validation_rejects_unproven_recommendations_and_missing_explanations()
    {
        var t = new Tweak
        {
            Id = "x.y", Name = "n", Description = "d", Audit = AuditClass.Unverified, Recommended = true, Source = "http://example.com",
            Registry = [new RegistryChange { Path = @"HKCU\Software\X", Name = "V", Value = "1" }],
        };
        var placebo = new Tweak { Id = "x.z", Name = "n", Description = "d", Audit = AuditClass.Obsolete, Technical = "t", Effect = "e", Registry = t.Registry };
        var problems = DefinitionCatalog.Validate([new TweakCategory { SourceFile = "x.json", Tweaks = [t, placebo] }]);
        Assert.Contains(problems, p => p.Contains("unverified tweak cannot be recommended"));
        Assert.Contains(problems, p => p.Contains("missing 'technical'"));
        Assert.Contains(problems, p => p.Contains("missing 'effect'"));
        Assert.Contains(problems, p => p.Contains("https link"));
        Assert.Contains(problems, p => p.Contains("must be retired"));
    }

    /// <summary>A service the user has disabled already does more than "set to manual" asks for.</summary>
    [Theory]
    [InlineData("2", TweakStatus.NotApplied)]
    [InlineData("3", TweakStatus.Applied)]
    [InlineData("4", TweakStatus.Applied)]
    public void A_stricter_service_startup_counts_as_applied(string start, TweakStatus expected)
    {
        using var env = new TestEnv();
        var reg = new RegistryAccess();
        reg.Write(env.RegKey, "Start", "dword", start);
        var change = new ServiceChange { Name = "X", Startup = "manual", Default = "automatic" }.ToRegistryChange();
        change.Path = env.RegKey;
        Assert.Equal(expected, new TweakEngine(reg).Evaluate(new Tweak { Id = "s", Name = "s", Registry = [change] }).Status);
    }
}
