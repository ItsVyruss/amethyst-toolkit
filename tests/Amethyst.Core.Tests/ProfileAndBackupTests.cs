using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;
using Amethyst.Core.Services;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

[Collection("registry")]
public class ProfileAndBackupTests
{
    private static DefinitionCatalog Catalog(string key) => DefinitionCatalog.Load([("t.json", $$"""
        { "id": "t", "title": "T", "group": "windows", "tweaks": [
          { "id": "t.a", "name": "A", "description": "d", "impact": "i", "audit": "verified", "technical": "x", "effect": "x", "registry": [ { "path": "{{key.Replace("\\", "\\\\")}}\\Sub", "name": "A", "type": "dword", "value": "1", "default": null } ] },
          { "id": "t.b", "name": "B", "description": "d", "impact": "i", "audit": "verified", "technical": "x", "effect": "x", "registry": [ { "path": "{{key.Replace("\\", "\\\\")}}", "name": "B", "type": "dword", "value": "1", "default": null } ] },
          { "id": "t.old", "name": "Old", "description": "d", "impact": "i", "audit": "obsolete", "retired": true, "retiredReason": "gone", "registry": [ { "path": "{{key.Replace("\\", "\\\\")}}", "name": "O", "type": "dword", "value": "1", "default": null } ] }
        ] }
        """)]);

    // ---------- Profiles ----------

    [Fact]
    public void Built_in_profiles_only_use_offered_verified_tweaks()
    {
        var catalog = DefinitionCatalog.LoadEmbedded();
        var profiles = TweakProfiles.BuiltIn(catalog);
        Assert.Equal(["windows-default", "recommended", "gaming", "low-background", "max-performance", "productivity"], profiles.Select(p => p.Id));
        foreach (var p in profiles)
            foreach (var id in p.Tweaks)
            {
                var t = catalog.Find(id);
                Assert.True(t is { Retired: false, Kind: TweakKind.Toggle }, $"{p.Id}: {id}");
                Assert.NotEqual(AuditClass.Unverified, t!.Audit);
                Assert.NotEqual(Risk.Advanced, t.Risk);
            }
    }

    [Fact]
    public void Plan_applies_what_is_missing_and_only_reverts_amethysts_own_changes_when_asked()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env.RegKey);
        var states = new Dictionary<string, TweakState> { ["t.a"] = TweakState.NotApplied, ["t.b"] = TweakState.Applied };
        var profile = TweakProfiles.Create("P", "", ["t.a", "t.old", "nope"]);

        var plan = TweakProfiles.Plan(profile, states, new HashSet<string> { "t.b" }, catalog: catalog);
        Assert.Equal(["t.a"], plan.Apply.Select(t => t.Id));
        Assert.Equal(["t.old", "nope"], plan.Unknown);
        Assert.Equal(["t.b"], plan.Extra.Select(t => t.Id));
        Assert.Empty(plan.Undo);

        Assert.Equal(["t.b"], TweakProfiles.Plan(profile, states, new HashSet<string> { "t.b" }, revertOthers: true, catalog).Undo.Select(t => t.Id));
        // Applied by something else (no backup): never touched, not even by Windows Default.
        var standard = TweakProfiles.BuiltIn(catalog)[0];
        Assert.False(TweakProfiles.Plan(standard, states, new HashSet<string>(), catalog: catalog).HasChanges);
        // Restoring a profile covers only its own tweaks, and only those with a saved original.
        var ab = TweakProfiles.Create("AB", "", ["t.a", "t.b"]);
        Assert.Empty(TweakProfiles.Restorable(ab, states, new HashSet<string>(), catalog));
        Assert.Equal(["t.b"], TweakProfiles.Restorable(ab, states, new HashSet<string> { "t.a", "t.b" }, catalog).Select(t => t.Id));
        Assert.Empty(TweakProfiles.Restorable(profile, states, new HashSet<string> { "t.b" }, catalog));
        Assert.Equal(["t.b"], TweakProfiles.Plan(standard, states, new HashSet<string> { "t.b" }, catalog: catalog).Undo.Select(t => t.Id));
    }

    [Fact]
    public void Detect_picks_the_largest_fully_applied_profile()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env.RegKey);
        TweakProfile[] all = [TweakProfiles.Create("One", "", ["t.a"]), TweakProfiles.Create("Two", "", ["t.a", "t.b"])];
        var both = new Dictionary<string, TweakState> { ["t.a"] = TweakState.Applied, ["t.b"] = TweakState.Applied };
        Assert.Equal("Two", TweakProfiles.Detect(both, all, catalog)!.Name);
        both["t.b"] = TweakState.NotApplied;
        Assert.Equal("One", TweakProfiles.Detect(both, all, catalog)!.Name);
        both["t.a"] = TweakState.NotApplied;
        Assert.Null(TweakProfiles.Detect(both, all, catalog));
    }

    [Fact]
    public void Profiles_survive_export_and_import_without_replacing_each_other()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env.RegKey);
        var p = TweakProfiles.Create("Mine", "desc", ["t.a", "t.b"]);
        TweakProfiles.Save(p);
        var file = Path.Combine(env.DataDir, "mine.json");
        TweakProfiles.Export(p, file);
        var copy = TweakProfiles.Import(file, out var notes, catalog);
        Assert.Empty(notes);
        Assert.Equal("Mine (2)", copy.Name);
        Assert.Equal(p.Tweaks, copy.Tweaks);
        Assert.Equal(2, TweakProfiles.Saved().Count);
        TweakProfiles.Delete(copy);
        Assert.Equal("Mine", Assert.Single(TweakProfiles.Saved()).Name);
    }

    [Theory]
    [InlineData("not json", "valid JSON")]
    [InlineData("[]", "valid JSON")]
    [InlineData("{}", "isn't an Amethyst profile")]
    [InlineData("""{ "name": "x", "tweaks": null }""", "isn't an Amethyst profile")]
    [InlineData("""{ "name": "x", "schema": 99, "tweaks": ["t.a"] }""", "newer version")]
    [InlineData("""{ "name": "x", "tweaks": ["made.up", null] }""", "None of the tweaks")]
    public void Bad_profile_files_are_refused(string content, string expected)
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.DataDir, "bad.json");
        File.WriteAllText(file, content);
        Assert.Contains(expected, Assert.Throws<InvalidDataException>(() => TweakProfiles.Import(file, out _, Catalog(env.RegKey))).Message);
        Assert.Empty(TweakProfiles.Saved());
    }

    // ---------- Backups ----------

    [Fact]
    public void Backups_record_what_captured_them_and_come_back_from_an_export()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env.RegKey);
        var reg = new RegistryAccess();
        var engine = new TweakEngine(reg);
        var tweak = catalog.Find("t.a")!;
        Assert.True(engine.Apply(tweak).Success);
        var backup = BackupStore.Get("t.a")!;
        Assert.Equal(AppInfo.Version, backup.AppVersion);
        Assert.Equal(WindowsVersion.Build, backup.WindowsBuild);
        Assert.Contains("= 1", Assert.Single(backup.Intended));

        var file = Path.Combine(env.DataDir, "export.json");
        BackupArchive.Export(file);
        BackupStore.Remove("t.a");
        var r = BackupArchive.Import(file, catalog);
        Assert.Equal((1, 0), (r.Added, r.Kept));
        Assert.Empty(r.Skipped);
        // Importing again keeps what is there.
        Assert.Equal((0, 1), (BackupArchive.Import(file, catalog).Added, BackupArchive.Import(file, catalog).Kept));

        Assert.True(engine.Undo(tweak).Success);
        Assert.False(reg.Read(env.RegKey + "\\Sub", "A").Existed);
        Assert.False(reg.KeyExists(env.RegKey + "\\Sub"));
    }

    /// <summary>A rollback writes these values, possibly as administrator, so a file must not be able to choose where.</summary>
    [Fact]
    public void An_imported_backup_cannot_write_anywhere_its_tweak_does_not()
    {
        using var env = new TestEnv();
        var tweak = Catalog(env.RegKey).Find("t.a")!;
        var path = env.RegKey + "\\Sub";
        TweakBackup With(RegistrySnapshot s) => new() { Values = [s] };
        Assert.Null(BackupArchive.Check(tweak, With(new() { Path = path, Name = "A", Existed = true, Kind = "dword", Data = "5" })));
        Assert.Null(BackupArchive.Check(tweak, With(new() { Path = path, Name = "a", CreatedKey = path })));
        Assert.NotNull(BackupArchive.Check(tweak, With(new() { Path = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Name = "A", Existed = true, Kind = "string", Data = "evil.exe" })));
        Assert.NotNull(BackupArchive.Check(tweak, With(new() { Path = path, Name = "Other", Existed = true, Kind = "dword", Data = "5" })));
        Assert.NotNull(BackupArchive.Check(tweak, With(new() { Path = path, Name = "A", CreatedKey = @"HKCU\Software\Microsoft" })));
        Assert.NotNull(BackupArchive.Check(tweak, With(new() { Path = path, Name = "A", Existed = true, Kind = "dword", Data = "not a number" })));
        Assert.NotNull(BackupArchive.Check(tweak, With(new() { Path = path, Name = "A", Existed = true, Kind = "made-up", Data = "1" })));
        Assert.NotNull(BackupArchive.Check(tweak, With(new() { Path = "nonsense", Name = "A" })));
        Assert.NotNull(BackupArchive.Check(tweak, new TweakBackup()));
        Assert.NotNull(BackupArchive.Check(tweak, null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ broken")]
    [InlineData("{}")]
    [InlineData("""{ "kind": "something else" }""")]
    [InlineData("""{ "kind": "amethyst-backup", "schema": 99 }""")]
    [InlineData("""{ "kind": "amethyst-backup", "tweaks": null }""")]
    public void Bad_backup_files_are_refused_and_change_nothing(string content)
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.DataDir, "bad.json");
        File.WriteAllText(file, content);
        Assert.Throws<InvalidDataException>(() => BackupArchive.Import(file, Catalog(env.RegKey)));
        Assert.Empty(BackupStore.All());
    }

    [Fact]
    public void Service_originals_are_never_replaced()
    {
        using var env = new TestEnv();
        Assert.True(ServiceBackups.AddIfMissing("Demo", new ServiceBackup { Start = ServiceStart.Manual }));
        Assert.False(ServiceBackups.AddIfMissing("demo", new ServiceBackup { Start = ServiceStart.Disabled }));
        Assert.Equal(ServiceStart.Manual, ServiceBackups.All()["DEMO"].Start);
    }

    // ---------- Services ----------

    [Fact]
    public void Service_list_reads_real_services_and_locks_essential_ones()
    {
        var list = ServiceManager.List();
        Assert.True(list.Count > 50);
        var rpc = list.Single(s => s.Name == "RpcSs");
        Assert.True(rpc.Running);
        Assert.NotEmpty(rpc.RequiredBy);
        Assert.Equal(ServiceSafety.Locked, rpc.Advice.Safety);
        foreach (var name in new[] { "wuauserv", "mpssvc", "BFE", "Audiosrv", "Dhcp", "Dnscache", "PlugPlay", "WinDefend", "CryptSvc" })
            if (list.FirstOrDefault(s => s.Name == name) is { } s) Assert.True(s.Advice.Safety == ServiceSafety.Locked, name);
        // Nothing another locked service needs may be offered as optional without saying what it is for.
        Assert.All(list, s => Assert.False(string.IsNullOrWhiteSpace(s.Advice.Reason), s.Name));
    }

    [Fact]
    public void Locked_and_missing_services_are_refused_before_anything_is_written()
    {
        using var env = new TestEnv();
        Assert.False(ServiceManager.SetStart("RpcSs", ServiceStart.Disabled).Success);
        Assert.False(ServiceManager.SetStart("No such service", ServiceStart.Disabled).Success);
        Assert.False(ServiceManager.Restore("RpcSs").Success);
        Assert.Empty(ServiceBackups.All());
    }

    [Theory]
    [InlineData("vgc", "Vanguard", @"C:\Program Files\Riot Vanguard\vgc.exe", ServiceSafety.Locked)]
    [InlineData("Foo", "Contoso Antivirus", @"C:\Program Files\Contoso\av.exe", ServiceSafety.Locked)]
    [InlineData("FooUpdate", "Foo Update", @"""C:\Program Files\Foo\update.exe"" /svc", ServiceSafety.ThirdParty)]
    [InlineData("Spooler", "Print Spooler", @"C:\Windows\System32\spoolsv.exe", ServiceSafety.Optional)]
    [InlineData("Unknown", "Unknown", @"C:\Windows\system32\svchost.exe -k x", ServiceSafety.Locked)]
    public void Classification(string name, string display, string path, ServiceSafety expected) =>
        Assert.Equal(expected, ServiceCatalog.Classify(new ServiceInfo { Name = name, DisplayName = display, BinaryPath = path, IsMicrosoft = ServiceCatalog.IsInWindowsFolder(path) }).Safety);

    [Fact]
    public void Optional_and_locked_lists_do_not_overlap()
    {
        foreach (var name in ServiceCatalog.Optional.Keys)
            Assert.Equal(ServiceSafety.Optional, ServiceCatalog.Classify(new ServiceInfo { Name = name, IsMicrosoft = true }).Safety);
    }
}
