using Amethyst.Core.Bios;
using static Amethyst.Core.Tests.FakeBios;

namespace Amethyst.Core.Tests;

/// <summary>Recommendations and the write, against a pretend BIOS. See <see cref="FakeBios"/>.</summary>
[Collection("registry")]
public class BiosOptimizerTests
{
    private static readonly string[] OnOff = ["Disabled", "Enabled"], OnOffAuto = ["Disabled", "Enabled", "Auto"];

    private static string Asus(string above4g = "Disabled") => Export("96554AB9", Q("Above 4G Decoding", above4g, "Disabled", OnOff), Q("Re-Size BAR Support", "Disabled", "Disabled", OnOffAuto), Q("CPPC", "Disabled", "Disabled", OnOffAuto),
        Q("CPPC Preferred Cores", "Auto", "Auto", OnOffAuto), Q("Secure Boot", "Disabled", "Disabled", OnOff), Q("Core Performance Boost", "Auto", "Auto", "Disabled", "Auto"), Q("Global C-state Control", "Auto", "Auto", OnOffAuto),
        Q("IOMMU", "Disabled", "Auto", OnOffAuto), N("CPU Base Clock", 100), Q("Sample", "Enabled", "Disabled", OnOff), Q("LED", "Enabled", null, OnOff));

    private static BoardIdentity Amd => BoardDetection.Identify(BoardDetectionTests.Am5());
    private static BiosContext Pc(string cpu = "AMD") => new(new BiosHardware { CpuVendor = cpu }, DedicatedGpu: true, Uefi: true);
    private static BiosAnalysis Analyze(string export, BoardIdentity? id = null, IEnumerable<BiosProfile>? profiles = null) => BiosOptimizer.Analyze(NvramScript.Parse(export), id ?? Amd, Pc((id ?? Amd).Facts.CpuVendor), profiles ?? BiosProfiles.BuiltIn);

    private static BiosRecommendation Item(BiosAnalysis a, string id) => a.Items.Single(i => i.Id == id);

    // ---------- Recommendations ----------

    [Fact]
    public void Every_rule_ends_up_in_exactly_one_group()
    {
        var a = Analyze(Asus());
        Assert.Equal(a.Items.Count, a.Changes.Count + a.AlreadyRight + a.Skipped + a.Unsupported);
        Assert.Equal(BiosState.AlreadyOptimized, Item(a, "core-performance-boost").Finding.State);
        Assert.Equal(BiosState.Unsupported, Item(a, "memory-context-restore").Finding.State);
        Assert.False(Item(a, "global-c-states").CanChange);
        Assert.DoesNotContain(a.Items, i => i.Id == "turbo");
        Assert.Contains("Sample: Enabled", a.Review.Customized);
        // The same input gives the same answer.
        Assert.Equal(a.Items.Select(i => (i.Id, i.Finding.State, i.Hold)), Analyze(Asus()).Items.Select(i => (i.Id, i.Finding.State, i.Hold)));
    }

    [Fact]
    public void Select_all_safe_takes_no_security_and_nothing_somebody_set()
    {
        var a = Analyze(Asus());
        var safe = a.SafeSelection();
        Assert.Contains("cppc", safe);
        Assert.Contains("above-4g", safe);
        Assert.DoesNotContain("secure-boot", safe);
        Assert.DoesNotContain("iommu", safe);
        Assert.All(a.Items.Where(i => safe.Contains(i.Id)), i => Assert.NotEqual(BiosRisk.High, i.Risk));
        Assert.Empty(a.Problems(safe));
        // Changed from the default by somebody: shown, not ticked.
        var custom = Analyze(Asus().Replace("BIOS Default\t=[00]Disabled\r\nOptions\t=*[00]Disabled\t// Move \"*\" to the desired Option\r\n         [01]Enabled\r\n         [02]Auto", "BIOS Default\t=[02]Auto\r\nOptions\t=*[00]Disabled\t// Move \"*\" to the desired Option\r\n         [01]Enabled\r\n         [02]Auto"));
        Assert.True(Item(custom, "cppc").CanChange);
        Assert.DoesNotContain("cppc", custom.SafeSelection());
    }

    [Fact]
    public void Dependencies_are_checked_before_anything_is_written()
    {
        var a = Analyze(Asus());
        Assert.Contains("needs Above 4G Decoding", Assert.Single(a.Problems(new HashSet<string> { "rebar" })));
        Assert.Empty(a.Problems(new HashSet<string> { "rebar", "above-4g" }));
        // Already right: nothing to add.
        Assert.Empty(Analyze(Asus("Enabled")).Problems(new HashSet<string> { "rebar" }));
    }

    [Fact]
    public void Conflicts_block_and_the_safe_group_leaves_them_out()
    {
        var first = BiosProfileTests.Rule("first", "sample one");
        var second = BiosProfileTests.Rule("second", "sample two");
        first.ConflictsWith = ["second"];
        second.Policy = BiosPolicy.Review;
        var p = BiosProfileTests.Board(edit: x => x.Settings = [first, second]);
        Assert.Empty(BiosProfiles.Validate(p));
        var a = Analyze(Export("1", Q("Sample One", "Disabled", "Disabled", OnOff), Q("Sample Two", "Disabled", "Disabled", OnOff)), profiles: [p]);
        Assert.Contains("doesn't work together", Assert.Single(a.Problems(new HashSet<string> { "first" })));
        Assert.Empty(a.Problems(new HashSet<string> { "first", "second" }));
        Assert.Empty(a.SafeSelection());
    }

    [Fact]
    public void A_community_suggestion_is_shown_but_never_ticked()
    {
        var p = BiosProfileTests.Board(edit: x => x.Settings = [BiosProfileTests.Rule(name: "sample", values: "Disabled")]);
        p.Origin = BiosProfileOrigin.Community;
        p.Settings[0].Profile = p;
        var i = Item(Analyze(Export("1", Q("Sample", "Enabled", "Enabled", OnOff)), profiles: [p]), "sample");
        Assert.True(i.CanChange);
        Assert.False(i.Safe);
        Assert.Contains("hasn't checked", i.Hold);
    }

    [Fact]
    public void Nothing_is_ticked_while_the_board_is_unclear()
    {
        var a = Analyze(Asus(), BoardDetection.Identify(BoardDetectionTests.Am5() with { SocketCode = 0x31 }));
        Assert.NotEmpty(a.Changes);
        Assert.Empty(a.SafeSelection());
    }

    [Fact]
    public void Intel_board_with_other_option_names()
    {
        // MSI-like names and a "Disable"/"Enable" spelling.
        var text = Export("77BBF3FA", Q("Intel(R) Speed Shift Technology", "Disabled", "Disabled", OnOff), Q("Turbo Mode", "Disable", "Disable", "Disable", "Enable"), Q("Intel VT for Directed I/O (VT-d)", "Disable", "Enable", "Enable", "Disable"), Q("SVM Mode", "Disabled", "Disabled", OnOff));
        var a = Analyze(text, BoardDetection.Identify(BoardDetectionTests.Z790()));
        Assert.Equal("Enable", Item(a, "turbo").Finding.Recommended);
        Assert.Equal("Enabled", Item(a, "speed-shift").Finding.Recommended);
        Assert.Contains("security", Item(a, "vt-d").Hold);
        Assert.DoesNotContain(a.Items, i => i.Id == "cppc");
    }

    [Fact]
    public void A_token_only_counts_in_the_bios_it_was_taken_from()
    {
        var p = BiosProfileTests.Board(edit: x => x.Settings[0].Tokens = [new() { HiiCrc32 = "AAAA", Token = "02", Offset = "02" }]);
        string Text(string crc) => Export(crc, Q("Sample Setting", "Enabled", "Enabled", OnOff), Q("Sample Setting", "Disabled", "Disabled", OnOff));
        Assert.Equal("02/02", Item(Analyze(Text("AAAA"), profiles: [p]), "sample").Finding.Setting!.Key);
        // Elsewhere only the name is left, and two copies with different values aren't decided by Amethyst.
        Assert.False(Item(Analyze(Text("BBBB"), profiles: [p]), "sample").CanChange);
    }

    // ---------- The write ----------

    private static BiosApplyJob Job(string export, params string[] ids)
    {
        var a = Analyze(export);
        return new BiosApplyJob { ScewinPath = "x", ExpectedHiiCrc32 = a.Items.Count > 0 ? NvramScript.Parse(export).HiiCrc32 : null, ExpectedSettings = NvramScript.Parse(export).Settings.Count, Changes = ids.Select(i => Item(a, i).Finding.Change!).ToList(), Source = "Test" };
    }

    private static BiosApplyRecord Record(Elevation.JobResult r) => BiosStore.Runs().Single(x => x.Id == r.Data);

    [Fact]
    public async Task Apply_writes_only_what_was_chosen_and_proves_it()
    {
        using var env = new TestEnv();
        using var bios = new FakeBios(Asus());
        var r = await BiosOperations.ApplyAsync(Job(Asus(), "cppc", "above-4g"));
        Assert.Null(r.Error);
        Assert.Equal(["apply-before", "apply-import", "apply-readback"], bios.Calls);
        var run = Record(r);
        Assert.All(run.Changes, c => Assert.Equal(BiosChangeStatus.Written, c.Status));
        Assert.True(run.AwaitingRestart);
        Assert.Empty(run.SideEffects);
        // Line by line, only the two settings' options moved.
        var (x, y) = (Asus().Split('\n'), bios.Imported!.Split('\n'));
        Assert.Equal(x.Length, y.Length);
        Assert.Equal(4, x.Zip(y).Count(p => p.First != p.Second));
        // The backup is exactly the state before, and protected against edits.
        Assert.Equal(Asus(), File.ReadAllText(BiosStore.BackupPath(run.BackupId!)));
        Assert.True(File.GetAttributes(BiosStore.BackupPath(run.BackupId!)).HasFlag(FileAttributes.ReadOnly));
        Assert.Empty(Directory.EnumerateFiles(BiosStore.TempDir));
    }

    [Fact]
    public async Task A_dry_run_never_imports_and_leaves_no_record()
    {
        using var env = new TestEnv();
        using var bios = new FakeBios(Asus());
        var job = Job(Asus(), "cppc");
        job.DryRun = true;
        var r = await BiosOperations.ApplyAsync(job);
        Assert.Null(r.Error);
        Assert.Equal(["dry-run"], bios.Calls);
        Assert.Equal(Asus(), bios.State.ToText());
        Assert.Empty(BiosStore.Runs());
        Assert.Empty(BiosStore.Backups());
        Assert.Contains("2 of", r.Results.Last().Message);
    }

    private static async Task Stops(FakeBios bios, BiosApplyJob job, string why, CancellationToken ct = default)
    {
        var r = await BiosOperations.ApplyAsync(job, ct);
        Assert.Contains(why, r.Error);
        Assert.DoesNotContain("apply-import", bios.Calls);
    }

    [Fact]
    public async Task Anything_that_changed_since_the_preview_stops_the_write()
    {
        using var env = new TestEnv();
        // The setting itself.
        using (var b = new FakeBios(Asus())) { var job = Job(Asus(), "cppc"); b.State.SetOption(b.State.Settings[2], "02"); await Stops(b, job, "have changed since you reviewed"); }
        // One it depends on.
        using (var b = new FakeBios(Asus())) { var job = Job(Asus("Enabled"), "rebar"); job.Watch["01/01"] = "01"; await Stops(b, job, "Above 4G Decoding has changed"); }
        // Another BIOS.
        using (var b = new FakeBios(Asus().Replace("96554AB9", "11111111"))) await Stops(b, Job(Asus(), "cppc"), "layout has changed");
        // A change elsewhere doesn't matter, and is kept.
        using (var b = new FakeBios(Asus()))
        {
            var job = Job(Asus(), "cppc");
            b.State.SetOption(b.State.Settings[9], "00");
            Assert.Null((await BiosOperations.ApplyAsync(job)).Error);
            Assert.Equal("Disabled", b.State.Settings[9].CurrentLabel);
        }
    }

    [Fact]
    public async Task Bad_exports_stop_the_write()
    {
        using var env = new TestEnv();
        async Task Bad(Func<string, string> garble, string why) { using var b = new FakeBios(Asus()) { Garble = (_, t) => garble(t) }; await Stops(b, Job(Asus(), "cppc"), why); }
        await Bad(_ => "", "without writing settings");
        await Bad(_ => "garbage", "not a SCEWIN NVRAM script");
        await Bad(_ => "timeout", "did not finish");
        await Bad(t => t[..(t.IndexOf("Secure Boot", StringComparison.Ordinal) - 17)], "has only 4 settings");
        await Bad(t => t[..(t.LastIndexOf("Width", StringComparison.Ordinal))], "stops in the middle");
        await Bad(t => t.Replace("HIICrc32= 96554AB9", ""), "no checksum");
        await Bad(t => t.Replace("Ver 5.05", "Ver 6.01"), "only knows the file format");
        using var ami = new FakeBios(Asus(), ami: false);
        await Stops(ami, Job(Asus(), "cppc"), "isn't AMI Aptio");
        Assert.Empty(ami.Calls);
    }

    [Fact]
    public async Task An_error_line_next_to_a_file_stops_the_write_and_an_exit_code_alone_is_reported()
    {
        using var env = new TestEnv();
        using (var b = new FakeBios(Asus()) { Message = "ERROR:12 - Unable to load driver", ExitCode = 12 }) await Stops(b, Job(Asus(), "cppc"), "ERROR:12");
        using (var b = new FakeBios(Asus()) { Message = "ERROR:12 - something" }) await Stops(b, Job(Asus(), "cppc"), "ERROR:12");
        using (var b = new FakeBios(Asus()) { ExitCode = 3 })
        {
            var run = Record(await BiosOperations.ApplyAsync(Job(Asus(), "cppc")));
            Assert.Equal(1, run.Count(BiosChangeStatus.Written));
            Assert.Contains(run.Problems, p => p.Contains("code 3"));
        }
    }

    [Fact]
    public async Task A_protected_setting_is_reported_as_not_written()
    {
        using var env = new TestEnv();
        using var bios = new FakeBios(Asus());
        bios.Protected.Add("CPPC");
        var r = await BiosOperations.ApplyAsync(Job(Asus(), "cppc", "above-4g"));
        var run = Record(r);
        Assert.Equal([BiosChangeStatus.NotWritten, BiosChangeStatus.Written], run.Changes.Select(c => c.Status));
        Assert.Contains("protects this variable", run.Changes[0].Detail);
        Assert.Empty(run.SideEffects);
    }

    [Fact]
    public async Task Settings_the_board_changed_by_itself_are_listed()
    {
        using var env = new TestEnv();
        using var bios = new FakeBios(Asus()) { AfterImport = s => s.SetOption(s.Settings[9], "00") };
        Assert.Equal(["Sample: Enabled → Disabled"], Record(await BiosOperations.ApplyAsync(Job(Asus(), "cppc"))).SideEffects);
    }

    [Fact]
    public async Task A_failed_read_back_says_that_the_changes_may_be_in_place()
    {
        using var env = new TestEnv();
        using var bios = new FakeBios(Asus()) { Garble = (label, t) => label == "apply-readback" ? "" : t };
        var r = await BiosOperations.ApplyAsync(Job(Asus(), "cppc"));
        Assert.Contains("already been sent", r.Error);
        var run = Record(r);
        Assert.NotNull(run.BackupId);
        // And it can still be taken back: what is in the BIOS now decides.
        bios.Garble = null;
        var undo = BiosTransaction.PlanUndo(run, bios.State.Clone());
        Assert.Equal("Disabled", Assert.Single(undo.Changes).To);
    }

    [Fact]
    public async Task Cancelling_works_before_the_import_and_is_ignored_during_it()
    {
        using var env = new TestEnv();
        using (var early = new CancellationTokenSource())
        using (var b = new FakeBios(Asus()) { Before = l => { if (l == "apply-before") early.Cancel(); } }) await Stops(b, Job(Asus(), "cppc"), "Nothing was written", early.Token);
        using var late = new CancellationTokenSource();
        using var bios = new FakeBios(Asus()) { Before = l => { if (l == "apply-import") late.Cancel(); } };
        Assert.Equal(1, Record(await BiosOperations.ApplyAsync(Job(Asus(), "cppc"), late.Token)).Count(BiosChangeStatus.Written));
    }

    [Fact]
    public async Task Two_bios_jobs_never_run_at_once()
    {
        using var env = new TestEnv();
        Exception? second = null;
        using var bios = new FakeBios(Asus());
        var job = Job(Asus(), "cppc");
        bios.Before = l => { if (l == "apply-import") second = Xunit.Record.Exception(() => BiosOperations.ReadAsync(new BiosReadJob { ScewinPath = "x" }).GetAwaiter().GetResult()); };
        Assert.Null((await BiosOperations.ApplyAsync(job)).Error);
        Assert.Contains("already reading or writing", second?.Message);
        bios.Before = null;
        Assert.Null((await BiosOperations.ReadAsync(new BiosReadJob { ScewinPath = "x" })).Error);
    }

    // ---------- Undo ----------

    [Fact]
    public async Task Undo_puts_back_one_apply_and_nothing_else()
    {
        using var env = new TestEnv();
        using var bios = new FakeBios(Asus());
        var run = Record(await BiosOperations.ApplyAsync(Job(Asus(), "cppc", "above-4g")));
        // Since then somebody changed one of them, and something else.
        bios.State.SetOption(bios.State.Settings[2], "02");
        bios.State.SetOption(bios.State.Settings[9], "00");
        var undo = BiosTransaction.PlanUndo(run, bios.State.Clone());
        Assert.Equal("Above 4G Decoding", Assert.Single(undo.Changes).Name);
        Assert.Contains("CPPC", Assert.Single(undo.LeftAlone));
        var back = Record(await BiosOperations.ApplyAsync(new BiosApplyJob { ScewinPath = "x", ExpectedHiiCrc32 = "96554AB9", Changes = undo.Changes, Source = "Undo" }));
        Assert.Equal(1, back.Count(BiosChangeStatus.Written));
        Assert.Equal(("Disabled", "Auto", "Disabled"), (bios.State.Settings[0].CurrentLabel, bios.State.Settings[2].CurrentLabel, bios.State.Settings[9].CurrentLabel));
    }

    [Fact]
    public async Task Undo_refuses_another_bios_and_a_changed_backup()
    {
        using var env = new TestEnv();
        using var bios = new FakeBios(Asus());
        var run = Record(await BiosOperations.ApplyAsync(Job(Asus(), "cppc")));
        Assert.Throws<InvalidOperationException>(() => BiosTransaction.PlanUndo(run, NvramScript.Parse(Asus().Replace("96554AB9", "11111111"))));
        var path = BiosStore.BackupPath(run.BackupId!);
        File.SetAttributes(path, FileAttributes.Normal);
        File.AppendAllText(path, "\r\n");
        Assert.Throws<InvalidDataException>(() => BiosTransaction.PlanUndo(run, bios.State.Clone()));
        BiosStore.DeleteBackup(run.BackupId!);
        Assert.Empty(BiosStore.Backups());
        // Without the backup the record itself still knows the old value.
        Assert.Equal("Disabled", Assert.Single(BiosTransaction.PlanUndo(run, bios.State.Clone()).Changes).To);
    }

    // ---------- Parts ----------

    [Fact]
    public void The_import_is_rejected_if_anything_else_in_it_differs()
    {
        var export = NvramScript.Parse(Asus());
        var change = Item(Analyze(Asus()), "cppc").Finding.Change!;
        var good = BiosTransaction.Plan(export, [change]);
        Assert.Equal(2, good.Lines.Count);
        var text = good.Script.ToText();
        void Bad(string t) => Assert.Throws<InvalidOperationException>(() => BiosTransaction.Validate(export, t, [change]));
        Bad(text.Replace("Value\t=<100>", "Value\t=<105>"));
        Bad(text.Replace("Help String\t= Sample", "Help String\t= Other"));
        Bad(text.Replace("96554AB9", "96554AB8"));
        Bad(text + "\r\n");
        Bad(Asus());
        Assert.Throws<InvalidOperationException>(() => BiosTransaction.Plan(export, [change, change]));
    }

    [Fact]
    public void Mixed_line_endings_are_kept_as_they_were()
    {
        var lines = Asus().Split("\r\n");
        var mixed = string.Concat(lines.Select((l, i) => i == lines.Length - 1 ? l : l + (i % 3 == 0 ? "\r\n" : "\n")));
        Assert.Equal(mixed, NvramScript.Parse(mixed).ToText());
        Assert.Equal(2, BiosTransaction.Plan(NvramScript.Parse(mixed), [Item(Analyze(mixed), "cppc").Finding.Change!]).Lines.Count);
    }

    [Fact]
    public async Task A_report_has_results_and_nothing_personal()
    {
        using var env = new TestEnv();
        using var bios = new FakeBios(Asus());
        var run = Record(await BiosOperations.ApplyAsync(Job(Asus(), "cppc")));
        var text = BiosReport.Build(Amd, run, bios.State);
        Assert.Contains("TUF GAMING B650-PLUS WIFI", text);
        Assert.Contains("\"written\"", text);
        Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, text, StringComparison.OrdinalIgnoreCase);
    }
}
