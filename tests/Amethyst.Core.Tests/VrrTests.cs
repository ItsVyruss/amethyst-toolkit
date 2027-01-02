using System.Text;
using System.Text.Json;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;
using Amethyst.Core.Vrr;

namespace Amethyst.Core.Tests;

/// <summary>A made-up PC. No registry, driver, graphics card or display of the PC running the tests is touched.</summary>
internal sealed class FakeVrrPc : IVrrSystem
{
    public const string Class = @"HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\";
    public const string Card = @"PCI\VEN_10DE&DEV_2C05&SUBSYS_00000000&REV_A1\4&1&0&0008";
    public const string Key = Class + "0001";

    public List<PnpAdapter> Pnp = [new(Card, "NVIDIA Test Card", "{4d36e968-e325-11ce-bfc1-08002be10318}\\0001", 1, 0, true)];
    public List<NvapiGpu> Nvapi = [new("GeForce Test", 1, 0)];
    public string? RunningDriver;
    public List<VrrDisplay> Screens = [new("Test OLED", Card, "DisplayPort", 240, 240) { Primary = true, MinHz = 48 }];
    /// <summary>key → value name → (kind, data). Names ignore case, as in the registry.</summary>
    public Dictionary<string, Dictionary<string, (string Kind, string Data)>> Reg = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string>? InDriver = [.. VrrCatalog.ValueNames];
    public List<string> Log = [];
    public string? FailWrite, IgnoreWrite, FailRead;
    public Func<int, AdapterRestart> OnRestart = _ => new(true, "");
    public Func<int, bool> RunsAfter = _ => true;
    public int Restarts;
    public Action? BeforeFirstWrite;

    public FakeVrrPc(string driver = "32.0.16.2112") => AddKey(Key, "PCI\\VEN_10DE&DEV_2C05", driver);

    public void AddKey(string key, string device, string driver) =>
        Reg[key] = new(StringComparer.OrdinalIgnoreCase) { ["MatchingDeviceId"] = ("string", device), ["DriverVersion"] = ("string", driver), ["Unrelated"] = ("dword", "7") };

    public void Put(string name, uint value) => Reg[Key][name] = ("dword", value.ToString());
    public uint? Get(string name) => Reg[Key].TryGetValue(name, out var v) ? uint.Parse(v.Data) : null;
    public int Writes => Log.Count;

    public IReadOnlyList<PnpAdapter> Adapters() => Pnp;
    public IReadOnlyList<NvapiGpu> NvapiGpus() => Nvapi;
    public string? NvapiDriverVersion() => RunningDriver;
    public IReadOnlyList<VrrDisplay> Displays() => Screens;
    public bool KeyExists(string path) => Reg.ContainsKey(path);

    public RegistrySnapshot Read(string path, string name)
    {
        if (name == FailRead) throw new UnauthorizedAccessException();
        return Reg.TryGetValue(path, out var k) && k.TryGetValue(name, out var v) ? new() { Path = path, Name = name, Existed = true, Kind = v.Kind, Data = v.Data } : new() { Path = path, Name = name };
    }

    private bool Change(string what, string name)
    {
        BeforeFirstWrite?.Invoke();
        BeforeFirstWrite = null;
        if (name == FailWrite) throw new UnauthorizedAccessException();
        Log.Add(what + " " + name);
        return name != IgnoreWrite;
    }

    public void WriteNumber(string path, string name, uint value) { if (Change("write", name)) Reg[path][name] = ("dword", value.ToString()); }
    public void Delete(string path, string name) { if (Change("delete", name)) Reg[path].Remove(name); }
    public void Restore(RegistrySnapshot b) { if (Change("restore", b.Name)) Reg[b.Path][b.Name] = (b.Kind!, b.Data!); }

    public IReadOnlySet<string>? DriverContains(IReadOnlyCollection<string> names, string driverVersion, out string? problem)
    {
        problem = InDriver == null ? "No file." : null;
        return InDriver;
    }

    public Task<AdapterRestart> RestartAdapterAsync(string instanceId, CancellationToken ct) { Log.Add("restart"); return Task.FromResult(OnRestart(++Restarts)); }
    public bool IsRunning(string instanceId) => RunsAfter(Restarts);
    public Task Delay(TimeSpan time, CancellationToken ct) => Task.CompletedTask;
}

[Collection("registry")]
public class VrrTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "amethyst-tests", Guid.NewGuid().ToString("N"));
    private const string Lfc = FrameSplit.ValueName;

    public VrrTests() => AppPaths.OverrideDataRoot(_data);

    public void Dispose() { try { Directory.Delete(_data, true); } catch (IOException) { } }

    private static VrrSetting S(string id) => VrrCatalog.Find(id);
    private static VrrApplyJob Job(params VrrChange[] changes) => new() { Title = "Test", GpuInstanceId = FakeVrrPc.Card, DriverVersion = "621.12", Changes = [.. changes] };
    private static readonly VrrChange ToLowest = new(Lfc, null, FrameSplit.LowestMultiplier.Raw);

    private static async Task Refused(FakeVrrPc pc, OperationJob job, string why)
    {
        var ex = await Assert.ThrowsAsync<VrrRefusedException>(() => job is VrrApplyJob a ? VrrApplier.ApplyAsync(pc, a) : VrrApplier.RestoreAsync(pc, (VrrRestoreJob)job));
        Assert.Contains(why, ex.Message);
        Assert.Equal(0, pc.Writes);
    }

    // ---- Finding the card ----

    [Fact]
    public void The_card_is_matched_to_the_key_windows_gives_it_not_to_0000()
    {
        var pc = new FakeVrrPc();
        pc.AddKey(FakeVrrPc.Class + "0000", "PCI\\VEN_8086", "31.0.101.1");
        pc.Pnp.Insert(0, new(@"PCI\VEN_8086&DEV_1\3&1", "Intel Graphics", "{4d36e968-e325-11ce-bfc1-08002be10318}\\0000", 0, 2, true));
        var g = Assert.Single(VrrAdapters.Find(pc));
        Assert.Equal((FakeVrrPc.Key, "621.12", "GeForce Test", true, null), (g.KeyPath, g.DriverVersion, g.Name, g.ConfirmedByNvapi, g.Problem));
    }

    [Theory]
    [InlineData(@"PCI\VEN_1002&DEV_744C\1")]
    [InlineData(@"PCI\VEN_8086&DEV_A780\1")]
    public async Task Pcs_without_an_nvidia_card_get_nothing(string id)
    {
        var pc = new FakeVrrPc { Nvapi = [] };
        pc.Pnp = [pc.Pnp[0] with { InstanceId = id }];
        Assert.Empty(VrrState.Load(pc).Gpus);
        await Refused(pc, Job(ToLowest), "isn't in the PC");
    }

    [Fact]
    public async Task Two_cards_are_told_apart_and_only_the_chosen_one_is_written()
    {
        var pc = new FakeVrrPc();
        const string second = @"PCI\VEN_10DE&DEV_1E07\4&2", key2 = FakeVrrPc.Class + "0003";
        pc.Pnp.Add(new(second, "NVIDIA Second", "{4d36e968-e325-11ce-bfc1-08002be10318}\\0003", 5, 0, true));
        pc.Nvapi.Insert(0, new("GeForce Second", 5, 0));
        pc.AddKey(key2, "PCI\\VEN_10DE&DEV_1E07", "32.0.16.2112");
        pc.Screens.Add(new("Second screen", second, "HDMI", 60, 60));
        pc.Screens.Add(new("Laptop panel", @"PCI\VEN_8086\1", "Built-in (eDP)", 60, 60));
        var state = VrrState.Load(pc);
        Assert.Equal([("GeForce Test", "Test OLED"), ("GeForce Second", "Second screen")], state.Gpus.Select(g => (g.Gpu.Name, g.Displays.Single().Name)));
        Assert.Equal("Laptop panel", Assert.Single(state.OtherDisplays).Name);

        var job = Job(ToLowest);
        job.GpuInstanceId = second;
        await VrrApplier.ApplyAsync(pc, job);
        Assert.Null(pc.Get(Lfc));
        Assert.True(pc.Reg[key2].ContainsKey(Lfc));
    }

    [Fact]
    public async Task A_key_that_cant_be_trusted_blocks_changes()
    {
        var pc = new FakeVrrPc();
        pc.Reg[FakeVrrPc.Key]["MatchingDeviceId"] = ("string", "PCI\\VEN_1002&DEV_1");
        await Refused(pc, Job(ToLowest), "another device");
        pc = new();
        pc.Pnp.Add(pc.Pnp[0] with { InstanceId = @"PCI\VEN_10DE&DEV_9\9", Bus = 9 });
        await Refused(pc, Job(ToLowest), "same driver key");
        pc = new();
        pc.Reg.Clear();
        await Refused(pc, Job(ToLowest), "doesn't exist");
        pc = new();
        pc.Pnp[0] = pc.Pnp[0] with { DriverKey = "" };
        await Refused(pc, Job(ToLowest), "driver key");
        await Refused(new FakeVrrPc { RunningDriver = "617.14" }, Job(ToLowest), "Restart the PC first");
        pc = new();
        pc.Pnp[0] = pc.Pnp[0] with { Running = false };
        await Refused(pc, Job(ToLowest), "turned off");
    }

    [Theory]
    [InlineData(FakeVrrPc.Key, true)]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", false)]
    [InlineData(FakeVrrPc.Key + @"\Sub", false)]
    [InlineData(FakeVrrPc.Class + @"..\0001", false)]
    [InlineData(FakeVrrPc.Key + "\n", false)]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\0001", false)]
    [InlineData(@"HKCU\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0001", false)]
    public void Only_a_display_adapters_own_key_is_accepted(string path, bool ok)
    {
        Assert.Equal(ok, VrrAdapters.IsAdapterKey(path));
        // The guard in front of the real registry, without reaching it.
        if (ok) { WindowsVrrSystem.Guard(path, Lfc); Assert.Throws<InvalidOperationException>(() => WindowsVrrSystem.Guard(path, "DriverVersion")); }
        else Assert.Throws<InvalidOperationException>(() => WindowsVrrSystem.Guard(path, Lfc));
    }

    // ---- Settings ----

    [Fact]
    public void The_catalog_is_consistent()
    {
        Assert.Equal(VrrCatalog.All.Count, VrrCatalog.All.Select(s => s.Id).Distinct().Count());
        foreach (var s in VrrCatalog.All)
        {
            Assert.True(s.Effect.Length > 20 && s.SideEffect.Length > 10 && s.Confidence is "high" or "medium" or "low", s.Id);
            if (s.Default is { } d && s.Mask == 0) Assert.Null(VrrCatalog.Problem(s.ValueName, null, d));
            if (s.Editor == VrrEditor.Choice) Assert.Contains(s.Options, o => o.Value == s.Default);
            Assert.True(s.Default != null || s.DefaultNote != null, s.Id);
            Assert.True(s.Section != VrrSection.Experimental || s.Risk == VrrRisk.Experimental, s.Id);
        }
        var shared = VrrCatalog.For("enableAdaptiveSync");
        Assert.Equal(0x17u, shared.Aggregate(0u, (m, s) => m | s.Mask));
        Assert.Equal(3, shared.Sum(s => System.Numerics.BitOperations.PopCount(s.Mask)) - 1); // none overlap
    }

    [Theory]
    [InlineData("vrrDecayCoefficient", 0u)]
    [InlineData("vrrDecayCoefficient", 101u)]
    [InlineData("anomalousFrametimeDetectionCooldown", 0u)]
    [InlineData("vrrMaxRRx1k", 240u)]
    [InlineData("vrrSmartDetection", 1u)]
    [InlineData("VRRAlwaysOn", 2u)]
    [InlineData("enableAdaptiveSync", 0x37u)]
    [InlineData(Lfc, 0u)]
    [InlineData(Lfc, 0x800000FFu)]
    [InlineData("ImagePath", 1u)]
    public async Task Values_outside_the_list_are_refused(string name, uint value)
    {
        Assert.NotNull(VrrCatalog.Problem(name, null, value));
        var pc = new FakeVrrPc();
        await Assert.ThrowsAsync<VrrRefusedException>(() => VrrApplier.ApplyAsync(pc, Job(ToLowest, new(name == Lfc ? "vrrMonAdj" : name, null, name == Lfc ? 101 : value))));
        Assert.Equal(0, pc.Writes);
    }

    [Fact]
    public void Stored_values_are_read_the_way_the_driver_reads_them()
    {
        static VrrStored R(string kind, string data) => VrrStored.From(new() { Existed = true, Kind = kind, Data = data });
        Assert.Equal(new(0x80010055), R("dword", "2147549269"));
        Assert.Equal(new(0x80010055), R("binary", "55000180")); // four bytes, lowest first
        Assert.True(R("string", "1").Foreign);
        Assert.True(R("binary", "5500").Foreign);
        Assert.Equal(new(null), VrrStored.From(new()));
    }

    [Fact]
    public void A_plan_previews_resets_and_forgets_changes_that_cancel_out()
    {
        var plan = new VrrPlan(new Dictionary<string, VrrStored> { ["vrrMonAdj"] = new(80), ["VRRAlwaysOn"] = new(0), ["vrrEntropyMax"] = new(null, true) });
        Assert.Null(plan.Set(S("lfc.mode"), FrameSplit.LowestMultiplier.Raw));
        Assert.Null(plan.Set(S("limit.max"), 200_000));
        var rows = plan.Preview(VrrCompatibility.Evaluate("617.14", new HashSet<string> { Lfc }));
        Assert.Equal(("NVIDIA default", "Lowest multiplier", "NVIDIA default", VrrSupport.Untested), (rows[0].Current, rows[0].Proposed, rows[0].Default, rows[0].Support));
        Assert.Equal(("No limit", "200 Hz", VrrSupport.NotRecognised), (rows[1].Current, rows[1].Proposed, rows[1].Support));
        Assert.Contains("not set → 0x80010055", rows[0].Registry);

        plan.Set(S("lfc.mode"), FrameSplit.DriverDefault.Raw);
        plan.Set(S("limit.max"), 0);
        Assert.True(plan.IsEmpty);

        plan.Reset(S("smooth.strength"));
        Assert.Equal([new VrrChange("vrrMonAdj", 80, null)], plan.Changes());
        plan.Clear();
        plan.Reset(S("vrr.always")); // stored as 0, which is also the default: still removed
        Assert.Equal([new VrrChange("VRRAlwaysOn", 0, null)], plan.Changes());
        Assert.Equal(1, plan.Count);
        plan.Clear();
        Assert.NotNull(plan.Set(S("smart.ceiling"), 500)); // not a number the driver reads: left alone
        Assert.NotNull(plan.Set(S("lfc.decay"), 0));
        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void Choices_survive_a_re_read_unless_the_value_changed()
    {
        var plan = new VrrPlan(new Dictionary<string, VrrStored> { ["vrrMonAdj"] = new(80) });
        plan.Set(S("smooth.strength"), 60);
        plan.Set(S("vrr.always"), 1);
        var fresh = new VrrPlan(new Dictionary<string, VrrStored> { ["vrrMonAdj"] = new(70) });
        fresh.TakeOver(plan);
        Assert.Equal([new VrrChange("VRRAlwaysOn", null, 1)], fresh.Changes());
    }

    [Fact]
    public void Switches_that_share_a_value_keep_each_others_bits_and_unknown_ones()
    {
        var plan = new VrrPlan(new Dictionary<string, VrrStored> { ["enableAdaptiveSync"] = new(0x57) });
        Assert.Null(plan.Set(S("detect.hdmi"), 0));
        Assert.Null(plan.Set(S("detect.multi"), 0));
        Assert.Equal([new VrrChange("enableAdaptiveSync", 0x57, 0x43)], plan.Changes());
        Assert.Equal(2, plan.Count);
        plan.Reset(S("detect.hdmi"));
        Assert.Equal(0x53u, plan.Changes().Single().To);
        plan.Set(S("detect.multi"), 4);
        Assert.True(plan.IsEmpty);

        plan = new(new Dictionary<string, VrrStored>());
        plan.Set(S("detect.dp"), 0);
        Assert.Equal(0x14u, plan.Changes().Single().To);
        plan.Set(S("detect.dp"), 3);
        Assert.True(plan.IsEmpty);
    }

    // ---- Frame doubling ----

    /// <summary>The thresholds published for a 48 Hz minimum in the analysis this is based on.</summary>
    [Theory]
    [InlineData(120, 50.0, 52.8)]
    [InlineData(144, 52.5, 55.5)]
    [InlineData(240, 58.4, 61.6)]
    [InlineData(360, 61.8, 65.2)]
    public void Default_thresholds_match_the_published_ones(double max, double on, double off)
    {
        var t = LfcModel.Doubling(new(48, max), FrameSplit.DriverDefault)!;
        Assert.Equal(on, t.StartsBelow, 0.1);
        Assert.Equal(off, t.EndsAbove, 0.1);
    }

    [Fact]
    public void Formula_and_step_by_step_choice_agree()
    {
        foreach (var max in new double[] { 100, 120, 144, 240, 360, 480 })
            foreach (var rule in new[] { FrameSplit.DriverDefault, FrameSplit.LowestMultiplier, FrameSplit.WithHold(0), FrameSplit.WithHold(50), FrameSplit.WithHold(100), new(0x80020055) })
            {
                var range = new VrrRange(48, max);
                var t = LfcModel.Doubling(range, rule)!;
                Assert.Equal(1, LfcModel.Multiplier(t.StartsBelow + 0.05, 1, range, rule));
                Assert.Equal(2, LfcModel.Multiplier(t.StartsBelow - 0.05, 1, range, rule));
                Assert.Equal(2, LfcModel.Multiplier(t.EndsAbove - 0.05, 2, range, rule));
                Assert.Equal(1, LfcModel.Multiplier(t.EndsAbove + 0.05, 2, range, rule));
            }
    }

    [Fact]
    public void The_lowest_multiplier_waits_for_the_displays_minimum()
    {
        var range = new VrrRange(48, 360);
        Assert.Equal((2, 1), (LfcModel.Multiplier(55, 1, range, FrameSplit.DriverDefault), LfcModel.Multiplier(55, 1, range, FrameSplit.LowestMultiplier)));
        Assert.Equal((3, 2), (LfcModel.Multiplier(30, 1, range, FrameSplit.DriverDefault), LfcModel.Multiplier(30, 1, range, FrameSplit.LowestMultiplier)));
        var t = LfcModel.Doubling(range, FrameSplit.LowestMultiplier)!;
        Assert.True(t.SinglePoint);
        Assert.Equal(48, t.StartsBelow, 6);
        // No room to double in, and nonsense, never throw.
        Assert.Null(LfcModel.Doubling(new(48, 75), FrameSplit.DriverDefault));
        Assert.Null(LfcModel.Doubling(new(100, 50), FrameSplit.DriverDefault));
        Assert.Equal(1, LfcModel.Multiplier(0, 1, range, FrameSplit.DriverDefault));
        Assert.Equal(1, LfcModel.Multiplier(45, 1, new(48, 75), FrameSplit.DriverDefault));
    }

    // ---- Driver compatibility ----

    [Fact]
    public async Task Only_settings_the_driver_knows_are_written_and_untested_ones_need_consent()
    {
        var pc = new FakeVrrPc("32.0.16.1714") { InDriver = [Lfc] };
        var job = Job(ToLowest);
        await Refused(pc, job, "driver changed");
        job.DriverVersion = "617.14";
        await Refused(pc, job, "wasn't accepted");
        job.AcceptUntested = true;
        job.Changes.Add(new("vrrMonAdj", null, 60));
        await Refused(pc, job, "not in this driver");
        pc.InDriver = null;
        await Refused(pc, job, "can't be checked");
        Assert.False(VrrState.Load(pc).Gpus[0].CanChange);
        pc.InDriver = [Lfc];
        job.Changes.RemoveAt(1);
        await VrrApplier.ApplyAsync(pc, job);
        Assert.Equal(0x80010055u, pc.Get(Lfc));
        // Going back to the default is always possible, even when the next driver no longer knows the setting.
        pc.InDriver = [];
        var reset = Job(new VrrChange(Lfc, 0x80010055, null));
        reset.DriverVersion = "617.14";
        await VrrApplier.ApplyAsync(pc, reset);
        Assert.Null(pc.Get(Lfc));
    }

    [Fact]
    public async Task A_driver_update_is_noticed_until_acknowledged_and_lost_values_are_listed()
    {
        var pc = new FakeVrrPc();
        Assert.Null(VrrState.Load(pc).Gpus[0].PreviousDriver);
        await VrrApplier.ApplyAsync(pc, Job(ToLowest));
        Assert.True(VrrState.Load(pc).Gpus[0].Tracked.Single().InPlace);
        pc.AddKey(FakeVrrPc.Key, "PCI\\VEN_10DE", "32.0.16.3001"); // a clean install: new version, values gone
        var g = VrrState.Load(pc).Gpus[0];
        Assert.Equal(("621.12", VrrSupport.Untested), (g.PreviousDriver, g.Compatibility.Of(Lfc)));
        Assert.Equal((false, 0x80010055u, null), (g.Tracked[0].InPlace, g.Tracked[0].LastSet, g.Tracked[0].Now));
        Assert.Equal("621.12", VrrState.Load(pc).Gpus[0].PreviousDriver);
        VrrStore.AcknowledgeDriver(FakeVrrPc.Card, "630.01");
        Assert.Null(VrrState.Load(pc).Gpus[0].PreviousDriver);
    }

    /// <summary>Real drivers pad between strings with 0xCC, so the byte before a name isn't always zero.</summary>
    [Fact]
    public void Names_are_found_whole_in_a_driver_file_whatever_surrounds_them()
    {
        var file = new List<byte> { 0xCC, 0xCC };
        void Wide(string s, byte pad = 0xCC) { file.AddRange(Encoding.Unicode.GetBytes(s + "\0")); file.AddRange([pad, pad, pad, pad]); }
        void Narrow(string s) { file.AddRange(Encoding.ASCII.GetBytes(s + "\0")); file.AddRange([0xCC, 0xCC, 0xCC]); }
        Wide("alphaSetting");
        Wide("betaSetting", 0);
        Wide("xgammaSetting");
        Wide("deltaSettingExtra");
        Narrow("RmEpsilon");
        Narrow("SetRmZeta");
        string[] names = ["alphaSetting", "betaSetting", "gammaSetting", "deltaSetting", "RmEpsilon", "RmZeta", "etaSetting"];
        foreach (var block in new[] { 1, 61, 64, 90, 4096 }) // names split across reads at every kind of place
            Assert.Equal(["RmEpsilon", "alphaSetting", "betaSetting"], DriverNames.Find(new MemoryStream(file.ToArray()), names, block).Order(StringComparer.Ordinal));
        Assert.Empty(DriverNames.Find(new MemoryStream(), names));
    }

    // ---- Applying ----

    [Fact]
    public async Task Everything_is_backed_up_on_disk_before_the_first_write()
    {
        var pc = new FakeVrrPc();
        pc.Put("vrrMonAdj", 70);
        VrrRun? seen = null;
        pc.BeforeFirstWrite = () => seen = VrrStore.All().Single();
        var run = await VrrApplier.ApplyAsync(pc, Job(ToLowest, new("vrrMonAdj", 70, null)));
        Assert.NotNull(seen);
        Assert.Null(seen.Finished);
        Assert.Equal(VrrCatalog.ValueNames.Count, seen.Before.Count);
        Assert.Equal("70", seen.Before.Single(b => b.Name == "vrrMonAdj").Data);
        Assert.False(seen.Before.Single(b => b.Name == Lfc).Existed);
        Assert.Equal((0x80010055u, null), (pc.Get(Lfc), pc.Get("vrrMonAdj")));
        Assert.Equal(7u, pc.Get("Unrelated"));
        Assert.Equal((2, VrrRestartState.NotAsked, 0), (run.Applied, run.Restart, pc.Restarts));
        Assert.StartsWith(_data, VrrStore.Folder);
        Assert.All(VrrApplier.Results(run), r => Assert.True(r.Success));
    }

    [Fact]
    public async Task Without_a_backup_nothing_is_written()
    {
        var pc = new FakeVrrPc();
        Directory.CreateDirectory(Path.Combine(_data, "gsync"));
        File.WriteAllText(Path.Combine(_data, "gsync", "backups"), "in the way"); // a file where the folder should go
        await Assert.ThrowsAnyAsync<IOException>(() => VrrApplier.ApplyAsync(pc, Job(ToLowest)));
        Assert.Equal(0, pc.Writes);
    }

    [Fact]
    public async Task A_value_that_changed_since_the_preview_or_isnt_a_number_stops_the_whole_job()
    {
        var pc = new FakeVrrPc();
        pc.Put(Lfc, 0x80000032);
        await Refused(pc, Job(new("vrrMonAdj", null, 60), ToLowest), "changed since the preview");
        pc.Reg[FakeVrrPc.Key][Lfc] = ("string", "hello");
        await Refused(pc, Job(ToLowest), "leaves it alone");
        await Refused(pc, Job(new("vrrMonAdj", null, 60), new("VRRMONADJ", null, 70)), "listed twice");
        await Refused(pc, Job(), "nothing to change");
        Assert.Empty(VrrStore.All());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failed_write_puts_the_earlier_ones_back_and_says_so(bool denied)
    {
        var pc = new FakeVrrPc();
        if (denied) pc.FailWrite = "VRRAlwaysOn"; else pc.IgnoreWrite = "VRRAlwaysOn"; // refused, or silently not kept
        var job = Job(ToLowest, new("VRRAlwaysOn", null, 1), new("vrrMonAdj", null, 60));
        job.RestartDriver = true;
        var run = await VrrApplier.ApplyAsync(pc, job);
        Assert.Equal([VrrEntryStatus.RolledBack, VrrEntryStatus.Failed, VrrEntryStatus.Failed], run.Entries.Select(e => e.Status));
        Assert.Equal((null, null, null), (pc.Get(Lfc), pc.Get("VRRAlwaysOn"), pc.Get("vrrMonAdj")));
        Assert.Equal(0, pc.Restarts);
        Assert.All(VrrApplier.Results(run), r => Assert.False(r.Success));
        Assert.NotNull(VrrStore.Load(run.Id)!.Finished);
    }

    // ---- Driver restart ----

    [Fact]
    public async Task The_driver_restarts_after_the_writes_and_is_checked()
    {
        var pc = new FakeVrrPc();
        var job = Job(ToLowest);
        job.RestartDriver = true;
        var run = await VrrApplier.ApplyAsync(pc, job);
        Assert.Equal(["write " + Lfc, "restart"], pc.Log);
        Assert.Equal(VrrRestartState.Done, run.Restart);
        Assert.False(VrrState.Load(pc).Gpus[0].RestartPending);
        pc.OnRestart = _ => new(true, "", RebootNeeded: true);
        Assert.Equal(VrrRestartState.RebootNeeded, (await VrrApplier.ApplyAsync(pc, new VrrApplyJob { GpuInstanceId = FakeVrrPc.Card, DriverVersion = "621.12", RestartDriver = true })).Restart);
        Assert.True(VrrState.Load(pc).Gpus[0].RestartPending);
    }

    [Fact]
    public async Task Cancelling_during_the_restart_doesnt_skip_the_rescue()
    {
        using var cancel = new CancellationTokenSource();
        var pc = new FakeVrrPc { RunsAfter = n => n != 1, OnRestart = _ => { cancel.Cancel(); return new(true, ""); } };
        var job = Job(ToLowest);
        job.RestartDriver = true;
        var run = await VrrApplier.ApplyAsync(pc, job, null, cancel.Token);
        Assert.Equal((null, 2, VrrRestartState.Done), (pc.Get(Lfc), pc.Restarts, run.Restart));
        // Cancelled before anything was written: nothing happens at all.
        pc.Log.Clear();
        await Assert.ThrowsAsync<OperationCanceledException>(() => VrrApplier.ApplyAsync(pc, job, null, cancel.Token));
        Assert.Empty(pc.Log);
    }

    [Fact]
    public async Task A_refused_restart_keeps_the_values_while_the_card_still_runs()
    {
        var pc = new FakeVrrPc { OnRestart = _ => new(false, "Windows said no.") };
        var job = Job(ToLowest);
        job.RestartDriver = true;
        var run = await VrrApplier.ApplyAsync(pc, job);
        Assert.Equal((VrrRestartState.Failed, 1, 1), (run.Restart, run.Applied, pc.Restarts));
        Assert.Equal(0x80010055u, pc.Get(Lfc));
        var last = VrrApplier.Results(run).Last();
        Assert.Equal((false, "Windows said no."), (last.Success, last.Message));
        Assert.True(VrrState.Load(pc).Gpus[0].RestartPending);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_card_that_doesnt_come_back_gets_its_old_values_and_a_second_restart(bool recovers)
    {
        var pc = new FakeVrrPc { RunsAfter = n => n != 1 && recovers };
        pc.Put(Lfc, 0x80000032);
        var job = Job(new VrrChange(Lfc, 0x80000032, 0x80010055));
        job.RestartDriver = true;
        var run = await VrrApplier.ApplyAsync(pc, job);
        Assert.Equal(0x80000032u, pc.Get(Lfc));
        Assert.Equal((2, VrrEntryStatus.RolledBack, recovers ? VrrRestartState.Done : VrrRestartState.Failed), (pc.Restarts, run.Entries[0].Status, run.Restart));
        Assert.Contains("previous values were put back", run.RestartMessage);
        Assert.False(VrrApplier.Results(run).First().Success);
    }

    [Fact]
    public void A_restart_of_windows_clears_the_reminder()
    {
        var run = new VrrRun { GpuInstanceId = "a", Started = DateTime.Now.AddHours(-1), Entries = [new() { Name = Lfc, Status = VrrEntryStatus.Applied }] };
        Assert.True(VrrHistory.RestartPending([run], "A", DateTime.Now.AddHours(-2)));
        Assert.False(VrrHistory.RestartPending([run], "A", DateTime.Now.AddMinutes(-5)));
        Assert.False(VrrHistory.RestartPending([run], "b", DateTime.Now.AddHours(-2)));
    }

    // ---- Restoring ----

    [Fact]
    public async Task Restoring_returns_every_value_exactly_and_is_backed_up_itself()
    {
        var pc = new FakeVrrPc();
        pc.Reg[FakeVrrPc.Key]["vrrMonAdj"] = ("binary", "46000000"); // the driver reads this as 70
        pc.Put("vrrDeflickerMaxUs", 99_999); // out of Amethyst's range, but it was there
        var original = pc.Reg[FakeVrrPc.Key].ToDictionary();
        var first = await VrrApplier.ApplyAsync(pc, Job(ToLowest, new("vrrMonAdj", 70, 20), new("vrrDeflickerMaxUs", 99_999, 1000)));
        await VrrApplier.ApplyAsync(pc, Job(new VrrChange(Lfc, 0x80010055, 0x80000032)));

        var one = await VrrApplier.RestoreAsync(pc, new() { GpuInstanceId = FakeVrrPc.Card, BackupId = first.Id, Names = [Lfc] });
        Assert.Equal((null, 20u, 1), (pc.Get(Lfc), pc.Get("vrrMonAdj"), one.Entries.Count));
        await VrrApplier.RestoreAsync(pc, new() { GpuInstanceId = FakeVrrPc.Card, BackupId = first.Id });
        Assert.Equal(original.OrderBy(x => x.Key), pc.Reg[FakeVrrPc.Key].OrderBy(x => x.Key));
        // Undoing the undo works too, because each restore saved what it replaced.
        await VrrApplier.RestoreAsync(pc, new() { GpuInstanceId = FakeVrrPc.Card, BackupId = one.Id });
        Assert.Equal((0x80000032u, 20u), (pc.Get(Lfc), pc.Get("vrrMonAdj")));
        Assert.Equal(5, VrrStore.All().Count);
    }

    [Fact]
    public async Task A_restore_follows_the_card_to_its_new_key_and_works_on_a_stopped_card()
    {
        var pc = new FakeVrrPc();
        pc.Put(Lfc, 0x80000032);
        var run = await VrrApplier.ApplyAsync(pc, Job(new VrrChange(Lfc, 0x80000032, 0x80010055)));
        const string moved = FakeVrrPc.Class + "0004";
        pc.Reg[moved] = pc.Reg[FakeVrrPc.Key];
        pc.Reg.Remove(FakeVrrPc.Key);
        pc.Pnp[0] = pc.Pnp[0] with { DriverKey = "{4d36e968-e325-11ce-bfc1-08002be10318}\\0004", Running = false };
        pc.InDriver = null;
        await VrrApplier.RestoreAsync(pc, new() { GpuInstanceId = FakeVrrPc.Card, BackupId = run.Id });
        Assert.Equal("2147483698", pc.Reg[moved][Lfc].Data);
        Assert.False(pc.Reg.ContainsKey(FakeVrrPc.Key));
    }

    [Fact]
    public async Task A_backup_cant_reach_anything_but_the_listed_values()
    {
        var pc = new FakeVrrPc();
        VrrRun Backup(params RegistrySnapshot[] before)
        {
            var r = new VrrRun { Id = VrrStore.NewId(), GpuInstanceId = FakeVrrPc.Card, Before = [.. before] };
            VrrStore.Save(r);
            return r;
        }
        VrrRestoreJob Restore(string id) => new() { GpuInstanceId = FakeVrrPc.Card, BackupId = id };
        await Refused(pc, Restore(Backup(new RegistrySnapshot { Path = FakeVrrPc.Key, Name = "Unrelated", Existed = true, Kind = "dword", Data = "1" }).Id), "doesn't manage");
        await Refused(pc, Restore(Backup(new RegistrySnapshot { Path = FakeVrrPc.Key, Name = Lfc, Existed = true, Kind = "string", Data = "x" }).Id), "leaves it alone");
        await Refused(pc, Restore("20270101-000000-aaaaaa"), "doesn't exist");
        await Assert.ThrowsAsync<ArgumentException>(() => VrrApplier.RestoreAsync(pc, Restore(@"..\..\settings")));
        // A path written into the file is ignored: the value goes to the card's own key.
        pc.Reg[@"HKLM\SOFTWARE\Other"] = [];
        await VrrApplier.RestoreAsync(pc, Restore(Backup(new RegistrySnapshot { Path = @"HKLM\SOFTWARE\Other", Name = Lfc, Existed = true, Kind = "dword", Data = "2147549269" }).Id));
        Assert.Equal(0x80010055u, pc.Get(Lfc));
        Assert.Empty(pc.Reg[@"HKLM\SOFTWARE\Other"]);
        var other = Backup();
        other.GpuInstanceId = "another";
        VrrStore.Save(other);
        pc.Log.Clear();
        await Refused(pc, Restore(other.Id), "another graphics card");
        Assert.Empty(pc.Log);
    }

    [Fact]
    public void Jobs_survive_the_trip_to_the_elevated_worker()
    {
        var job = (VrrApplyJob)JsonSerializer.Deserialize<OperationJob>(JsonSerializer.SerializeToUtf8Bytes<OperationJob>(Job(ToLowest, new("vrrMonAdj", 70, null)), Json.Options), Json.Options)!;
        Assert.Equal([ToLowest, new("vrrMonAdj", 70, null)], job.Changes);
        Assert.IsType<VrrRestoreJob>(JsonSerializer.Deserialize<OperationJob>(JsonSerializer.Serialize<OperationJob>(new VrrRestoreJob { BackupId = "x" }, Json.Options), Json.Options));
    }

    [Fact]
    public void A_value_that_cant_be_read_is_left_alone()
    {
        var g = VrrState.Load(new FakeVrrPc { FailRead = Lfc }).Gpus[0];
        Assert.True(g.Values[Lfc].Foreign);
        Assert.NotNull(new VrrPlan(g.Values).Set(S("lfc.mode"), FrameSplit.LowestMultiplier.Raw));
    }

    // ---- Displays ----

    [Fact]
    public void Refresh_ranges_are_read_from_display_data()
    {
        var edid = new byte[256];
        new byte[] { 0, 255, 255, 255, 255, 255, 255, 0 }.CopyTo(edid, 0);
        Assert.Null(Edid.RangeLimits(edid));
        new byte[] { 0, 0, 0, 0xFD, 0, 48, 144 }.CopyTo(edid, 72);
        Assert.Equal(new(48, 144, false), Edid.RangeLimits(edid));
        (edid[76], edid[78]) = (2, 105); // the maximum doesn't fit in a byte: 255 is added
        Assert.Equal(new(48, 360, false), Edid.RangeLimits(edid));
        // CTA-861 extension: a one-byte audio block first, then the HDMI Forum block with 40-120 Hz.
        Assert.Null(Edid.HdmiVrr(edid));
        new byte[] { 2, 3, 17, 0, 0x21, 9, 0x6A, 0xD8, 0x5D, 0xC4, 1, 0, 0, 0, 0, 40, 120 }.CopyTo(edid, 128);
        Assert.Equal(new(40, 120, true), Edid.HdmiVrr(edid));
        edid[130] = 255; // lengths that point outside are ignored rather than followed
        edid[134] = 0x7F;
        Assert.Null(Edid.HdmiVrr(edid.AsSpan(0, 200)));
        Assert.Null(Edid.RangeLimits([1, 2, 3]));
    }

    [Fact]
    public void Device_and_driver_paths_are_understood()
    {
        Assert.Equal(@"PCI\VEN_10DE&DEV_2C05\4&1&0&0008", WindowsVrrSystem.InstanceOf(@"\\?\PCI#VEN_10DE&DEV_2C05#4&1&0&0008#{5b45201d-f2f2-4f3b-85bb-30ff1f953599}"));
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var p in new[] { @"\SystemRoot\System32\a\nvlddmkm.sys", @"System32\a\nvlddmkm.sys", $@"\??\{windows}\System32\a\nvlddmkm.sys" })
            Assert.Equal(Path.Combine(windows, @"System32\a\nvlddmkm.sys"), WindowsVrrSystem.DriverFile(p), ignoreCase: true);
    }
}
