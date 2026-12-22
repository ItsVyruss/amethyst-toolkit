using System.Diagnostics;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using System.Security.AccessControl;
using Microsoft.Win32;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Registry;

namespace Amethyst.Core.Tests;

[Collection("registry")]
public class PlaybookTests
{
    /// <summary>Writes a small playbook in AME's documented layout.</summary>
    internal static string MakePlaybook(string dir, string version, string regKey, bool extraAction = false, string moreActions = "")
    {
        Directory.CreateDirectory(Path.Combine(dir, "Configuration", "Tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "Executables"));
        File.WriteAllText(Path.Combine(dir, "playbook.conf"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Playbook>
              <Name>Amethyst Test</Name>
              <Username>tester</Username>
              <Title>Amethyst Test Playbook</Title>
              <ShortDescription>Test</ShortDescription>
              <Description>A playbook used by the test suite.</Description>
              <Details>Details</Details>
              <Version>{version}</Version>
              <UniqueId>6f1c2a3b-0000-4000-8000-000000000001</UniqueId>
              <Git>https://github.com/example/amethyst-test-playbook</Git>
              <FeaturePages>
                <CheckboxPage Description="Extras">
                  <Options>
                    <CheckboxOption><Text>Enable extra</Text><Name>extra</Name><IsChecked>true</IsChecked></CheckboxOption>
                    <CheckboxOption IsChecked="false"><Text>Unchecked thing</Text><Name>other</Name></CheckboxOption>
                  </Options>
                </CheckboxPage>
              </FeaturePages>
            </Playbook>
            """);
        File.WriteAllText(Path.Combine(dir, "Configuration", "main.yml"), """
            title: Main
            actions:
              - !writeStatus: {status: 'Working'}
              - !task: {path: 'Tasks/registry.yml'}
              - !task: {path: 'Tasks/options.yml'}
              - !systemPackage: {name: 'Something*'}
            """);
        var extra = extraAction ? $"  - !registryValue: {{path: '{regKey}', value: 'Gamma', type: REG_DWORD, data: '3'}}" : "";
        File.WriteAllText(Path.Combine(dir, "Configuration", "Tasks", "registry.yml"), $$"""
            title: Registry
            actions:
              - !registryValue: {path: '{{regKey}}', value: 'Alpha', type: REG_DWORD, data: '1'}
              - !registryValue: {path: '{{regKey}}\Sub', value: 'Beta', type: REG_SZ, data: 'hello'}
              - !registryKey: {path: '{{regKey}}\ToDelete', operation: delete}
              - !registryValue: {path: '{{regKey}}', value: 'OldBuild', type: REG_DWORD, data: '1', builds: ['<10000']}
            {{extra}}
            {{moreActions}}
            """);
        File.WriteAllText(Path.Combine(dir, "Configuration", "Tasks", "options.yml"), $$"""
            title: Options
            option: 'extra'
            actions:
              - !registryValue: {path: '{{regKey}}', value: 'Extra', type: REG_DWORD, data: '1'}
              - !registryValue: {path: '{{regKey}}', value: 'NotOther', type: REG_DWORD, data: '1', option: '!other'}
            """);
        return dir;
    }

    internal static string? SevenZip()
    {
        foreach (var candidate in new[] { @"C:\Program Files\7-Zip\7z.exe", "7z.exe" })
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(candidate, "i") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
                p!.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return candidate;
            }
            catch { }
        }
        return null;
    }

    internal static string Pack(string folder, string output, bool encryptHeaders)
    {
        var sz = SevenZip() ?? throw new InvalidOperationException("7-Zip is needed to build test archives");
        var args = $"a -t7z -p{ApbxArchive.Password} {(encryptHeaders ? "-mhe=on" : "")} \"{output}\" \"{folder}\\*\"";
        using var p = Process.Start(new ProcessStartInfo(sz, args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return output;
    }

    /// <summary>A list that contains itself, used as a key, used to end the whole app (GHSA-r5w3-c3gf-w53h).</summary>
    [Fact]
    public void A_self_referencing_task_file_cannot_crash_the_app()
    {
        using var env = new TestEnv();
        var dir = MakePlaybook(Path.Combine(env.DataDir, "loop"), "1", env.RegKey);
        File.WriteAllText(Path.Combine(dir, "Configuration", "Tasks", "registry.yml"), "? &a [*a]\n: x\n");
        // Refused or skipped are both fine; reaching the next line is the point.
        var error = Record.Exception(() => PlaybookParser.Parse(dir));
        Assert.True(error is null or YamlDotNet.Core.YamlException or InvalidDataException, error?.ToString());
    }

    [Fact]
    public void Parses_config_tasks_tags_and_conditions()
    {
        using var env = new TestEnv();
        var dir = MakePlaybook(Path.Combine(env.DataDir, "pb"), "1.0", env.RegKey);
        var parsed = PlaybookParser.Parse(dir);
        Assert.Equal("Amethyst Test Playbook", parsed.Config.DisplayName);
        Assert.Equal("1.0", parsed.Config.Version);
        Assert.Equal(2, parsed.Config.Options.Count);
        Assert.True(parsed.Config.Options.Single(o => o.Name == "extra").DefaultOn);
        Assert.Equal(["writeStatus", "registryValue", "registryValue", "registryKey", "registryValue", "registryValue", "registryValue", "systemPackage"],
            parsed.Actions.Select(a => a.Type).ToList());
        var extra = parsed.Actions.Single(a => a.P("value") == "Extra");
        Assert.Equal(["extra"], extra.Options);
        Assert.Equal("Tasks/options.yml", extra.SourceFile);
        Assert.Contains("!other", parsed.Actions.Single(a => a.P("value") == "NotOther").Options);
    }

    [Theory]
    [InlineData(new[] { "22621" }, 22621, true)]
    [InlineData(new[] { "22621", "22631" }, 22631, true)]
    [InlineData(new[] { "22621" }, 22631, false)]
    [InlineData(new[] { ">=22000" }, 22631, true)]
    [InlineData(new[] { ">=22000", "!>22625" }, 22631, false)]
    [InlineData(new[] { "<22000" }, 19045, true)]
    [InlineData(new[] { "!22631" }, 22631, false)]
    public void Build_rules(string[] rules, int build, bool expected) =>
        Assert.Equal(expected, PlaybookParser.BuildMatches(rules, build));

    [Fact]
    public void Option_conditions()
    {
        var a = new PlaybookAction { Options = ["extra", "!other"] };
        Assert.True(PlaybookParser.Applies(a, new HashSet<string> { "extra" }, 22631, out _));
        Assert.False(PlaybookParser.Applies(a, new HashSet<string> { "extra", "other" }, 22631, out _));
        Assert.False(PlaybookParser.Applies(a, new HashSet<string>(), 22631, out var reason));
        Assert.Contains("extra", reason);
    }

    [Fact]
    public void Versions_compare_numerically()
    {
        Assert.True(VersionCompare.Compare("0.10", "0.9") > 0);
        Assert.True(VersionCompare.Compare("v1.2.0", "1.2") == 0);
        Assert.True(VersionCompare.Compare("1", "1.0.1") < 0);
    }

    [Fact]
    public void Solid_archive_with_many_files_extracts_every_file_quickly()
    {
        if (SevenZip() == null) return;
        using var env = new TestEnv();
        var src = MakePlaybook(Path.Combine(env.DataDir, "many"), "1.0", env.RegKey);
        var extra = Path.Combine(src, "Configuration", "Extra", "Deep");
        Directory.CreateDirectory(extra);
        // Entry-by-entry extraction re-decompressed the solid block for every file: quadratic in the file count.
        for (var i = 0; i < 600; i++) File.WriteAllText(Path.Combine(extra, $"f{i}.txt"), string.Concat(Enumerable.Repeat($"file {i};", 2000)));
        var apbx = Pack(src, Path.Combine(env.DataDir, "many.apbx"), encryptHeaders: true);

        var dest = Path.Combine(env.DataDir, "out");
        var sw = Stopwatch.StartNew();
        ApbxArchive.Extract(apbx, dest);
        sw.Stop();

        var expected = Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(src, f)).OrderBy(f => f).ToList();
        var actual = Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dest, f)).OrderBy(f => f).ToList();
        Assert.Equal(expected, actual);
        foreach (var rel in expected) Assert.Equal(File.ReadAllBytes(Path.Combine(src, rel)), File.ReadAllBytes(Path.Combine(dest, rel)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"Extracting took {sw.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public async Task Import_apply_rollback_and_update_diff()
    {
        if (SevenZip() == null) return; // archives can't be built without 7-Zip
        using var env = new TestEnv();
        var reg = new RegistryAccess();
        reg.Write(env.RegKey + @"\ToDelete", "Keep", "string", "me");
        reg.Write(env.RegKey, "Alpha", "dword", "5");

        var v1 = Pack(MakePlaybook(Path.Combine(env.DataDir, "src1"), "1.0", env.RegKey), Path.Combine(env.DataDir, "test-1.0.apbx"), encryptHeaders: true);
        var import = PlaybookLibrary.Import(v1);
        Assert.True(import.NewPlaybook);
        Assert.Equal("1.0", import.Entry.ActiveVersion);
        Assert.Equal(["extra"], import.Entry.SelectedOptions);
        Assert.True(PlaybookLibrary.Import(v1).AlreadyHad);
        Assert.Equal("5", reg.Read(env.RegKey, "Alpha").Data); // importing applied nothing

        var job = new PlaybookApplyJob { PlaybookId = import.Entry.Id, Version = "1.0", Options = import.Entry.SelectedOptions };
        var outcome = await new PlaybookExecutor(reg).ApplyAsync(job);
        var run = PlaybookExecutor.Runs(import.Entry.Id).Single();
        Assert.Equal("1", reg.Read(env.RegKey, "Alpha").Data);
        Assert.Equal("hello", reg.Read(env.RegKey + @"\Sub", "Beta").Data);
        Assert.False(reg.KeyExists(env.RegKey + @"\ToDelete"));
        Assert.Equal("1", reg.Read(env.RegKey, "Extra").Data);
        Assert.False(reg.Read(env.RegKey, "OldBuild").Existed);
        Assert.Equal(1, run.Count(ActionOutcome.Unsupported));     // systemPackage
        Assert.Equal(1, run.Count(ActionOutcome.Skipped));         // build-restricted action
        Assert.Equal(0, run.Count(ActionOutcome.Failed));
        // The unsupported systemPackage action means the PC didn't get the whole playbook.
        Assert.False(outcome.Results.Single().Success);
        Assert.Equal(OperationOutcome.Partial, PlaybookExecutor.ResultOf(run));
        Assert.Contains("1 unsupported", outcome.Results.Single().Message);

        var rollback = new PlaybookExecutor(reg).Rollback(run.RunId).Single();
        Assert.True(rollback.Success, rollback.Message);
        Assert.Equal("5", reg.Read(env.RegKey, "Alpha").Data);
        Assert.False(reg.KeyExists(env.RegKey + @"\Sub"));
        Assert.Equal("me", reg.Read(env.RegKey + @"\ToDelete", "Keep").Data);
        Assert.False(reg.Read(env.RegKey, "Extra").Existed);

        // A new version is imported beside the old one and does not become active by itself.
        var v2 = Pack(MakePlaybook(Path.Combine(env.DataDir, "src2"), "1.1", env.RegKey, extraAction: true), Path.Combine(env.DataDir, "test-1.1.apbx"), encryptHeaders: false);
        var second = PlaybookLibrary.Import(v2);
        Assert.False(second.NewPlaybook);
        Assert.Equal("1.0", second.Entry.ActiveVersion);
        Assert.Equal(2, second.Entry.Versions.Count);
        var (changes, conf) = PlaybookDiff.Compare(PlaybookLibrary.Load(second.Entry.Id, "1.0"), PlaybookLibrary.Load(second.Entry.Id, "1.1"));
        Assert.Single(changes);
        Assert.Contains("Gamma", changes[0].Summary);
        Assert.Contains(conf, c => c.StartsWith("Version"));
    }

    [Fact]
    public async Task Missing_and_protected_registry_entries_are_skipped_and_checks_track_changes()
    {
        if (SevenZip() == null) return;
        using var env = new TestEnv();
        var reg = new RegistryAccess();
        reg.Write(env.RegKey + @"\ToDelete", "Keep", "string", "me");
        var locked = env.RegKey + @"\Locked";
        reg.Write(locked, "Seed", "dword", "1");
        // A key the current user may read but not write, like the keys Windows protects with TrustedInstaller.
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = new RegistryAccessRule(user, RegistryRights.SetValue | RegistryRights.CreateSubKey, AccessControlType.Deny);
        RegistryKey OpenForAcl() => Microsoft.Win32.Registry.CurrentUser.OpenSubKey(locked[5..], RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions | RegistryRights.ReadKey)!;
        using (var k = OpenForAcl())
        {
            var acl = k.GetAccessControl();
            acl.AddAccessRule(deny);
            k.SetAccessControl(acl);
        }
        try
        {
            var more = $$"""
                  - !registryValue: {path: '{{env.RegKey}}', value: 'Ghost', operation: delete}
                  - !registryKey: {path: '{{env.RegKey}}\NoSuchKey', operation: delete}
                  - !registryValue: {path: '{{locked}}', value: 'Blocked', type: REG_DWORD, data: '1'}
                  - !registryValue: {path: '{{env.RegKey}}', value: 'Bad', type: REG_DWORD, data: 'not a number'}
                """;
            var apbx = Pack(MakePlaybook(Path.Combine(env.DataDir, "src"), "1.0", env.RegKey, moreActions: more), Path.Combine(env.DataDir, "skip.apbx"), encryptHeaders: false);
            var entry = PlaybookLibrary.Import(apbx).Entry;
            await new PlaybookExecutor(reg).ApplyAsync(new PlaybookApplyJob { PlaybookId = entry.Id, Version = "1.0", Options = entry.SelectedOptions });
            var run = PlaybookExecutor.Runs(entry.Id).Single();

            var ghost = run.Actions.Single(a => a.Summary.Contains("Ghost"));
            Assert.Equal((ActionOutcome.Skipped, "missing"), (ghost.Outcome, ghost.SkipKind));
            var noKey = run.Actions.Single(a => a.Summary.Contains("NoSuchKey"));
            Assert.Equal((ActionOutcome.Skipped, "missing"), (noKey.Outcome, noKey.SkipKind));
            var blocked = run.Actions.Single(a => a.Summary.Contains("Blocked"));
            Assert.Equal((ActionOutcome.Skipped, "protected"), (blocked.Outcome, blocked.SkipKind));
            Assert.False(reg.Read(locked, "Blocked").Existed);
            // Bad data is the playbook's mistake, not a missing entry: it still fails.
            Assert.Equal(ActionOutcome.Failed, run.Actions.Single(a => a.Summary.Contains("Bad")).Outcome);
            Assert.Equal(1, run.Actions.Count(a => a.Outcome == ActionOutcome.Skipped && !a.SkippedOnThisPc)); // the build rule
            Assert.Contains("3 skipped (not found or protected)", PlaybookExecutor.Summarize(run));
            Assert.DoesNotContain(run.Rollback, r => r.Values.Any(v => v.Name is "Ghost" or "Blocked") || r.Path?.EndsWith("NoSuchKey") == true);

            // Everything applied is still in place.
            var exec = new PlaybookExecutor(reg);
            var report = await exec.CheckAsync(run.RunId);
            Assert.Equal(5, report.Total); // Alpha, Sub\Beta, ToDelete, Extra, NotOther
            Assert.Equal(5, report.InPlace);
            Assert.Empty(report.Reverted);

            // Something changes two of them back.
            reg.Write(env.RegKey, "Alpha", "dword", "7");
            reg.Write(env.RegKey + @"\ToDelete", "Keep", "string", "again");
            report = await exec.CheckAsync(run.RunId);
            Assert.Equal(3, report.InPlace);
            Assert.Equal(2, report.Reverted.Count);
            Assert.Contains(report.Reverted, r => r.Contains("Alpha") && r.Contains("now 7"));
            Assert.Contains(report.Reverted, r => r.Contains("deleted key is back"));
            Assert.Equal(3, PlaybookExecutor.Runs(entry.Id).Single().LastCheck!.InPlace); // saved for the History line

            // Runs saved before checks were recorded fall back to the playbook's definitions.
            var file = Path.Combine(PlaybookLibrary.RunsDir(entry.Id), run.RunId + ".json");
            var old = Json.Load<PlaybookRun>(file)!;
            foreach (var a in old.Actions) a.Checks = null;
            Json.Save(file, old);
            report = await exec.CheckAsync(run.RunId);
            Assert.Equal((5, 3), (report.Total, report.InPlace));
        }
        finally
        {
            using var k = OpenForAcl();
            var acl = k.GetAccessControl();
            acl.RemoveAccessRule(deny);
            k.SetAccessControl(acl);
        }
    }

    [Fact]
    public void Disabled_actions_keep_their_key_across_versions()
    {
        using var env = new TestEnv();
        var a = PlaybookParser.Parse(MakePlaybook(Path.Combine(env.DataDir, "a"), "1", env.RegKey));
        var b = PlaybookParser.Parse(MakePlaybook(Path.Combine(env.DataDir, "b"), "2", env.RegKey, extraAction: true));
        Assert.Equal(a.Actions.Single(x => x.P("value") == "Alpha").Key, b.Actions.Single(x => x.P("value") == "Alpha").Key);
    }

    [Fact]
    public void Protected_paths_are_refused()
    {
        Assert.True(PlaybookExecutor.IsProtectedPath(@"C:\"));
        Assert.True(PlaybookExecutor.IsProtectedPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
        Assert.False(PlaybookExecutor.IsProtectedPath(Path.Combine(Path.GetTempPath(), "x.txt")));
    }

    [Fact]
    public void Checkbox_options_default_to_checked_and_radio_options_follow_DefaultOption()
    {
        var dir = Directory.CreateTempSubdirectory("amethyst-conf-").FullName;
        var path = Path.Combine(dir, "playbook.conf");
        File.WriteAllText(path, """
            <?xml version="1.0" encoding="utf-8"?>
            <Playbook>
              <Name>T</Name><Version>1.0</Version>
              <FeaturePages>
                <CheckboxPage Description="Extras">
                  <Options>
                    <CheckboxOption><Text>A</Text><Name>a</Name></CheckboxOption>
                    <CheckboxOption><Text>B</Text><Name>b</Name><IsChecked>false</IsChecked></CheckboxOption>
                    <CheckboxOption IsChecked="false"><Text>C</Text><Name>c</Name></CheckboxOption>
                  </Options>
                </CheckboxPage>
                <RadioPage Description="Pick" DefaultOption="y">
                  <Options>
                    <RadioOption><Text>X</Text><Name>x</Name></RadioOption>
                    <RadioOption><Text>Y</Text><Name>y</Name></RadioOption>
                  </Options>
                </RadioPage>
              </FeaturePages>
            </Playbook>
            """);
        var options = PlaybookConfig.Load(path).Options.ToDictionary(o => o.Name, o => o.DefaultOn);
        Assert.True(options["a"]);
        Assert.False(options["b"]);
        Assert.False(options["c"]);
        Assert.False(options["x"]);
        Assert.True(options["y"]);
        Directory.Delete(dir, true);
    }
}
