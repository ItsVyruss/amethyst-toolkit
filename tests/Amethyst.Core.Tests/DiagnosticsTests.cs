using Amethyst.Core.Diagnostics;
using Amethyst.Core.Network;
using Amethyst.Core.Playbooks;

namespace Amethyst.Core.Tests;

[Collection("registry")]
public class DiagnosticsTests
{
    private static SystemSnapshot Snap(params Metric[] m) => new() { Id = "a", Name = "n", Windows = "W", UptimeMinutes = 60, Metrics = [.. m] };

    [Theory]
    [InlineData(100, 104, MetricBetter.Lower, MetricVerdict.WithinNoise)]
    [InlineData(100, 120, MetricBetter.Lower, MetricVerdict.Worse)]
    [InlineData(100, 80, MetricBetter.Lower, MetricVerdict.Better)]
    [InlineData(100, 80, MetricBetter.Higher, MetricVerdict.Worse)]
    [InlineData(100, 120, MetricBetter.Higher, MetricVerdict.Better)]
    public void A_difference_only_counts_when_it_is_larger_than_the_noise(double before, double after, MetricBetter better, MetricVerdict expected)
    {
        var c = Snapshots.Compare(Snap(new Metric("x", "X", "", before, better, 5)), Snap(new Metric("x", "X", "", after, better, 2)));
        Assert.Equal(expected, Assert.Single(c.Metrics).Verdict);
    }

    [Fact]
    public void Comparison_lists_changed_settings_and_warns_about_unfair_comparisons()
    {
        var a = Snap(); a.Config["Power plan"] = "Balanced"; a.Config["Same"] = "1"; a.UptimeMinutes = 2;
        var b = Snap(); b.Config["Power plan"] = "High"; b.Config["Same"] = "1"; b.Config["New"] = "x"; b.Windows = "W2";
        var c = Snapshots.Compare(a, b);
        Assert.Equal([("New", "Not present", "x"), ("Power plan", "Balanced", "High")], c.Config);
        Assert.Contains(c.Cautions, x => x.Contains("updated between"));
        Assert.Contains(c.Cautions, x => x.Contains("right after Windows started"));
        Assert.Contains("Power plan: Balanced -> High", Snapshots.Report(a, b));
    }

    [Fact]
    public async Task A_snapshot_measures_this_pc_and_is_stored()
    {
        using var env = new TestEnv();
        var s = await Snapshots.TakeAsync("Test", diskTest: true, cpuSampleMs: 200);
        Assert.InRange(s.Metrics.Single(m => m.Key == "cpu").Value, 0, 100);
        Assert.True(s.Metrics.Single(m => m.Key == "memory").Value > 500);
        Assert.True(s.Metrics.Single(m => m.Key == "services").Value > 10);
        Assert.Contains("Power plan", s.Config.Keys);
        Assert.True(s.Metrics.Any(m => m.Key == "diskRead") || s.Notes.Any(n => n.Contains("drive test")));
        Assert.Equal(s.Id, Assert.Single(Snapshots.All()).Id);
        Snapshots.Delete(s.Id);
        Assert.Empty(Snapshots.All());
        Assert.Throws<ArgumentException>(() => Snapshots.Delete(@"..\x"));
    }

    [Fact]
    public void Low_drive_space_is_flagged()
    {
        Assert.Equal(HealthLevel.Warning, HealthChecks.DriveSpace(5L << 30, 500L << 30).Level);
        Assert.Equal(HealthLevel.Ok, HealthChecks.DriveSpace(100L << 30, 500L << 30).Level);
        // Other drives and the system disk are added only when there is something to say about them.
        Assert.Equal(["Free space", "Restart", "System Protection"], HealthChecks.Read().Select(c => c.Title).Where(t => t != "System disk" && !t.StartsWith("Drive ")));
    }

    [Theory]
    [InlineData("on", false, true)]
    [InlineData("off", true, false)]
    [InlineData("auto", true, true)]
    [InlineData("auto", false, false)]
    public void Gaming_mode_follows_the_setting_then_the_screen(string setting, bool fullScreen, bool expected)
    {
        var old = AppSettings.Current.GamingMode;
        try
        {
            AppSettings.Current.GamingMode = setting;
            QuietMode.FullScreenOverride = () => fullScreen;
            Assert.Equal(expected, QuietMode.Active);
        }
        finally { AppSettings.Current.GamingMode = old; QuietMode.FullScreenOverride = null; }
    }

    [Fact]
    public void Dns_cache_output_is_parsed()
    {
        var list = DnsCache.Parse("""[{"n":"b.example","t":28,"d":"::1","l":30,"s":0},{"n":"a.example","t":1,"d":"","l":-1,"s":9003}]""");
        Assert.Equal(("a.example", "A", false, 0), (list[0].Name, list[0].Type, list[0].Found, list[0].SecondsLeft));
        Assert.Equal("AAAA", list[1].Type);
        Assert.Empty(DnsCache.Parse(""));
        Assert.Empty(DnsCache.Parse("[]"));
    }

    [Fact]
    public void Network_profiles_round_trip_and_reject_settings_they_cannot_hold()
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.DataDir, "net.json");
        void Write(NetTarget t) => Amethyst.Core.Infrastructure.Json.Save(file, new CustomProfile { Saved = DateTime.Now, Values = [new CustomValue { Target = t, Title = "x", Value = "1" }] });
        Write(new NetTarget(NetSettingKind.TcpGlobal, "ecn"));
        Assert.Equal("ecn", Assert.Single(NetworkProfiles.ImportCustom(file).Values).Target.Key);
        foreach (var bad in new[] { new NetTarget(NetSettingKind.Dns, "dns", Guid.NewGuid().ToString()), new NetTarget(NetSettingKind.TcpGlobal, "ecn", "x"), new NetTarget(NetSettingKind.AdapterProperty, "*RSS") })
        {
            Write(bad);
            Assert.Throws<InvalidDataException>(() => NetworkProfiles.ImportCustom(file));
        }
        foreach (var text in new[] { "", "{}", "[1]", "{\"values\":[null]}" })
        {
            File.WriteAllText(file, text);
            Assert.Throws<InvalidDataException>(() => NetworkProfiles.ImportCustom(file));
        }
    }

    [Theory]
    [InlineData("www.example.com", true)]
    [InlineData("1.1.1.1", true)]
    [InlineData("::1", true)]
    [InlineData("", false)]
    [InlineData("https://example.com/", false)]
    [InlineData("a b; calc", false)]
    public void Trace_targets_are_checked(string host, bool ok) => Assert.Equal(ok, RouteTrace.Validate(host) == null);

    [Fact]
    public async Task Trace_reaches_this_pc_in_one_hop()
    {
        var hops = await RouteTrace.RunAsync("127.0.0.1", probes: 1);
        Assert.True(Assert.Single(hops).IsTarget);
        Assert.StartsWith("Reached", RouteTrace.Summary(hops, "127.0.0.1"));
    }

    [Theory]
    [InlineData(2, long.MaxValue, "far more files")]
    [InlineData(1000, 10, "far more data")]
    public void An_oversized_playbook_is_refused_and_the_old_copy_stays(int entries, long bytes, string expected)
    {
        using var env = new TestEnv();
        var apbx = PlaybookTests.Pack(PlaybookTests.MakePlaybook(Path.Combine(env.DataDir, "src"), "1", env.RegKey), Path.Combine(env.DataDir, "big.apbx"), encryptHeaders: true);
        var dest = Path.Combine(env.DataDir, "dest");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "keep.txt"), "old");
        Assert.Contains(expected, Assert.Throws<InvalidDataException>(() => ApbxArchive.Extract(apbx, dest, entries, bytes)).Message);
        Assert.Equal("old", File.ReadAllText(Path.Combine(dest, "keep.txt")));
        Assert.Empty(Directory.EnumerateDirectories(env.DataDir, "*.unpacking-*"));
    }

    [Fact]
    public void Damaged_playbooks_are_refused_with_a_clear_message()
    {
        using var env = new TestEnv();
        var good = File.ReadAllBytes(PlaybookTests.Pack(PlaybookTests.MakePlaybook(Path.Combine(env.DataDir, "src"), "1", env.RegKey), Path.Combine(env.DataDir, "ok.apbx"), encryptHeaders: true));
        var flipped = good.ToArray();
        for (var i = 40; i < flipped.Length; i += 7) flipped[i] ^= 0xFF;
        foreach (var bad in new[] { [], good[..(good.Length / 2)], flipped, new byte[4096] })
        {
            var file = Path.Combine(env.DataDir, "bad.apbx");
            File.WriteAllBytes(file, bad);
            Assert.Throws<InvalidDataException>(() => ApbxArchive.Extract(file, Path.Combine(env.DataDir, "out")));
            Assert.False(Directory.Exists(Path.Combine(env.DataDir, "out")));
        }
    }
}
