using Amethyst.Core.Bios;
using Amethyst.Core.Checkup;
using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Network;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Power;
using Amethyst.Core.Registry;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

/// <summary>A made-up PC. Anything a test doesn't fill in is absent.</summary>
internal sealed class FakePc : ISystemReader
{
    public Dictionary<string, (string Kind, string Data)> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Unreadable { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> Features { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<(Guid, bool), uint> Power { get; } = [];
    public HashSet<string> Packages { get; } = [];
    public HashSet<string> Paths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<Guid> Plans { get; } = [PowerService.Balanced];
    public int Build { get; set; } = 26100;
    public HardwareProfile Hardware { get; set; } = new() { CpuName = "Test CPU", CpuVendor = "AMD", Hybrid = false };
    public Guid? ActivePlan { get; set; } = PowerService.Balanced;
    public NetworkSnapshot Network { get; set; } = new();

    public void Set(string path, string name, string kind, string data) { Values[path + "|" + name] = (kind, data); for (var p = path; p.Contains('\\'); p = p[..p.LastIndexOf('\\')]) Keys.Add(p); }
    private void Check(string path) { if (Unreadable.Contains(path)) throw new UnreadableException("denied"); }
    public RegistrySnapshot Value(string path, string name) { Check(path); return Values.TryGetValue(path + "|" + name, out var v) ? new() { Path = path, Name = name, Existed = true, Kind = v.Kind, Data = v.Data } : new() { Path = path, Name = name }; }
    public bool KeyExists(string path) { Check(path); return Keys.Contains(path); }
    public IReadOnlyList<string> SubKeys(string path) => Keys.Where(k => k.StartsWith(path + @"\", StringComparison.OrdinalIgnoreCase)).Select(k => k[(path.Length + 1)..].Split('\\')[0]).Distinct().ToList();
    public bool HasValues(string path) => Values.Keys.Any(k => k.StartsWith(path + "|", StringComparison.OrdinalIgnoreCase) || k.StartsWith(path + @"\", StringComparison.OrdinalIgnoreCase));
    public bool? TaskEnabled(string path) { Check(path); return Tasks.TryGetValue(path, out var on) ? on : null; }
    public IReadOnlyList<string> TasksIn(string folder) => Tasks.Keys.Where(k => k.StartsWith(folder)).ToList();
    public bool? Feature(string name) => Features.TryGetValue(name, out var on) ? on : null;
    public bool PlanExists(Guid plan) => Plans.Contains(plan);
    public uint? PowerValue(Guid subgroup, Guid setting, bool battery) => Power.TryGetValue((setting, battery), out var v) ? v : null;
    public bool PackageInstalled(string pattern, bool family) => Packages.Any(p => WindowsReader.MatchesPackage(p, pattern, family));
    public bool PathExists(string path) => Paths.Contains(path);
}

public class PsDataTests
{
    [Fact]
    public void ReadsLiteralsListsMapsAndCalls()
    {
        var m = Assert.IsType<PsMap>(PsData.Assignment("""
            # a comment with 'quotes' and { braces
            $script:Thing = @{
                Id = 'a''b'; Number = 0x10; Minus = -1; Flag = $true; None = $null   # trailing
                List = 'x', 'y',
                       'z'
                Bytes = ([byte[]](0x01, 2, 0xFF)); Strings = [string[]]@('?:\pagefile.sys')
                Reg = @(
                    (New-AmReg 'HKCU\A' 'N' 1 'String' -Same @(2, 3) -RequireKey),
                    (New-AmReg 'HKCU\B' 'M' -Delete)
                )
                Test = { if ($x) { '}' } }
                Odd = Get-Thing | Select-Object -First 1
                After = 'still read'
            }
            """, "Thing"));
        Assert.Equal("a'b", m.Text("Id"));
        Assert.Equal(16, m.Int("Number"));
        Assert.Equal(-1L, m["Minus"]);
        Assert.Equal(true, m["Flag"]);
        Assert.True(m.Has("None") && m["None"] == null);
        Assert.Equal(["x", "y", "z"], m.Strings("List"));
        Assert.Equal(new byte[] { 1, 2, 255 }, m["Bytes"]);
        Assert.Equal([@"?:\pagefile.sys"], m.Strings("Strings"));
        var calls = m.List("Reg").Cast<PsCall>().ToList();
        Assert.Equal(["HKCU\\A", "N", 1L, "String"], calls[0].Args);
        Assert.Equal([2L, 3L], Assert.IsType<List<object?>>(calls[0].Named["Same"]));
        Assert.True(calls[0].Has("RequireKey") && calls[1].Has("Delete"));
        Assert.Contains("if ($x)", Assert.IsType<PsBlock>(m["Test"]).Text);
        Assert.IsType<PsUnknown>(m["Odd"]);
        Assert.Equal("still read", m.Text("After"));
    }

    [Fact]
    public void UnrollsLoopsOverLiteralsOnly()
    {
        var l = PsData.Statements("""foreach ($p in 'A','B') { New-AmReg "HKCU\$p" 'N' 1 }""");
        Assert.Equal(["HKCU\\A", "HKCU\\B"], l.Cast<PsCall>().Select(c => c.Args[0]));
        Assert.IsType<PsUnknown>(Assert.Single(PsData.Statements("foreach ($p in Get-ChildItem) { Remove-Item $p }")));
    }

    [Theory]
    [InlineData("$x = @{ A = (")]
    [InlineData("$x = @( 'a', ")]
    [InlineData("$x = 'never closed")]
    [InlineData("$x = [byte[")]
    [InlineData("$x = }")]
    [InlineData("$x = $(Remove-Item C:\\)")]
    public async Task BrokenInputEndsInsteadOfHanging(string text) => await Task.Run(() => PsData.Assignment(text, "x")).WaitAsync(TimeSpan.FromSeconds(5));

    [Fact]
    public void DeepNestingIsRefused() => Assert.Throws<FormatException>(() => PsData.Assignment("$x = " + new string('@', 1) + string.Concat(Enumerable.Repeat("(@", 500)) + "(", "x"));

    [Fact]
    public void ScriptCallsAreReadFromTheActionsCommand()
    {
        var c = ScriptCall.Parse(@"& .\Install.ps1 -Name 7-Zip -InstalledFile '%ProgramFiles%\7-Zip\7z.exe' -Quiet; exit $LASTEXITCODE")!;
        Assert.Equal("Install.ps1", c.Script);
        Assert.Equal("7-Zip", c["Name"]);
        Assert.Equal(@"%ProgramFiles%\7-Zip\7z.exe", c["InstalledFile"]);
        Assert.True(c.Args.ContainsKey("Quiet"));
        Assert.Null(ScriptCall.Parse("Remove-Item x"));
    }
}

[Collection("registry")]
public class PlaybookVerifierTests : IDisposable
{
    private readonly TestEnv _env = new();
    private readonly string _root;
    public PlaybookVerifierTests() { _root = Path.Combine(_env.DataDir, "pb"); Directory.CreateDirectory(Path.Combine(_root, "Executables")); }
    public void Dispose() => _env.Dispose();

    private ParsedPlaybook Playbook(string actions, string? catalog = null, string? services = null)
    {
        PlaybookTests.MakePlaybook(_root, "1.0", _env.RegKey);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(_root, "Configuration"), "*.yml", SearchOption.AllDirectories)) File.Delete(f);
        File.WriteAllText(Path.Combine(_root, "Configuration", "custom.yml"), "---\ntitle: T\ndescription: D\nactions:\n" + string.Join("\n", actions.Split('\n').Select(l => "  " + l.TrimEnd())));
        if (catalog != null) File.WriteAllText(Path.Combine(_root, "Executables", "TweakCatalog.ps1"), catalog);
        if (services != null) File.WriteAllText(Path.Combine(_root, "Executables", "ServiceList.ps1"), services);
        return PlaybookParser.Parse(_root);
    }

    private PlaybookVerification Verify(FakePc pc, ParsedPlaybook p, params string[] options) => new PlaybookVerifier(pc) { BackupFolder = _env.DataDir }.Verify(p, "id", "Test", "1.0", options.ToHashSet(), new HashSet<string>());

    [Fact]
    public void EachStatusComesFromWhatThePcSays()
    {
        var p = Playbook("""
            - !registryValue: {path: 'HKCU\T', value: 'Right', type: REG_DWORD, data: '1'}
            - !registryValue: {path: 'HKCU\T', value: 'Missing', type: REG_DWORD, data: '1'}
            - !registryValue: {path: 'HKCU\T', value: 'Wrong', type: REG_DWORD, data: '1'}
            - !registryValue: {path: 'HKCU\T', value: 'WrongKind', type: REG_DWORD, data: '1'}
            - !registryValue: {path: 'HKLM\Closed', value: 'V', type: REG_DWORD, data: '1'}
            - !registryValue: {path: 'HKCU\T', value: 'Gone', operation: delete}
            - !registryValue: {path: 'HKCU\T', value: 'Claimed', type: REG_DWORD, data: '1'}
            """);
        var pc = new FakePc();
        pc.Set(@"HKCU\T", "Right", "dword", "1");
        pc.Set(@"HKCU\T", "Wrong", "dword", "0");
        pc.Set(@"HKCU\T", "WrongKind", "string", "1");
        pc.Set(@"HKCU\T", "Claimed", "dword", "5");
        pc.Unreadable.Add(@"HKLM\Closed");
        var v = new PlaybookVerifier(pc) { Claims = new Dictionary<string, (string, string)> { [PlaybookVerifier.PlaceOf(@"HKCU\T", "Claimed")] = ("5", "Some switch") } }.Verify(p, "id", "Test", "1.0", new HashSet<string>(), new HashSet<string>());
        Assert.Equal([CheckStatus.Applied, CheckStatus.NotApplied, CheckStatus.Incorrect, CheckStatus.Incorrect, CheckStatus.Unverifiable, CheckStatus.Applied, CheckStatus.Conflicting], v.Checks.Select(c => c.Item.Status));
        Assert.Contains("Some switch", v.Checks[6].Item.Detail);
        // Never a success without having read it, and an absent leftover isn't counted as work done.
        Assert.Equal(1, v.Score.Applied);
        Assert.Equal(1, v.Score.Unverified);
        Assert.False(v.FullyVerified);
    }

    [Fact]
    public void HavingRunIsNotProof()
    {
        var p = Playbook("- !registryValue: {path: 'HKCU\\T', value: 'V', type: REG_DWORD, data: '1'}");
        var v = new PlaybookVerifier(new FakePc()).Verify(p, "id", "Test", "1.0", new HashSet<string>(), new HashSet<string>(), evidence: new(DateTime.Now, new HashSet<string>(), "log"), recorded: p.Actions.Select(a => a.Key).ToHashSet());
        var c = Assert.Single(v.Checks);
        Assert.True(c.Recorded);
        Assert.Equal(CheckStatus.NotApplied, c.Item.Status);
    }

    [Fact]
    public void KeysAreDeletedUnlessThePlaybookSaysAdd()
    {
        // AME's default for registryKey is delete.
        var p = Playbook("- !registryKey: {path: 'HKCU\\Leftover'}\n- !registryKey: {path: 'HKCU\\Wanted', operation: add}\n- !registryKey: {path: 'HKCU\\Stub'}");
        Assert.True(p.Actions[0].DeletesKey);
        Assert.False(p.Actions[1].DeletesKey);
        var pc = new FakePc();
        pc.Set(@"HKCU\Leftover\Sub", "V", "string", "x"); pc.Keys.Add(@"HKCU\Wanted"); pc.Keys.Add(@"HKCU\Stub"); // the last one is an empty shell
        Assert.Equal([CheckStatus.NotApplied, CheckStatus.Applied, CheckStatus.Applied], Verify(pc, p).Checks.Select(c => c.Item.Status));
    }

    private const string Catalog = """
        $AmTweaks = @(
          @{ Id='t-core'; Name='Core one'; Category='Privacy & AI'; Tier='Safe'; Option='core'; Benefit='b'; Reg=@( (New-AmReg 'HKCU\C' 'A' 1), (New-AmReg 'HKCU\C' 'B' 0 -SameMissing) ) }
          @{ Id='t-amd'; Name='AMD only'; Category='Power'; Option='core'; When='intelcpu'; Reg=@( (New-AmReg 'HKCU\C' 'I' 1) ) }
          @{ Id='t-new'; Name='Newer Windows'; Category='Power'; Option='core'; MinBuild=99999; Reg=@( (New-AmReg 'HKCU\C' 'N' 1) ) }
          @{ Id='t-code'; Name='Code'; Category='Power'; Option='core'; Test={ (Get-Thing) -eq 1 } }
          @{ Id='t-once'; Name='Once'; Category='Power'; Option='core'; Test={ $null } }
          @{ Id='t-task'; Name='Task'; Category='Scheduled tasks'; Option='core'; Settings=@( (New-AmSet 'task' '\A\On' 'disabled'), (New-AmSet 'task' '\A\None' 'disabled') ) }
          @{ Id='t-old'; Name='Old'; Tier='Retired'; Option='core'; Reg=@( (New-AmReg 'HKCU\C' 'O' 1) ) }
        )
        """;

    [Fact]
    public void ScriptActionsAreCheckedEntryByEntry()
    {
        var p = Playbook(@"- !powerShell: {command: '& .\Tweaks.ps1 -Mode Apply -Option core'}", Catalog);
        var pc = new FakePc();
        pc.Set(@"HKCU\C", "A", "dword", "1");
        pc.Tasks[@"\A\On"] = true;
        var by = Verify(pc, p).Checks.ToDictionary(c => c.Item.Id.Split(':')[^1]);
        Assert.False(by.ContainsKey("t-old"));
        Assert.Equal(CheckStatus.Applied, by["t-core"].Item.Status);
        Assert.Equal(CheckStatus.Unsupported, by["t-amd"].Item.Status);
        Assert.Equal(CheckStatus.Unsupported, by["t-new"].Item.Status);
        Assert.Equal(CheckStatus.Unverifiable, by["t-code"].Item.Status);
        Assert.False(by["t-code"].Item.OneTime);
        Assert.True(by["t-once"].Item.OneTime);
        Assert.Equal(CheckStatus.NotApplied, by["t-task"].Item.Status);
        Assert.Equal(new Repair("task", @"\A\On", "", "", "disabled"), Assert.Single(by["t-task"].Repairs));
    }

    [Fact]
    public void ServicesFollowThePlaybooksOwnRules()
    {
        const string services = "$AmServiceGroups = [ordered]@{ Default = [ordered]@{ Off=4; Boot=4; Needed=4; Kept=3; Missing=4; WinDefend=4 } }\n$AmProtectedServices = @('WinDefend')";
        var p = Playbook(@"- !powerShell: {command: '& .\Services.ps1 -Group Default'}", services: services);
        var pc = new FakePc();
        const string k = @"HKLM\SYSTEM\CurrentControlSet\Services\";
        foreach (var (n, s) in new[] { ("Off", "4"), ("Boot", "0"), ("Needed", "3"), ("Kept", "2"), ("WinDefend", "2"), ("Dependent", "2") }) pc.Set(k + n, "Start", "dword", s);
        pc.Set(k + "Dependent", "DependOnService", "multiString", "Needed");
        var by = Verify(pc, p).Checks.ToDictionary(c => c.Item.Id.Split(':')[^1], c => c.Item);
        Assert.Equal(CheckStatus.Applied, by["Off"].Status);
        Assert.All(new[] { "Boot", "Needed", "Missing", "WinDefend" }, n => Assert.Equal(CheckStatus.Unsupported, by[n].Status));
        Assert.Contains("Dependent", by["Needed"].Detail);
        Assert.Equal(CheckStatus.Applied, by["Kept"].Status);
        Assert.False(by["Kept"].Counts);
    }

    [Fact]
    public void OptionsDecideWhatIsExpectedAndTheLaterEntryWins()
    {
        var p = Playbook("""
            - !registryValue: {path: 'HKCU\T', value: 'V', type: REG_DWORD, data: '1'}
            - !registryValue: {path: 'HKCU\T', value: 'V', type: REG_DWORD, data: '2', option: 'extra'}
            """);
        var pc = new FakePc();
        pc.Set(@"HKCU\T", "V", "dword", "2");
        Assert.Equal(CheckStatus.Applied, Assert.Single(Verify(pc, p, "extra").Selected).Item.Status);
        Assert.Equal(CheckStatus.Incorrect, Assert.Single(Verify(pc, p).Selected).Item.Status);
    }

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection", "DisableRealtimeMonitoring")]
    [InlineData(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\System", "EnableSmartScreen")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Services\WinDefend", "Start")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Services\mpssvc", "Start")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Services\wuauserv", "Start")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Control\Lsa", "RunAsPPL")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA")]
    [InlineData(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows Defender", "X")]
    [InlineData(@"HKU\.DEFAULT\X", "X")]
    public void SecuritySettingsAreNeverRepaired(string key, string name) => Assert.False(PlaybookVerifier.Repairable(key, name));

    [Fact]
    public void RepairWritesOnlyWhatThePlaybookSaysAndRollsBack()
    {
        var src = Path.Combine(_env.DataDir, "src");
        PlaybookTests.MakePlaybook(src, "1.0", _env.RegKey);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(src, "Configuration"), "*.yml", SearchOption.AllDirectories)) File.Delete(f);
        File.WriteAllText(Path.Combine(src, "Configuration", "custom.yml"), $$"""
            ---
            title: T
            description: D
            actions:
              - !registryValue: {path: '{{_env.RegKey}}', value: 'Set', type: REG_DWORD, data: '7'}
              - !registryValue: {path: '{{_env.RegKey}}', value: 'Drop', operation: delete}
              - !registryValue: {path: 'HKLM\SOFTWARE\Policies\Microsoft\Windows Defender', value: 'DisableAntiSpyware', type: REG_DWORD, data: '1'}
            """);
        var apbx = Path.Combine(_env.DataDir, "t.apbx");
        PlaybookTests.Pack(src, apbx, encryptHeaders: false);
        var import = PlaybookLibrary.Import(apbx);
        var reg = new RegistryAccess();
        reg.Write(_env.RegKey, "Drop", "string", "old");
        var ids = PcScan.VerifyPlaybook(import.Entry, new WindowsReader(reg), reg, logFolder: _env.DataDir).Selected.ToList();
        Assert.Equal([CheckStatus.NotApplied, CheckStatus.Incorrect], ids.Take(2).Select(c => c.Item.Status));
        Assert.False(ids[2].Item.CanFix);

        var job = new PlaybookRepairJob { PlaybookId = import.Entry.Id, Version = import.Version, Options = import.Entry.SelectedOptions, Items = [.. ids.Select(c => c.Item.Id), "playbook:99:made-up"] };
        var r = PlaybookRepairs.Apply(job, reg, default);
        Assert.Equal([true, true, false, false], r.Results.Select(x => x.Success));
        Assert.Equal("7", reg.Read(_env.RegKey, "Set").Data);
        Assert.False(reg.Read(_env.RegKey, "Drop").Existed);
        // A repair has its own undo, but isn't taken for the playbook having been applied.
        Assert.Null(PlaybookExecutor.LatestRun(import.Entry.Id));
        Assert.True(Assert.Single(PlaybookExecutor.Runs(import.Entry.Id)).Repair);
        Assert.All(new PlaybookExecutor(reg).Rollback(r.RunId!), x => Assert.True(x.Success, x.Message));
        Assert.False(reg.Read(_env.RegKey, "Set").Existed);
        Assert.Equal("old", reg.Read(_env.RegKey, "Drop").Data);
    }

    [Fact]
    public void OptionsAreWorkedOutFromThePlaybooksLog()
    {
        var p = Playbook("""
            - !powerShell: {command: '& .\Services.ps1 -Group Lean', option: 'lean'}
            - !powerShell: {command: '& .\Services.ps1 -Group Print', option: 'print'}
            - !powerShell: {command: '& .\Power.ps1 -Mode Max', option: 'max'}
            """);
        File.WriteAllLines(Path.Combine(_env.DataDir, "Amethyst-Apply.log"),
        [
            "2026-01-01 10:00:00 [INFO   ] [Backup] Backup directory: x", "2026-01-01 10:00:01 [APPLIED] [Services:Default] A", "2026-01-01 10:00:02 [APPLIED] [Services:Print] B",
            "2026-02-01 10:00:00 [INFO   ] [Backup] Backup directory: x", "2026-02-01 10:00:01 [APPLIED] [Services:Default] A", "2026-02-01 10:00:02 [ALREADY] [Services:Lean] B", "2026-02-01 10:00:09 [APPLIED] [Power:Max] C",
            "2026-03-01 10:00:00 [INFO   ] [Backup] Backup directory: x",
        ]);
        var e = PlaybookEvidence.FromLog(_env.DataDir, p, new());
        Assert.Equal(new DateTime(2026, 2, 1, 10, 0, 9), e.LastRun);
        Assert.Equal(["lean", "max"], e.Options.Order());
        Assert.Null(PlaybookEvidence.FromLog(Path.Combine(_env.DataDir, "none"), p, new()).LastRun);
    }
}

public class CheckScoreTests
{
    private static CheckItem Item(CheckStatus s, bool choice = false, bool passive = false, bool once = false) => new() { Id = "x", Title = "x", Status = s, UserChoice = choice, Passive = passive, OneTime = once };

    [Fact]
    public void UnsupportedAndUnverifiableDontLowerItButPreventAPerfectScore()
    {
        Assert.Equal(100, CheckScore.Of([Item(CheckStatus.Applied), Item(CheckStatus.Unsupported)]).Percent);
        var s = CheckScore.Of([Item(CheckStatus.Applied), Item(CheckStatus.Unverifiable)]);
        Assert.Equal(99, s.Percent);
        Assert.Contains("couldn't be verified", s.Working);
        Assert.Equal(99, CheckScore.Of([Item(CheckStatus.Applied)], skippedAreas: 1).Percent);
        Assert.Equal(100, CheckScore.Of([Item(CheckStatus.Applied), Item(CheckStatus.Unverifiable, once: true)]).Percent);
        Assert.Null(CheckScore.Of([Item(CheckStatus.Unverifiable)]).Percent);
    }

    [Fact]
    public void ProblemsCountPreferencesAndCleanDefaultsDont()
    {
        var s = CheckScore.Of([Item(CheckStatus.Applied), Item(CheckStatus.NotApplied), Item(CheckStatus.Incorrect), Item(CheckStatus.Conflicting), Item(CheckStatus.NotApplied, choice: true), Item(CheckStatus.Applied, passive: true), Item(CheckStatus.NotApplied, passive: true)]);
        Assert.Equal((1, 2, 1, 1, 1), (s.Applied, s.Missing, s.Incorrect, s.Conflicting, s.UserChoices));
        Assert.Equal(20, s.Percent);
    }

    [Fact]
    public void ComfortAndPrivacyDontRaiseTheMainScore()
    {
        var r = new ScanReport { Areas = [new(CheckArea.Qol, [Item(CheckStatus.Applied), Item(CheckStatus.Applied)]), new(CheckArea.Privacy, [Item(CheckStatus.Applied)]), new(CheckArea.Performance, [Item(CheckStatus.Applied), Item(CheckStatus.NotApplied)])] };
        Assert.Equal(50, r.Score.Percent);
    }
}

public class SystemCheckTests
{
    private static CheckItem Memory(int? now, int? standard, string part, string type = "DDR5") => SystemChecks.MemoryChecks(([new("A", 1, type, now, "", part, standard), new("B", 1, type, now, "", part, standard)], 4))[0];

    [Theory]
    [InlineData("F5-6000J3038F16GX2", "DDR5", 6000)]
    [InlineData("KF560C36BBE2-16", "DDR5", 6000)]
    [InlineData("KF436C18BB/16", "DDR4", 3600)]
    [InlineData("CMK32GX5M2B6000C30", "DDR5", 6000)]
    [InlineData("CMK16GX4M2B3200C16", "DDR4", 3200)]
    [InlineData("UD5-6000", "DDR5", 6000)]
    [InlineData("CT16G48C40U5", "DDR5", null)]
    [InlineData("M323R2GA3DB0-CWMOD", "DDR5", null)]
    [InlineData("", "DDR5", null)]
    public void RatedSpeedOnlyWhenThePartNumberSaysIt(string part, string type, int? speed) => Assert.Equal(speed, SystemChecks.RatedSpeed(part, type));

    [Fact]
    public void MemoryProfileIsNeverGuessed()
    {
        Assert.Equal(CheckStatus.Applied, Memory(6000, 4800, "UD5-6000").Status);
        var off = Memory(4800, 4800, "F5-6000J3038F16GX2");
        Assert.Equal(CheckStatus.NotApplied, off.Status);
        Assert.Equal(FixKind.Manual, off.Fix);
        Assert.False(off.CanFix);
        Assert.Equal(CheckStatus.Applied, Memory(5600, 4800, "???").Status);
        Assert.Equal(CheckStatus.Unverifiable, Memory(4800, 4800, "???").Status);
        Assert.Equal(CheckStatus.Unverifiable, Memory(null, 4800, "F5-6000").Status);
    }

    [Fact]
    public void AlwaysAwakePlanConflictsOnlyWithProcessorsThatNeedParking()
    {
        var pc = new FakePc { ActivePlan = PowerService.HighPerformance, Hardware = new() { CpuName = "AMD Ryzen 9 7950X3D 16-Core Processor", Hybrid = false } };
        Assert.Equal(CheckStatus.Conflicting, SystemChecks.HardwareChecks(pc).Single(c => c.Id == "hw.power-plan").Status);
        pc.Hardware = new() { CpuName = "AMD Ryzen 7 7800X3D 8-Core Processor", Hybrid = false };
        Assert.False(pc.Hardware.DualX3D);
        Assert.Equal(CheckStatus.Applied, SystemChecks.HardwareChecks(pc).Single(c => c.Id == "hw.power-plan").Status);
    }

    [Fact]
    public void NothingSuggestsWeakeningSecurity()
    {
        foreach (var c in SystemChecks.SecurityChecks(new FakePc())) { Assert.False(c.CanFix, c.Id); Assert.DoesNotContain("turn it off", c.FixText, StringComparison.OrdinalIgnoreCase); }
    }
}

public class BiosKnowledgeTests
{
    private static string Question(string name, int token, string selected, string? def, params string[] options) => $"Setup Question\t= {name}\r\nHelp String\t= h\r\nToken\t={token:X}\t// Do NOT change this line\r\nOffset\t=0{token:X}\r\nWidth\t=01\r\n"
        + (def == null ? "" : $"BIOS Default\t=[{Array.IndexOf(options, def):00}]{def}\r\n") + "Options\t=" + string.Join("\r\n         ", options.Select((o, i) => $"{(o == selected ? "*" : "")}[{i:00}]{o}" + (i == 0 ? "\t// Move \"*\" to the desired Option" : ""))) + "\r\n\r\n";

    private static BiosReview Review(string cpu, bool gpu, bool? uefi, params string[] questions) =>
        BiosKnowledge.Review(NvramScript.Parse("HIICrc32= 1\r\n\r\n" + string.Concat(questions)), new(new BiosHardware { CpuVendor = cpu }, gpu, uefi));

    private static readonly string[] OnOff = ["Disabled", "Enabled"], WithAuto = ["Disabled", "Enabled", "Auto"];
    private static BiosFinding Get(BiosReview r, string id) => r.Findings.Single(f => f.Known!.Id == id);

    [Fact]
    public void EveryKnownValueIsDocumentedAndNoneIsAClockOrVoltage()
    {
        Assert.NotEmpty(BiosKnowledge.All);
        Assert.Equal(BiosKnowledge.All.Count, BiosKnowledge.All.Select(k => k.Id).Distinct().Count());
        foreach (var k in BiosKnowledge.All)
        {
            Assert.StartsWith("https://", k.Source);
            Assert.All(new[] { k.Why, k.Benefit, k.Downside, k.Confidence, k.Title }, t => Assert.False(string.IsNullOrWhiteSpace(t), k.Id));
            Assert.All(k.Names, n => Assert.Equal(n.ToLowerInvariant(), n));
            Assert.All(k.Requires.Concat(k.ConflictsWith), id => Assert.Contains(BiosKnowledge.All, o => o.Id == id));
            if (k.Policy == BiosPolicy.Eligible) Assert.All(k.Names, n => Assert.False(BiosKnowledge.NeedsOwnConfirmation(n), n));
        }
        Assert.All(new[] { "secure-boot", "tpm", "memory-profile", "csm", "virtualization" }, id => Assert.Equal(BiosPolicy.Review, BiosKnowledge.All.Single(k => k.Id == id).Policy));
        Assert.All(new[] { "CPU Core Voltage Offset", "DRAM VDD Voltage", "Secure Boot", "fTPM", "Package Power Limit PL1", "tCL", "Load XMP Setting" }, n => Assert.True(BiosKnowledge.NeedsOwnConfirmation(n), n));
    }

    [Fact]
    public void ClassifiesAgainstTheFirmwaresOwnOptionsAndDefaults()
    {
        var r = Review("AMD", true, true, Question("Above 4G Decoding", 1, "Disabled", "Disabled", OnOff), Question("Re-Size BAR Support", 2, "Auto", "Disabled", WithAuto), Question("CPPC", 3, "Disabled", "Auto", WithAuto), Question("Other", 4, "Enabled", "Disabled", OnOff), Question("Plain", 5, "Enabled", "Enabled", OnOff));
        var above = Get(r, "above-4g");
        Assert.Equal((BiosState.OptimizationAvailable, "Enabled", true), (above.State, above.Change!.To, above.Safe));
        Assert.Equal(BiosState.PotentiallyConflicting, Get(r, "rebar").State); // on, but Above 4G is off
        Assert.Contains("Above 4G", Get(r, "rebar").Detail);
        var cppc = Get(r, "cppc");
        Assert.Equal((BiosState.UserCustomized, false), (cppc.State, cppc.Safe)); // somebody's choice: offered, never ticked
        Assert.Equal(BiosState.Unsupported, Get(r, "csm").State);
        Assert.DoesNotContain(r.Findings, f => f.Known!.Cpu == "Intel");
        Assert.Equal(["Other: Enabled"], r.Customized);
        Assert.Equal(1, r.AtDefault);
    }

    [Fact]
    public void NeverProposesWhatCouldStopWindowsFromStarting()
    {
        var q = Question("Above 4G Decoding", 1, "Disabled", "Disabled", OnOff);
        Assert.Null(Get(Review("AMD", true, false, q), "above-4g").Change);
        Assert.Null(Get(Review("AMD", true, null, q), "above-4g").Change);
        Assert.Equal(BiosState.Unsupported, Get(Review("AMD", false, true, q), "above-4g").State);
        // The board's default isn't always in the export. Then it is offered, but not ticked.
        Assert.False(Get(Review("AMD", true, true, Question("Above 4G Decoding", 1, "Disabled", null, OnOff)), "above-4g").Safe);
        // A value the firmware doesn't list is never made up.
        var odd = Get(Review("AMD", true, true, Question("Above 4G Decoding", 1, "Off", "Off", "Off", "On")), "above-4g");
        Assert.Equal((BiosState.Unknown, null), (odd.State, odd.Change));
        var security = Get(Review("AMD", true, true, Question("Secure Boot", 1, "Disabled", "Disabled", OnOff)), "secure-boot");
        Assert.False(security.Safe);
        // The same question twice, disagreeing.
        Assert.Equal(BiosState.PotentiallyConflicting, Get(Review("AMD", true, true, q, Question("Above 4G Decoding", 2, "Enabled", "Disabled", OnOff)), "above-4g").State);
    }

    [Fact]
    public void ScanSaysWhyThereIsNoBiosDataAndDistrustsOldReads()
    {
        var (items, _, why) = PcScan.BiosChecks(null, null, null, DateTime.Now);
        Assert.Empty(items);
        Assert.Contains("SCEWIN", why);
        var script = NvramScript.Parse("HIICrc32= 1\r\n\r\n" + Question("CPPC", 3, "Auto", "Auto", WithAuto));
        var pc = new BiosContext(new BiosHardware { CpuVendor = "AMD" }, true, true);
        CheckStatus Status(DateTime read) => PcScan.BiosChecks(script, new() { Created = read }, null, DateTime.Now.AddHours(-1), pc).Items.Single(i => i.Id == "bios.cppc").Status;
        Assert.Equal(CheckStatus.Applied, Status(DateTime.Now));
        Assert.Equal(CheckStatus.Unverifiable, Status(DateTime.Now.AddDays(-1)));
    }
}

[Collection("registry")]
public class MasterProfileTests
{
    private static MasterPlan Plan(HardwareProfile h, Func<Tweak, TweakState>? state = null, Guid? plan = null, PlaybookCatalog? c = null) => MasterProfile.Build(h, state ?? (_ => TweakState.NotApplied), plan ?? PowerService.HighPerformance, c);

    [Fact]
    public void ListsEverySettingOnceAndCoversEveryProfile()
    {
        var p = Plan(new());
        Assert.Equal(p.Items.Count, p.Items.Select(i => i.Id).Distinct().Count());
        foreach (var id in TweakProfiles.BuiltIn().SelectMany(b => b.Tweaks)) Assert.Contains(p.Items, i => i.Id == id && i.From.Count > 0);
        Assert.All(p.In(MasterUse.Included).Where(i => i.Tweak != null), i => Assert.True(i.Tweak!.Recommended == true && !i.Tweak.Retired));
        Assert.True(p.Duplicates > 0);
        var ids = p.In(MasterUse.Included).Select(i => i.Id).ToHashSet();
        Assert.All(p.In(MasterUse.Included).Where(i => i.Tweak != null), i => Assert.DoesNotContain(i.Tweak!.Conflicts, ids.Contains));
        Assert.All(p.Items, i => Assert.DoesNotMatch("(?i)overclock|undervolt|voltage|curve optimi", i.Name));
    }

    [Fact]
    public void PowerPlanOnlyWhereTheHardwareNeedsIt()
    {
        MasterUse Use(HardwareProfile h) => Plan(h).Items.Single(i => i.IsPowerPlan).Use;
        Assert.Equal(MasterUse.Excluded, Use(new() { CpuName = "AMD Ryzen 7 7800X3D", Hybrid = false }));
        Assert.Equal(MasterUse.Included, Use(new() { CpuName = "AMD Ryzen 9 9950X3D", Hybrid = false }));
        Assert.Equal(MasterUse.Included, Use(new() { CpuName = "Intel Core i7", CpuVendor = "Intel", Hybrid = true }));
        Assert.Equal(MasterUse.Included, Use(new() { Battery = true }));
        var gpus = Plan(new() { Gpus = [new(GpuVendor.Amd, "Radeon", "1", null, "", null)] });
        Assert.DoesNotContain(gpus.HardwareNotes, n => n.Contains("NVIDIA"));
    }

    [Fact]
    public void UnavailableSettingsAreLeftOutWithTheReason()
    {
        var p = Plan(new(), t => t.Id == "network.llmnr" ? new(TweakStatus.Unavailable, "Not here") : TweakState.NotApplied);
        var i = p.Items.Single(x => x.Id == "network.llmnr");
        Assert.Equal((MasterUse.Excluded, "Not here"), (i.Use, i.Reason));
        Assert.DoesNotContain(p.Missing, m => m.Id == i.Id);
    }

    [Fact]
    public async Task ApplyRefusesStrangersAndRestorePutsThePlanBack()
    {
        using var env = new TestEnv();
        var pc = new FakePc { Hardware = new() { CpuName = "AMD Ryzen 9 9950X3D", Hybrid = false }, ActivePlan = PowerService.HighPerformance };
        var set = new List<Guid>();
        Task Set(Guid g) { set.Add(g); return Task.CompletedTask; }
        var r = await MasterProfile.ApplyAsync(new() { Tweaks = ["no.such-tweak", "privacy.background-apps"], PowerPlan = true }, new(), null, default, pc, Set);
        Assert.Equal([false, false, true], r.Results.Select(x => x.Success)); // unknown, not recommended, plan
        Assert.Equal([PowerService.Balanced], set);
        Assert.Equal(PowerService.HighPerformance, MasterProfile.Latest()!.PreviousPlan);
        // Chosen by hand since: left alone.
        Assert.Contains("another plan", (await MasterProfile.RestoreAsync(r.RunId!, new(), Set, PowerService.PowerSaver)).Single().Message);
        Assert.Single(set);
        Assert.Null(MasterProfile.Latest());
        Assert.False((await MasterProfile.RestoreAsync(r.RunId!, new(), Set)).Single().Success);
    }

    [Fact]
    public void OnlyPlainMissingSettingsAreTickedForYou()
    {
        var plain = new CheckItem { Id = "x", Title = "x", Area = CheckArea.Performance, Status = CheckStatus.NotApplied, Fix = FixKind.Playbook };
        Assert.True(plain.Suggested);
        Assert.False((plain with { Status = CheckStatus.Incorrect }).Suggested);
        Assert.False((plain with { Status = CheckStatus.Conflicting }).Suggested);
        Assert.False((plain with { Status = CheckStatus.Unverifiable }).Suggested);
        Assert.False((plain with { Area = CheckArea.Qol }).Suggested);
        Assert.False((plain with { UserChoice = true }).Suggested);
        Assert.False((plain with { Deliberate = true }).Suggested);
        Assert.False((plain with { Fix = FixKind.Manual }).Suggested);
    }

    [Fact]
    public void ProblemsAreListedWorstFirstAndUnknownIsNotAProblem()
    {
        CheckItem Item(CheckStatus s) => new() { Id = s.ToString(), Title = "x", Status = s };
        var order = new[] { CheckStatus.Unsupported, CheckStatus.Applied, CheckStatus.Unverifiable, CheckStatus.NotApplied, CheckStatus.Incorrect, CheckStatus.Conflicting }.Select(Item).OrderBy(ScanText.Order).Select(i => i.Status);
        Assert.Equal([CheckStatus.Conflicting, CheckStatus.Incorrect, CheckStatus.NotApplied, CheckStatus.Unverifiable, CheckStatus.Applied, CheckStatus.Unsupported], order);
        Assert.False(Item(CheckStatus.Unverifiable).IsProblem);
    }

    [Fact]
    public async Task RestorePutsThePreviousPlanBack()
    {
        using var env = new TestEnv();
        var pc = new FakePc { Hardware = new() { Hybrid = true }, ActivePlan = PowerService.HighPerformance };
        var set = new List<Guid>();
        Task Set(Guid g) { set.Add(g); return Task.CompletedTask; }
        var r = await MasterProfile.ApplyAsync(new() { PowerPlan = true }, new(), null, default, pc, Set);
        Assert.All(await MasterProfile.RestoreAsync(r.RunId!, new(), Set, PowerService.Balanced), x => Assert.True(x.Success));
        Assert.Equal([PowerService.Balanced, PowerService.HighPerformance], set);
    }
}
