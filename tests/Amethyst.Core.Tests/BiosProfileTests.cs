using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Amethyst.Core.Bios;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Tests;

[Collection("registry")]
public class BiosProfileTests
{
    internal static KnownBiosSetting Rule(string id = "sample", string name = "sample setting", params string[] values) => new()
    {
        Id = id, Title = id, Category = "CPU", Relevance = BiosRelevance.Performance, Names = [name], Values = values.Length > 0 ? [.. values] : ["Enabled"], Policy = BiosPolicy.Eligible, Why = "w", Benefit = "b", Downside = "d", Confidence = "high", Source = "https://example.com/doc",
    };

    internal static BiosProfile Board(string id = "test.board", Action<BiosProfile>? edit = null)
    {
        var p = new BiosProfile { Id = id, Title = id, Author = "Test", Verification = BiosVerification.Documented, Match = new() { Makers = ["ASUS"], Models = ["TUF GAMING B650-PLUS WIFI"], Bios = ["3042"] }, Settings = [Rule()] };
        edit?.Invoke(p);
        return p;
    }

    internal static byte[] Bytes(object o) => JsonSerializer.SerializeToUtf8Bytes(o, Json.Options);

    private static BoardIdentity Asus(string bios = "3042") => BoardDetection.Identify(BoardDetectionTests.Am5(bios: bios));

    [Fact]
    public void Shipped_profiles_are_valid_and_name_no_board_nobody_tested()
    {
        Assert.Equal(5, BiosProfiles.BuiltIn.Count);
        foreach (var p in BiosProfiles.BuiltIn.Where(p => p.Id != BiosProfiles.GeneralId)) Assert.Empty(BiosProfiles.Validate(p));
        Assert.DoesNotContain(BiosProfiles.BuiltIn, p => p.Match.IsBoard || p.Verification == BiosVerification.Verified);
        Assert.All(BiosKnowledge.All, s => Assert.Contains(s.Category, BiosProfiles.Categories));
        Assert.All(BiosProfiles.BuiltIn.SelectMany(p => p.Settings), s => Assert.StartsWith("https://", s.Source));
    }

    [Fact]
    public void The_format_survives_a_round_trip()
    {
        var p = BiosProfiles.Parse(Bytes(Board()));
        Assert.Equal(("test.board", "ASUS", BiosPolicy.Eligible), (p.Id, p.Match.Makers[0], p.Settings[0].Policy));
    }

    [Theory]
    [InlineData("CPU Core Voltage", "1.2V")]
    [InlineData("DRAM Frequency", "DDR5-6000")]
    [InlineData("EXPO", "EXPO I")]
    [InlineData("Precision Boost Overdrive", "Enabled")]
    [InlineData("tCL", "Auto")]
    [InlineData("Load-Line Calibration", "Level 4")]
    public void No_profile_may_recommend_what_depends_on_the_part(string name, string value) =>
        Assert.Contains(BiosProfiles.Validate(Board(edit: p => p.Settings = [Rule("x-setting", name.ToLowerInvariant(), value)])), e => e.Contains("depends on the individual part"));

    public static TheoryData<string, Action<BiosProfile>> Broken => new()
    {
        { "turn off", p => p.Settings = [Rule("sb", "secure boot", "Disabled")] },
        { "policy \"review\"", p => p.Settings = [Rule("csm", "csm support", "Disabled")] },
        { "number or code", p => p.Settings[0].Values = ["01"] },
        { "https address", p => p.Settings[0].Source = "http://example.com" },
        { "aren't allowed here", p => p.Settings[0].Board = "(a+)+$" },
        { "which BIOS versions", p => p.Match.Bios = [] },
        { "exactly one maker", p => p.Match.Makers = [] },
        { "write Micro-Star International as MSI", p => p.Match.Makers = ["Micro-Star International"] },
        { "verified profile lists", p => p.Verification = BiosVerification.Verified },
        { "isn't a known chipset", p => p.Match.Chipsets = ["Z999"] },
        { "isn't a setting of this profile", p => p.Settings[0].Requires = ["nothing"] },
        { "listed 2 times", p => p.Settings.Add(Rule(name: "other name")) },
        { "belongs to two entries", p => p.Settings.Add(Rule("second")) },
        { "1 to 400", p => p.Settings = [] },
        { "wrong way round", p => { p.Match.BiosFrom = "3042"; p.Match.BiosTo = "1003"; } },
        { "Schema 2", p => p.Schema = 2 },
        { "id:", p => p.Id = "..\\..\\evil" },
        { "can't be null", p => p.Settings = null! },
        { "null entry", p => p.Settings[0].Names = null! },
        { "in hex", p => p.Settings[0].Tokens = [new() { HiiCrc32 = "zz", Token = "1", Offset = "1" }] },
    };

    [Theory]
    [MemberData(nameof(Broken), DisableDiscoveryEnumeration = true)]
    public void Mistakes_are_named(string expected, Action<BiosProfile> edit) => Assert.Contains(BiosProfiles.Validate(Board(edit: edit)), e => e.Contains(expected));

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"schema\":1,\"run\":\"cmd.exe\"}")]
    [InlineData("{\"schema\":1,")]
    [InlineData("not json")]
    public void Malformed_files_are_refused(string text) => Assert.Throws<InvalidDataException>(() => BiosProfiles.Parse(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Matching_prefers_the_closest()
    {
        var exact = Board("a.exact");
        var range = Board("b.range", p => p.Match = new() { Makers = ["ASUS"], Models = ["TUF GAMING B650-PLUS WIFI"], BiosFrom = "3000", BiosTo = "3099" });
        var family = Board("c.family", p => p.Match = new() { Makers = ["ASUS"], Models = ["TUF GAMING B650-PLUS WIFI"], BiosFamilies = ["30"] });
        var chipset = Board("d.chipset", p => p.Match = new() { Makers = ["ASUS"], Chipsets = ["B650"] });
        var platform = Board("e.platform", p => p.Match = new() { Platforms = ["AM5"] });
        var all = new[] { platform, chipset, family, range, exact }.Concat(BiosProfiles.BuiltIn.Where(p => p.Id == BiosProfiles.GeneralId)).ToList();
        Assert.All(all.Take(5), p => Assert.Empty(BiosProfiles.Validate(p)));
        Assert.Equal([BiosTier.BoardAndBios, BiosTier.BoardAndRange, BiosTier.BoardAndFamily, BiosTier.Chipset, BiosTier.Platform, BiosTier.General], BiosProfiles.Match(all, Asus()).Select(m => m.Tier));
        // Another BIOS version: no longer the exact one. One outside all of them: only the baselines.
        Assert.Equal("b.range", BiosProfiles.Match(all, Asus("3050"))[0].Profile.Id);
        Assert.Equal("d.chipset", BiosProfiles.Match(all, Asus("3200"))[0].Profile.Id);
        // A version that can't be compared doesn't fall into a range.
        Assert.Equal("d.chipset", BiosProfiles.Match(all, Asus("beta"))[0].Profile.Id);
        // Another maker, a sister board and another platform.
        Assert.Equal("e.platform", BiosProfiles.Match(all, BoardDetection.Identify(BoardDetectionTests.Am5("ASRock", "B650M Pro RS")))[0].Profile.Id);
        Assert.Equal("d.chipset", BiosProfiles.Match(all, BoardDetection.Identify(BoardDetectionTests.Am5(model: "TUF GAMING B650-PLUS")))[0].Profile.Id);
        Assert.Equal(BiosTier.General, Assert.Single(BiosProfiles.Match(all, BoardDetection.Identify(BoardDetectionTests.Z790()))).Tier);
        // The closest one's rule is used, whatever order they came in.
        Assert.Equal("a.exact", BiosProfiles.Merge(BiosProfiles.Match(all.Select(p => { foreach (var s in p.Settings) s.Profile = p; return p; }), Asus())).First(s => s.Id == "sample").Profile!.Id);
    }

    [Fact]
    public void An_unclear_board_gets_the_general_rules_only() =>
        Assert.Equal(BiosTier.General, Assert.Single(BiosProfiles.Match(BiosProfiles.BuiltIn, BoardDetection.Identify(BoardDetectionTests.Z790() with { IntelPci = ["7A06"] }))).Tier);

    [Fact]
    public void Coverage_says_when_a_board_has_no_profile()
    {
        var none = BiosProfiles.Coverage(BiosProfiles.Match(BiosProfiles.BuiltIn, Asus()), Asus());
        Assert.Equal(["None", "None", "Available", "Available"], none.Select(c => c.State));
        var some = BiosProfiles.Coverage(BiosProfiles.Match([Board()], Asus()), Asus());
        Assert.Equal("Documented", some[0].State);
    }

    // ---------- Package and community ----------

    private sealed class Key : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly string _old = BiosProfileStore.PublicKey;
        public Key() => BiosProfileStore.PublicKey = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
        public string Sign(byte[] data) => Convert.ToBase64String(_key.SignData(data, HashAlgorithmName.SHA256));
        public void Dispose() { BiosProfileStore.PublicKey = _old; _key.Dispose(); }
    }

    private static byte[] Package(int sequence, params BiosProfile[] profiles) => Bytes(new BiosProfilePackage { Sequence = sequence, Profiles = [.. profiles] });

    [Fact]
    public void Only_a_signed_package_is_installed_and_it_is_checked_again_when_read()
    {
        using var env = new TestEnv();
        var data = Package(3, Board());
        Assert.Throws<InvalidDataException>(() => BiosProfileStore.Install(data, "AAAA"));
        using var key = new Key();
        Assert.Throws<InvalidDataException>(() => BiosProfileStore.Install(data, "AAAA"));
        Assert.Throws<InvalidDataException>(() => BiosProfileStore.Install(data, key.Sign(Package(4, Board()))));
        Assert.NotNull(BiosProfileStore.Install(data, key.Sign(data)));
        var loaded = BiosProfiles.Load().Single(p => p.Id == "test.board");
        Assert.Equal((BiosProfileOrigin.Official, true), (loaded.Origin, loaded.Trusted));
        // Changed on disk afterwards: as good as not there.
        var path = Directory.EnumerateFiles(env.DataDir, BiosProfileStore.PackageName, SearchOption.AllDirectories).Single();
        File.WriteAllText(path, File.ReadAllText(path).Replace("https://example.com/doc", "https://example.com/bad"));
        Assert.Null(BiosProfileStore.Official());
        Assert.DoesNotContain(BiosProfiles.Load(), p => p.Id == "test.board");
    }

    [Fact]
    public void An_older_or_broken_package_is_refused_even_when_signed()
    {
        using var env = new TestEnv();
        using var key = new Key();
        void Install(byte[] d) => BiosProfileStore.Install(d, key.Sign(d));
        Install(Package(3, Board()));
        Assert.Null(BiosProfileStore.Install(Package(3, Board()), key.Sign(Package(3, Board()))));
        Assert.Contains("older", Assert.Throws<InvalidDataException>(() => Install(Package(2, Board()))).Message);
        Assert.Throws<InvalidDataException>(() => Install(Package(5, Board(edit: p => p.Settings[0].Names = ["vcore"]))));
        Assert.Throws<InvalidDataException>(() => Install(Package(5, Board(), Board())));
        Assert.Equal(3, BiosProfileStore.Official()!.Sequence);
    }

    [Fact]
    public async Task Without_a_signing_key_nothing_is_asked_online()
    {
        Assert.Equal("", AppInfo.BiosProfileSigningPublicKey);
        Assert.False(BiosProfileStore.CanUpdate);
        Assert.Null(await BiosProfileStore.UpdateAsync());
    }

    [Fact]
    public void A_community_profile_is_never_trusted_whatever_it_claims()
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.DataDir, "mine.json");
        File.WriteAllBytes(file, Bytes(Board(edit: p => { p.Verification = BiosVerification.Verified; p.Tests = [new() { Board = "b", Bios = "1", Date = "2026-01-01", Result = "ok" }]; })));
        Assert.True(BiosProfiles.LooksLikeProfile(file));
        BiosProfileStore.Import(file);
        var p = BiosProfiles.Load().Single(x => x.Id == "test.board");
        Assert.Equal((BiosProfileOrigin.Community, false, BiosVerification.Unverified), (p.Origin, p.Trusted, p.Verification));
        // It can't stand in for a checked rule, even as the closest match.
        var clash = Board("test.clash", x => x.Settings = [Rule("my-cppc", "cppc", "Disabled")]);
        File.WriteAllBytes(file, Bytes(clash));
        BiosProfileStore.Import(file);
        Assert.Equal("cppc", BiosProfiles.Merge(BiosProfiles.Match(BiosProfiles.Load(), Asus())).Single(s => s.Names.Contains("cppc")).Id);
        // Nor take the id of one.
        File.WriteAllBytes(file, Bytes(Board("amethyst.platform.amd-am5")));
        Assert.Throws<InvalidDataException>(() => BiosProfileStore.Import(file));
        BiosProfileStore.Remove("test.board");
        Assert.DoesNotContain(BiosProfiles.Load(), x => x.Id == "test.board");
    }

    [Fact]
    public void A_withdrawn_profile_is_gone_everywhere()
    {
        using var env = new TestEnv();
        using var key = new Key();
        var file = Path.Combine(env.DataDir, "mine.json");
        File.WriteAllBytes(file, Bytes(Board()));
        BiosProfileStore.Import(file);
        var data = Bytes(new BiosProfilePackage { Sequence = 1, Revoked = [new() { Id = "test.board", UpTo = 1, Reason = "wrong value" }, new() { Id = "amethyst.platform.intel-apo" }] });
        BiosProfileStore.Install(data, key.Sign(data));
        var ids = BiosProfiles.Load().Select(p => p.Id).ToList();
        Assert.DoesNotContain("test.board", ids);
        Assert.DoesNotContain("amethyst.platform.intel-apo", ids);
        Assert.Contains("wrong value", Assert.Throws<InvalidDataException>(() => BiosProfileStore.Import(file)).Message);
        File.WriteAllBytes(file, Bytes(Board(edit: p => p.Version = 2)));
        Assert.Equal(2, BiosProfileStore.Import(file).Version);
    }
}
