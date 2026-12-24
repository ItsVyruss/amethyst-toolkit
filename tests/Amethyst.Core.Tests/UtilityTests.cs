using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Library;
using Amethyst.Core.Network;
using Amethyst.Core.Registry;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

/// <summary>The read-only utilities: what they make of the data, and that they cope with this PC.</summary>
public class UtilityTests
{
    private static byte[] Slot(ushort size, uint extended, byte type, ushort configured, params string[] strings)
    {
        var s = new byte[0x22];
        (s[0], s[1]) = (17, 0x22);
        BinaryPrimitives.WriteUInt16LittleEndian(s.AsSpan(0x0C), size);
        (s[0x10], s[0x11], s[0x12], s[0x17], s[0x1A]) = (1, 2, type, 3, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(s.AsSpan(0x1C), extended);
        BinaryPrimitives.WriteUInt16LittleEndian(s.AsSpan(0x20), configured);
        return [.. s, .. strings.SelectMany(x => Encoding.ASCII.GetBytes(x + "\0")), 0];
    }

    [Fact]
    public void Memory_modules_are_parsed_from_the_firmware_table()
    {
        byte[] other = [1, 4, 0, 0, 0, 0]; // another structure without strings comes first
        byte[] table = [.. other, .. Slot(0x7FFF, 32768, 0x22, 6000, "DIMM 1", "P0 CHANNEL A", "Maker", "PART-1 "), .. Slot(16384, 0, 0x1A, 0, "DIMM 1", "P0 CHANNEL B", "Unknown", "P2"), .. Slot(0, 0, 2, 0, "DIMM 2", "B", "", "")];
        var (modules, slots) = MemoryModules.Parse(table);
        Assert.Equal(3, slots);
        Assert.Equal(new MemoryModule("DIMM 1 (P0 CHANNEL A)", 32L << 30, "DDR5", 6000, "Maker", "PART-1"), modules[0]);
        Assert.Equal(new MemoryModule("DIMM 1 (P0 CHANNEL B)", 16L << 30, "DDR4", null, "", "P2"), modules[1]);
        Assert.Equal(2, modules.Count);
        // Damaged tables end the reading; they never throw.
        for (var cut = 0; cut < table.Length; cut++) MemoryModules.Parse(table.AsSpan(0, cut));
    }

    [Fact]
    public void Disk_health_is_only_good_when_the_disk_says_so()
    {
        var log = new byte[512];
        BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(1), 313);
        (log[3], log[4], log[5]) = (100, 10, 7);
        log[48] = 2; log[128] = 9;
        var n = StorageDevices.ParseNvme(log);
        Assert.Equal(new NvmeHealth(0, 40, 100, 10, 7, 1_024_000, 9, 0), n);
        Assert.Equal(DiskHealth.Good, StorageDevices.Judge(n, null).Health);
        Assert.Equal(DiskHealth.Warning, StorageDevices.Judge(n with { WearPercent = 95 }, null).Health);
        Assert.Equal(DiskHealth.Warning, StorageDevices.Judge(n with { CriticalWarning = 2 }, null).Health);
        Assert.Equal(DiskHealth.Failing, StorageDevices.Judge(n with { CriticalWarning = 1 }, null).Health);
        Assert.Equal(DiskHealth.Failing, StorageDevices.Judge(n with { CriticalWarning = 8 }, null).Health);
        Assert.Equal(DiskHealth.Failing, StorageDevices.Judge(n, true).Health);
        Assert.Equal(DiskHealth.Good, StorageDevices.Judge(null, false).Health);
        Assert.Equal(DiskHealth.Unknown, StorageDevices.Judge(null, null).Health);
    }

    [Fact]
    public void Measuring_counts_files_without_following_links_or_changing_anything()
    {
        var dir = Directory.CreateTempSubdirectory("amethyst-size-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            File.WriteAllBytes(Path.Combine(dir, "a"), new byte[1000]);
            File.WriteAllBytes(Path.Combine(dir, "sub", "b"), new byte[24]);
            Assert.Equal(new StorageSize(1024, 2, true), StorageUse.MeasurePath(dir));
            Assert.Equal(new StorageSize(1000, 1, true), StorageUse.MeasurePath(Path.Combine(dir, "a")));
            Assert.Equal(new StorageSize(0, 0, true), StorageUse.MeasurePath(Path.Combine(dir, "missing")));
            Assert.Equal(2, Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count());
            Assert.Throws<OperationCanceledException>(() => StorageUse.MeasurePath(dir, new CancellationToken(true)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Cleanup_suggestions_leave_shader_caches_alone_and_link_to_real_actions()
    {
        Assert.All(StorageUse.Places.Where(p => p.ActionId != null), p => Assert.NotNull(LibraryCatalog.Find(p.ActionId!)));
        Assert.Equal(StorageUse.Places.Count, StorageUse.Places.Select(p => p.Id).Distinct().Count());
        var big = new StorageSize(50L << 30, 1, true);
        Assert.False(StorageUse.Recommended(StorageUse.Places.Single(p => p.Id == "shader-cache"), big));
        Assert.False(StorageUse.Recommended(StorageUse.Places.Single(p => p.Id == "windows-old"), big));
        Assert.True(StorageUse.Recommended(StorageUse.Places.Single(p => p.Id == "user-temp"), big));
        Assert.False(StorageUse.Recommended(StorageUse.Places.Single(p => p.Id == "user-temp"), new(5 << 20, 1, true)));
    }

    [Theory]
    [InlineData(10, 500, true, true)]
    [InlineData(30, 500, true, false)]
    [InlineData(10, 500, false, true)]
    [InlineData(30, 500, false, false)]
    [InlineData(150, 4000, false, false)] // under 5%, but plenty
    [InlineData(0, 0, false, false)]
    public void Space_warnings(long freeGb, long totalGb, bool system, bool warns) => Assert.Equal(warns, StorageUse.SpaceWarning(freeGb << 30, totalGb << 30, system) != null);

    [Fact]
    public void Installed_programs_skip_updates_and_hidden_parts()
    {
        static InstalledApp? Read(params (string, object)[] v) { var d = v.ToDictionary(x => x.Item1, x => x.Item2); return InstalledApps.Read(n => d.GetValueOrDefault(n), false); }
        var app = Read(("DisplayName", " App "), ("EstimatedSize", 2048), ("InstallDate", "20250131"), ("InstallLocation", "\"C:\\App\""))!;
        Assert.Equal(("App", 2L << 20, new DateTime(2025, 1, 31), @"C:\App"), (app.Name, app.Bytes, app.Installed, app.Location));
        Assert.Null(Read(("Publisher", "x")));
        Assert.Null(Read(("DisplayName", "x"), ("SystemComponent", 1)));
        Assert.Null(Read(("DisplayName", "x"), ("ParentKeyName", "y")));
        Assert.Null(Read(("DisplayName", "x"), ("InstallDate", "garbage"))!.Installed);
        Assert.NotNull(InstalledApps.List());
    }

    [Fact]
    public void Scheduled_tasks_are_described_in_words()
    {
        var (triggers, runs, author, about) = ScheduledTasks.Parse("""
            <Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><RegistrationInfo><Author>Me</Author><Description>$(@%SystemRoot%\x.dll,-1)</Description></RegistrationInfo>
            <Triggers><LogonTrigger /><CalendarTrigger><ScheduleByDay /></CalendarTrigger></Triggers><Actions><Exec><Command>a.exe</Command><Arguments>-b</Arguments></Exec></Actions></Task>
            """);
        Assert.Equal(("At sign-in, Daily", "a.exe -b", "Me", ""), (triggers, runs, author, about));
        Assert.Equal("Only when started by a program", ScheduledTasks.Parse("<Task><Actions><ComHandler /></Actions></Task>").Triggers);
        var tasks = ScheduledTasks.List();
        Assert.Contains(tasks, t => t.IsWindows);
        Assert.All(tasks, t => Assert.NotEmpty(ScheduledTasks.Result(t)));
    }

    [Fact]
    public void Update_records_are_judged_and_explained()
    {
        Assert.Equal([UpdateOutcome.Installed, UpdateOutcome.InstalledWithErrors, UpdateOutcome.Failed, UpdateOutcome.Failed, UpdateOutcome.Other], new[] { 2, 3, 4, 5, 1 }.Select(UpdateStatus.Outcome));
        Assert.Contains("space", UpdateStatus.Explain(unchecked((int)0x80070070)));
        Assert.Contains("0x80123456", UpdateStatus.Explain(unchecked((int)0x80123456)));
        var now = new DateTime(2026, 1, 1);
        Assert.NotNull(UpdateStatus.ParsePause("2026-01-05T00:00:00Z", now));
        Assert.Null(UpdateStatus.ParsePause("2025-01-05T00:00:00Z", now));
        Assert.Null(UpdateStatus.ParsePause(null, now));
    }

    [Fact]
    public void A_pending_restart_names_its_reason()
    {
        Assert.Empty(PendingRestart.Reasons(_ => false, _ => "PC"));
        Assert.Empty(PendingRestart.Reasons(_ => false, _ => null));
        Assert.Contains("update", Assert.Single(PendingRestart.Reasons(k => k.EndsWith("RebootRequired"), _ => "PC")));
        Assert.Contains("name", Assert.Single(PendingRestart.Reasons(_ => false, k => k)));
    }

    [Fact]
    public void The_system_report_exports_the_same_facts_and_nothing_personal()
    {
        var r = SystemReport.Read();
        Assert.Contains(r.Sections, s => s.Title == "Processor");
        var text = r.ToText();
        var json = r.ToJson();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(r.Sections.Count, doc.RootElement.GetProperty("sections").GetArrayLength());
        foreach (var output in new[] { text, json }) Assert.DoesNotMatch($@"\b{System.Text.RegularExpressions.Regex.Escape(Environment.MachineName)}\b", output);
        Assert.All(r.Sections.SelectMany(s => s.Rows), row => Assert.Contains(row.Label, text));
    }

    [Theory]
    [InlineData(new[] { 0, 1 }, "Activated")]
    [InlineData(new[] { 0, 5 }, "Not activated")]
    [InlineData(new int[0], "Unknown")]
    public void Activation_states(int[] states, string text) => Assert.Equal(text, WindowsActivation.Describe(states));

    [Fact]
    public void Lookups_are_described()
    {
        var a = new HostAnswer("www.example.com", "cdn.example.net", [IPAddress.Parse("192.0.2.1"), IPAddress.Parse("2001:db8::1")], 12);
        var text = HostLookup.Describe(a);
        Assert.Contains("Points to: cdn.example.net", text);
        Assert.Contains("IPv4: 192.0.2.1", text);
        Assert.Contains("IPv6: 2001:db8::1", text);
        Assert.DoesNotContain("Points to", HostLookup.Describe(a with { Name = "WWW.example.com." }));
        Assert.Equal("192.0.2.1 is host.example.", HostLookup.Describe(new("192.0.2.1", "host.example", [], 1)));
    }

    [Fact]
    public async Task Lookups_refuse_anything_that_is_not_a_host() => await Assert.ThrowsAsync<ArgumentException>(() => HostLookup.RunAsync("http://x/y"));

    [Fact]
    public void Tweak_values_show_now_what_is_set_and_the_original()
    {
        const string path = @"HKCU\Software\AmethystToolkitTests\Values";
        var registry = new RegistryAccess();
        var tweak = new Tweak { Id = "test.values-" + Guid.NewGuid().ToString("N"), Name = "x", Registry = [new() { Path = path, Name = "A", Value = "1" }] };
        try
        {
            registry.Write(path, "A", "dword", "7");
            var before = Assert.Single(TweakValues.Read(tweak, registry));
            Assert.Equal(("7", "1", null, false), (before.Now, before.Sets, before.Original, before.InPlace));
            Assert.True(new TweakEngine(registry).Apply(tweak).Success);
            var after = Assert.Single(TweakValues.Read(tweak, registry));
            Assert.Equal(("1", "7", true), (after.Now, after.Original, after.InPlace));
            Assert.Contains("Original: 7", TweakValues.Describe([after]));
            Assert.True(new TweakEngine(registry).Undo(tweak).Success);
            Assert.Equal("7", registry.Read(path, "A").Data);
        }
        finally { registry.DeleteKeyTree(@"HKCU\Software\AmethystToolkitTests\Values"); BackupStore.Remove(tweak.Id); }
    }
}
