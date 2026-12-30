using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Nvidia;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Registry;
using Amethyst.Core.Services;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

/// <summary>What happens when something goes wrong: locked and damaged files, interrupted runs, programs that hang, planted files.</summary>
[Collection("registry")]
public class ReliabilityTests
{
    private sealed class Box { public List<string> Items { get; set; } = []; }

    // ---------- Stored files ----------

    [Fact]
    public void A_locked_backup_file_is_an_error_and_never_replaced_by_an_empty_one()
    {
        using var env = new TestEnv();
        BackupStore.AddIfMissing("first", new TweakBackup { Captured = DateTime.Now });
        var file = Path.Combine(AppPaths.Backups, "tweaks.json");
        var before = File.ReadAllBytes(file);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => BackupStore.AddIfMissing("second", new TweakBackup()));
            Assert.ThrowsAny<IOException>(() => BackupStore.Remove("first"));
            Assert.Null(Json.Load<Dictionary<string, TweakBackup>>(file)); // only for showing
        }
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task A_file_someone_holds_for_a_moment_is_waited_for()
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.DataDir, "box.json");
        Json.Save(file, new Box { Items = ["a"] });
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Run(async () => { await Task.Delay(120); held.Dispose(); });
        Assert.Equal(["a"], Json.LoadStored<Box>(file)!.Items);
        await release;
        held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); // a reader that doesn't allow replacing it
        release = Task.Run(async () => { await Task.Delay(120); held.Dispose(); });
        Json.Save(file, new Box { Items = ["b"] });
        await release;
        Assert.Equal(["b"], Json.LoadStored<Box>(file)!.Items);
        Assert.Empty(Directory.GetFiles(env.DataDir, "*.tmp"));
    }

    [Fact]
    public void Changes_made_at_the_same_time_are_all_kept()
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.DataDir, "box.json");
        // Without the in-process lock the stores have, this is what two processes do to each other.
        Parallel.For(0, 24, new ParallelOptions { MaxDegreeOfParallelism = 6 }, i =>
        {
            using var hold = Json.Hold(file);
            var box = Json.LoadStored<Box>(file) ?? new();
            box.Items.Add(i.ToString());
            Json.Save(file, box, durable: false);
        });
        Assert.Equal(24, Json.LoadStored<Box>(file)!.Items.Distinct().Count());
        Assert.False(File.Exists(file + ".lock"));
    }

    [Fact]
    public void Settings_from_a_damaged_or_hand_edited_file_are_usable()
    {
        using var env = new TestEnv();
        File.WriteAllText(AppPaths.SettingsFile, """{ "theme": null, "startPage": null, "gamingMode": "sometimes", "logDays": -5, "gpuDebloat": null }""");
        var s = AppSettings.Read();
        Assert.Equal(("amethyst", "dashboard", "auto", 0), (s.Theme, s.StartPage, s.GamingMode, s.LogDays));
        Assert.Equal("recommended", s.GpuDebloat.Preset);
        File.WriteAllText(AppPaths.SettingsFile, """{ "gpuDebloat": { "preset": "x", "custom": [null, "a"] } }""");
        s = AppSettings.Read();
        Assert.Equal(["a"], s.GpuDebloat.Custom);
        File.WriteAllText(AppPaths.SettingsFile, "not json");
        Assert.Equal("amethyst", AppSettings.Read().Theme);
        Assert.Single(Directory.GetFiles(env.DataDir, "settings.json.corrupt-*"));
    }

    [Fact]
    public void Settings_that_could_not_be_read_are_not_overwritten_with_defaults()
    {
        using var env = new TestEnv();
        File.WriteAllText(AppPaths.SettingsFile, """{ "theme": "black" }""");
        AppSettings s;
        using (new FileStream(AppPaths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) s = AppSettings.Read();
        Assert.Equal("amethyst", s.Theme);
        s.Save();
        Assert.Equal("black", AppSettings.Read().Theme);
    }

    [Fact]
    public void History_can_be_read_while_the_worker_is_adding_to_it()
    {
        using var env = new TestEnv();
        OperationHistory.Add("Test", "one", OperationOutcome.Success);
        using var writer = new FileStream(AppPaths.HistoryFile, FileMode.Append, FileAccess.Write, FileShare.Read);
        writer.Write("{\"half a li"u8);
        writer.Flush();
        Assert.Equal("one", Assert.Single(OperationHistory.Recent(10)).Title);
    }

    // ---------- Registry ----------

    [Fact]
    public void A_missing_value_an_empty_one_and_an_unusual_type_are_told_apart()
    {
        using var env = new TestEnv();
        var registry = new RegistryAccess();
        registry.CreateKey(env.RegKey);
        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(env.RegKey["HKCU\\".Length..], true)!)
        {
            key.SetValue("Empty", "");
            key.SetValue("Nothing", Array.Empty<byte>(), Microsoft.Win32.RegistryValueKind.None);
            Assert.False(registry.Read(env.RegKey, "").Existed); // the default value, not set yet
            key.SetValue("", "d");
            // A type .NET can't express (REG_RESOURCE_LIST): there, even though its content can't be shown.
            Assert.Equal(0, RegSetValueExW(key.Handle, "Odd", 0, 8, [1, 2, 3], 3));
        }
        Assert.False(registry.Read(env.RegKey, "Missing").Existed);
        Assert.False(registry.Read(env.RegKey + @"\No\Such", "Missing").Existed);
        Assert.True(registry.Read(env.RegKey, "EMPTY").Existed);
        Assert.True(registry.Read(env.RegKey, "Nothing").Existed);
        Assert.True(registry.Read(env.RegKey, "Odd").Existed);
        Assert.Equal("d", registry.Read(env.RegKey, "").Data);
        Assert.Throws<NotSupportedException>(() => registry.Write(env.RegKey, "Odd", "dword", "1"));
        Assert.Throws<NotSupportedException>(() => registry.Delete(env.RegKey, "Odd"));
        Assert.True(registry.Read(env.RegKey, "Odd").Existed);
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int RegSetValueExW(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, string name, int reserved, int type, byte[] data, int size);

    // ---------- Tweaks ----------

    [Fact]
    public void Nothing_is_changed_when_the_originals_can_not_be_saved()
    {
        using var env = new TestEnv();
        var registry = new RegistryAccess();
        registry.Write(env.RegKey, "A", "dword", "7");
        var tweak = new Tweak { Id = "test.locked", Name = "x", Registry = [new() { Path = env.RegKey, Name = "A", Value = "1" }] };
        var file = Path.Combine(AppPaths.Backups, "tweaks.json");
        File.WriteAllText(file, "{}");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r = new TweakEngine(registry).Apply(tweak);
            Assert.False(r.Success);
            Assert.StartsWith("Nothing was changed", r.Message);
        }
        Assert.Equal("7", registry.Read(env.RegKey, "A").Data);
    }

    [Fact]
    public void A_tweak_that_fails_halfway_leaves_neither_changes_nor_a_backup()
    {
        using var env = new TestEnv();
        var registry = new RegistryAccess();
        registry.Write(env.RegKey, "A", "dword", "7");
        var tweak = new Tweak
        {
            Id = "test.half", Name = "x",
            Registry = [new() { Path = env.RegKey, Name = "A", Value = "1" }, new() { Path = env.RegKey + @"\New", Name = "B", Type = "dword", Value = "not a number" }],
        };
        Assert.False(new TweakEngine(registry).Apply(tweak).Success);
        Assert.Equal("7", registry.Read(env.RegKey, "A").Data);
        Assert.False(registry.KeyExists(env.RegKey + @"\New"));
        Assert.Null(BackupStore.Get("test.half"));
    }

    // ---------- Playbook runs ----------

    private static PlaybookRun Run(string id) => new() { RunId = "20260101-000000-abcdef", PlaybookId = id, Title = "T", Version = "1", Started = DateTime.Now };

    [Fact]
    public void A_run_that_was_cut_off_is_recovered_and_can_be_rolled_back()
    {
        using var env = new TestEnv();
        PlaybookLibrary.Save(new PlaybookEntry { Id = "pb", Title = "T", ActiveVersion = "1" });
        var registry = new RegistryAccess();
        registry.Write(env.RegKey, "A", "dword", "7");
        var run = Run("pb");
        var journal = PlaybookJournal.Begin(run);
        var log = new RollbackLog(run.Rollback, journal);
        log.Around(new RollbackItem { Kind = "registry", Values = [registry.Capture(env.RegKey, "A")] }, () => registry.Write(env.RegKey, "A", "dword", "1"));
        journal.Add(new ActionRunResult { Index = 0, Summary = "Set A", Outcome = ActionOutcome.Applied });

        // Still going, in this or another process: not touched.
        Assert.Empty(PlaybookExecutor.Runs("pb"));
        // The process dies here, in the middle of writing a line.
        journal.Dispose();
        var file = Path.Combine(PlaybookLibrary.RunsDir("pb"), run.RunId + ".journal");
        File.AppendAllText(file, "{\"undo\":{\"kind\":\"regis");

        var found = Assert.Single(PlaybookExecutor.Runs("pb"));
        Assert.StartsWith("Interrupted", found.Error);
        Assert.Single(found.Actions);
        Assert.Single(found.Rollback);
        Assert.False(File.Exists(file));
        Assert.All(new PlaybookExecutor(registry).Rollback(run.RunId), r => Assert.True(r.Success, r.Message));
        Assert.Equal("7", registry.Read(env.RegKey, "A").Data);
    }

    [Fact]
    public void A_change_that_was_refused_leaves_nothing_to_roll_back()
    {
        var items = new List<RollbackItem>();
        Assert.Throws<UnauthorizedAccessException>(() => new RollbackLog(items, null).Around<bool>(new RollbackItem(), () => throw new UnauthorizedAccessException()));
        Assert.Empty(items);
    }

    [Fact]
    public async Task A_change_nobody_knows_the_outcome_of_stays_on_record()
    {
        var items = new List<RollbackItem>();
        await Assert.ThrowsAsync<TimeoutException>(() => new RollbackLog(items, null).AroundAsync<bool>(new RollbackItem(), () => throw new TimeoutException()));
        Assert.Single(items);
    }

    [Fact]
    public void Undoing_a_created_key_keeps_what_others_stored_in_it()
    {
        using var env = new TestEnv();
        PlaybookLibrary.Save(new PlaybookEntry { Id = "pb", Title = "T", ActiveVersion = "1" });
        var registry = new RegistryAccess();
        registry.Write(env.RegKey + @"\Made\Sub", "Theirs", "dword", "1");
        registry.CreateKey(env.RegKey + @"\Empty\Sub");
        var run = Run("pb");
        run.Rollback.AddRange([new() { Kind = "keyCreated", Path = env.RegKey + @"\Made" }, new() { Kind = "keyCreated", Path = env.RegKey + @"\Empty" }]);
        Json.Save(Path.Combine(PlaybookLibrary.RunsDir("pb"), run.RunId + ".json"), run);
        Assert.All(new PlaybookExecutor(registry).Rollback(run.RunId), r => Assert.True(r.Success, r.Message));
        Assert.Equal("1", registry.Read(env.RegKey + @"\Made\Sub", "Theirs").Data);
        Assert.False(registry.KeyExists(env.RegKey + @"\Empty"));
    }

    [Fact]
    public void A_journal_without_a_complete_first_line_means_nothing_had_changed()
    {
        Assert.Null(PlaybookJournal.Parse(""));
        Assert.Null(PlaybookJournal.Parse("{\"run\":{\"runId\":\"x"));
    }

    [Theory]
    [InlineData("<Settings><Enabled>false</Enabled></Settings>", false)]
    [InlineData("<Settings><Enabled>true</Enabled></Settings>", true)]
    [InlineData("<Settings />", true)]
    [InlineData("<Triggers><LogonTrigger><Enabled>false</Enabled></LogonTrigger></Triggers><Settings><Enabled>true</Enabled></Settings>", true)]
    public void A_switched_off_trigger_is_not_a_switched_off_task(string inner, bool enabled) =>
        Assert.Equal(enabled, PlaybookExecutor.TaskEnabled($"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">{inner}</Task>\r\n"));

    [Theory]
    [InlineData("_staging", "playbook-_staging")]
    [InlineData("nul", "playbook-nul")]
    [InlineData("COM1.x", "playbook-COM1.x")]
    [InlineData("..", "playbook")]
    [InlineData(@"..\..\x", "x")]
    [InlineData("amethyst-os", "amethyst-os")]
    public void Playbook_folder_names_can_not_be_special(string name, string safe)
    {
        Assert.Equal(safe, PlaybookLibrary.Safe(name).Replace("-..-", "").TrimStart('-', '.'));
        Assert.Equal(PlaybookLibrary.Safe(name), PlaybookLibrary.Safe(PlaybookLibrary.Safe(name)));
    }

    // ---------- Programs ----------

    [Fact]
    public void Windows_programs_come_from_the_Windows_folder_whatever_PATH_says()
    {
        using var env = new TestEnv();
        var planted = Path.Combine(env.DataDir, "schtasks.exe");
        File.WriteAllText(planted, "planted");
        File.WriteAllText(Path.Combine(env.DataDir, "own-tool.exe"), "x");
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), SystemPaths.Resolve("schtasks.exe", env.DataDir), ignoreCase: true);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), SystemPaths.Resolve("schtasks", env.DataDir), ignoreCase: true);
        Assert.EndsWith(@"WindowsPowerShell\v1.0\powershell.exe", SystemPaths.Resolve("powershell.exe"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(env.DataDir, "own-tool.exe"), SystemPaths.Resolve("own-tool", @".;relative;" + env.DataDir));
        Assert.Equal(planted, SystemPaths.Resolve(planted));
        Assert.True(File.Exists(SystemPaths.Explorer));
    }

    [Fact]
    public async Task A_program_in_the_current_folder_is_not_run_by_name()
    {
        using var env = new TestEnv();
        var name = "amethyst-planted-" + Guid.NewGuid().ToString("N") + ".exe";
        File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), Path.Combine(AppContext.BaseDirectory, name));
        try { await Assert.ThrowsAsync<Win32Exception>(() => ProcessRunner.RunAsync(name, "", TimeSpan.FromSeconds(5))); }
        finally { File.Delete(Path.Combine(AppContext.BaseDirectory, name)); }
    }

    [Fact]
    public async Task Cancelling_and_running_out_of_time_are_told_apart()
    {
        var slow = await ProcessRunner.RunAsync("ping.exe", "-n 30 127.0.0.1", TimeSpan.FromMilliseconds(300));
        Assert.True(slow.TimedOut);
        Assert.False(slow.Ok);
        using var cts = new CancellationTokenSource(300);
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessRunner.RunAsync("ping.exe", "-n 30 127.0.0.1", TimeSpan.FromSeconds(20), ct: cts.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Accents_in_a_console_programs_output_survive()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        // cmd writes in the console's code page. "é" is in every Western one; elsewhere this has nothing to test.
        var r = await ProcessRunner.RunAsync("cmd.exe", "/d /c chcp", TimeSpan.FromSeconds(10));
        var page = int.Parse(new string(r.Output.Where(char.IsAsciiDigit).ToArray()));
        if (!Encoding.GetEncoding(page).GetString(Encoding.GetEncoding(page).GetBytes("é")).Equals("é", StringComparison.Ordinal)) return;
        r = await ProcessRunner.RunAsync("cmd.exe", "/d /c echo é", TimeSpan.FromSeconds(10));
        Assert.Equal("é", r.Output.Trim());
        Assert.Equal("é", (await ProcessRunner.PowerShellAsync("'é'", TimeSpan.FromSeconds(30))).Output.Trim());
    }

    [Fact]
    public void Access_denied_is_recognised_in_Windows_own_language()
    {
        Assert.True(new ProcessResult(1, "", "ERROR: Access is denied.", false).AccessDenied);
        Assert.True(new ProcessResult(1, "", "X: " + new Win32Exception(5).Message, false).AccessDenied);
        Assert.False(new ProcessResult(1, "", "ERROR: The system cannot find the file specified.", false).AccessDenied);
    }

    [Fact]
    public void A_checked_program_can_not_be_swapped_while_it_is_held()
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.DataDir, "tool.exe");
        File.WriteAllText(file, "checked");
        using (new FileGuard([file]))
        {
            Assert.ThrowsAny<IOException>(() => File.WriteAllText(file, "swapped"));
            Assert.ThrowsAny<IOException>(() => File.Delete(file));
            Assert.ThrowsAny<IOException>(() => File.Move(file, file + ".old"));
            Assert.Equal("checked", File.ReadAllText(file));
        }
        File.Delete(file);
        Assert.ThrowsAny<IOException>(() => new FileGuard([file]));
        Assert.Throws<IOException>(() => FileGuard.CreatePrivateFolder(env.DataDir));
    }

    [Fact]
    public async Task A_held_program_can_still_be_started()
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.DataDir, "held.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), file);
        using var guard = new FileGuard([file]);
        var r = await ProcessRunner.RunAsync(file, "", TimeSpan.FromSeconds(20));
        Assert.True(r.Ok, r.Combined);
    }

    [Fact]
    public void Old_job_files_are_removed_and_todays_are_not()
    {
        using var env = new TestEnv();
        string old = Path.Combine(AppPaths.Jobs, "old.json"), now = Path.Combine(AppPaths.Jobs, "now.json");
        File.WriteAllText(old, "{}"); File.WriteAllText(now, "{}");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3));
        Elevated.CleanJobs();
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(now));
    }

    // ---------- Graphics ----------

    [Theory]
    [InlineData(301u, 1728u, 30.1, 1728)]
    [InlineData(450u, 0u, 45.0, null)]
    [InlineData(0u, 900u, null, 900)]
    [InlineData(uint.MaxValue, uint.MaxValue, null, null)]
    public void Sensor_values_that_can_not_be_real_are_left_out(uint temperature, uint fan, double? celsius, int? rpm)
    {
        var r = Amethyst.Core.Diagnostics.GpuSensors.From(temperature, fan);
        Assert.Equal((celsius, rpm), (r?.TemperatureC, r?.FanRpm));
        Assert.Equal(celsius == null && rpm == null, r == null);
    }

    [Fact]
    public void Reading_the_sensors_never_fails_and_uses_the_layout_Windows_expects()
    {
        Assert.Equal(64, System.Runtime.InteropServices.Marshal.SizeOf<Amethyst.Core.Diagnostics.GpuSensors.Perf>());
        var r = Amethyst.Core.Diagnostics.GpuSensors.Read(); // null on a PC without a card that reports, such as a build server
        Assert.True(r?.TemperatureC is null or (> 0 and < 150));
    }

    [Theory]
    [InlineData("9-17-2026", "2026-09-17")]
    [InlineData("12-2-2026", "2026-12-02")]
    [InlineData("17.9.2026", "")]
    [InlineData(null, "")]
    public void Driver_dates_are_read_month_first(string? stored, string shown) => Assert.Equal(shown, Amethyst.Core.SystemInfo.SystemInfoService.DriverDate(stored));

    [Fact]
    public void Binary_profile_settings_use_the_format_of_NVIDIA_Profile_Inspector()
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.DataDir, "a.nip");
        string Nip(string value) => $"""
            <?xml version="1.0" encoding="utf-16"?>
            <ArrayOfProfile><Profile><ProfileName>Base Profile</ProfileName><Executeables /><Settings>
            <ProfileSetting><SettingNameInfo>x</SettingNameInfo><SettingID>5</SettingID><SettingValue>{value}</SettingValue><ValueType>Binary</ValueType></ProfileSetting>
            </Settings></Profile></ArrayOfProfile>
            """;
        File.WriteAllText(file, Nip("AQID/w=="), Encoding.Unicode);
        var profile = Assert.Single(NipFile.Load(file));
        Assert.Equal("0x010203FF", Assert.Single(profile.Settings).Value);

        var copy = Path.Combine(env.DataDir, "b.nip");
        NipFile.Save(copy, [profile]);
        Assert.Contains("<SettingValue>AQID/w==</SettingValue>", File.ReadAllText(copy));
        Assert.Equal("0x010203FF", NipFile.Load(copy)[0].Settings[0].Value);

        File.WriteAllText(file, Nip("0x010203FF"), Encoding.Unicode); // written by Amethyst before
        Assert.Equal("0x010203FF", NipFile.Load(file)[0].Settings[0].Value);
        File.WriteAllText(file, Nip("***"), Encoding.Unicode);
        Assert.Throws<InvalidDataException>(() => NipFile.Load(file));
    }

    [Fact]
    public void Comparing_a_file_that_lists_a_profile_twice_works()
    {
        NipProfile P(string value) => new() { Name = "Game", Settings = [new() { Id = 1, Name = "a", Value = value, Type = NipValueType.Dword }] };
        Assert.NotEmpty(NipDiff.Compare([P("1")], [P("1"), P("2")]));
    }

    [Fact]
    public void A_web_page_instead_of_data_is_a_clear_message()
    {
        var ex = Assert.Throws<DriverSourceException>(() => DriverSources.Understand(() => DriverSources.ParseNvidiaDrivers("<html>Maintenance</html>"), "NVIDIA's driver lookup"));
        Assert.Contains("doesn't understand", ex.Message);
    }
}
