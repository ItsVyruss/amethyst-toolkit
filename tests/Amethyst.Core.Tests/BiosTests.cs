using Amethyst.Core.Bios;

namespace Amethyst.Core.Tests;

[Collection("registry")]
public class BiosTests
{
    /// <summary>The shapes found in a real SCEWIN 5.05 export (CRLF, tabs, "*" on a continuation line, commented
    /// blocks, format codes in names, 3-digit codes, raw values).</summary>
    internal static string Fixture(string crc = "96554AB9") => string.Join("\r\n",
    [
        "// Script File Name : nvram.txt",
        "// Created on 11/12/26 at 14:56:51    ",
        "// AMISCE Utility. Ver 5.05.01.0002",
        "// Copyright (c) 2021 AMI. All rights reserved.",
        "",
        $"HIICrc32= {crc}",
        "",
        "",
        "Setup Question\t= Global C-state Control",
        "Help String\t= Controls IO based C-state generation and DF C-states.",
        "Token\t=0A\t// Do NOT change this line",
        "Offset\t=03",
        "Width\t=01",
        "Options\t=[00]Disabled\t// Move \"*\" to the desired Option",
        "         [01]Enabled",
        "         *[03]Auto",
        "",
        "// Setup Question\t= Global C-state Control",
        "// Help String\t= Inactive copy",
        "// Token\t=0B\t// Do NOT change this line",
        "// Options\t=*[00]Disabled\t// Move \"*\" to the desired Option",
        "",
        "Setup Question\t=  {a3# {f2# CPU Base Clock",
        "Help String\t= Increasing the base clock will increase the internal CPU clock speed.",
        "Token\t=2B\t// Do NOT change this line",
        "Offset\t=46",
        "Width\t=01",
        "Value\t=<100>",
        "",
        "Setup Question\t= Power Down Enable",
        "Help String\t= Enable or disable DDR power down mode",
        "Token\t=30\t// Do NOT change this line",
        "Offset\t=10",
        "Width\t=01",
        "Options\t=*[00]Disabled\t// Move \"*\" to the desired Option",
        "         [01]Enabled ",
        "         [FF]Auto",
        "",
        "Setup Question\t= Power Down Enable",
        "Help String\t= Enable or disable DDR power down mode",
        "Token\t=31\t// Do NOT change this line",
        "Offset\t=11",
        "Width\t=01",
        "Options\t=[00]Disabled\t// Move \"*\" to the desired Option",
        "         [01]Enabled ",
        "         *[FF]Auto",
        "",
        "Setup Question\t= Precision Boost Overdrive Scalar",
        "Help String\t= Scalar",
        "Token\t=40\t// Do NOT change this line",
        "Offset\t=20",
        "Width\t=02",
        "Options\t=*[64]1X\t// Move \"*\" to the desired Option",
        "         [12C]3X",
        "",
        "Setup Question\t= SoundWire Beep Control Address",
        "Help String\t= Address",
        "Token\t=50\t// Do NOT change this line",
        "Offset\t=30",
        "Width\t=04",
        "Value\t=FFFFFFFF",
        "",
        "Setup Question\t= Secure Boot",
        "Help String\t= Secure Boot",
        "Token\t=60\t// Do NOT change this line",
        "Offset\t=40",
        "Width\t=01",
        "Options\t=[00]Disabled\t// Move \"*\" to the desired Option",
        "         *[01]Enabled",
        "",
    ]);

    private static readonly BiosHardware Amd = new() { CpuVendor = "AMD", CpuName = "AMD Ryzen 7 7800X3D 8-Core Processor", BiosVendor = "American Megatrends International, LLC." };

    [Fact]
    public void Parses_a_scewin_export()
    {
        var s = NvramScript.Parse(Fixture());
        Assert.Equal("96554AB9", s.HiiCrc32);
        Assert.Equal("5.05.01.0002", s.UtilityVersion);
        Assert.Equal(7, s.Settings.Count); // the commented-out block is not a setting

        var cstate = s.Settings[0];
        Assert.Equal(("Global C-state Control", NvramKind.Options, "0A/03"), (cstate.Name, cstate.Kind, cstate.Key));
        Assert.Equal("Auto", cstate.CurrentLabel); // "*" on a continuation line
        Assert.Equal(["Disabled", "Enabled", "Auto"], cstate.Options.Select(o => o.Label));

        var bclk = s.Settings[1];
        Assert.Equal(("CPU Base Clock", NvramKind.Number, "100", 255UL), (bclk.Name, bclk.Kind, bclk.Value, bclk.MaxNumber));
        Assert.Equal("12C", s.Settings[4].Options[1].Code);
        Assert.Equal((NvramKind.Raw, "FFFFFFFF"), (s.Settings[5].Kind, s.Settings[5].Value));
    }

    [Fact]
    public void Edits_touch_only_the_changed_lines()
    {
        var text = Fixture();
        var s = NvramScript.Parse(text);
        Assert.Equal(text, s.ToText()); // untouched round trip is byte for byte

        s.SetOption(s.Settings[0], "00");
        s.SetNumber(s.Settings[1], "101");
        var after = s.ToText().Split("\r\n");
        var before = text.Split("\r\n");
        var changed = Enumerable.Range(0, before.Length).Where(i => before[i] != after[i]).Select(i => after[i]).ToList();
        Assert.Equal(["Options\t=*[00]Disabled\t// Move \"*\" to the desired Option", "         [03]Auto", "Value\t=<101>"], changed);

        var again = NvramScript.Parse(s.ToText());
        Assert.Equal("Disabled", again.Settings[0].CurrentLabel);
        Assert.Equal("101", again.Settings[1].Value);
        Assert.Throws<ArgumentException>(() => s.SetNumber(s.Settings[1], "256")); // width 01 holds 0-255
        Assert.Throws<ArgumentException>(() => s.SetNumber(s.Settings[1], "-1"));
        Assert.Throws<InvalidOperationException>(() => BiosChange.For(s.Settings[5], "0", "test")); // raw values aren't edited
    }

    [Fact]
    public void Presets_are_matched_by_name_and_offered_values_only()
    {
        var current = NvramScript.Parse(Fixture());
        var preset = new BiosPreset
        {
            Title = "Test", Platform = "AMD",
            Settings =
            [
                new() { Name = "global  c-state CONTROL", Value = "Disabled" },
                new() { Name = "Power Down Enable", Value = "Disabled" },
                new() { Name = "Precision Boost Overdrive Scalar", Value = "7X" },
                new() { Name = "Not On This Board", Value = "Enabled" },
            ],
        };
        var check = BiosPresets.Check(preset, current, Amd);
        Assert.Equal(PresetFit.Partial, check.Fit);
        Assert.Equal(PresetEntryStatus.WillChange, check.Entries[0].Status);
        Assert.Equal(PresetEntryStatus.WillChange, check.Entries[1].Status);
        Assert.Single(check.Entries[1].Changes); // one copy is already Disabled, the other changes
        Assert.Equal("31/11", check.Entries[1].Changes[0].Key);
        Assert.Equal(PresetEntryStatus.ValueNotOffered, check.Entries[2].Status);
        Assert.Contains("1X, 3X", check.Entries[2].Detail);
        Assert.Equal(PresetEntryStatus.NotFound, check.Entries[3].Status);
        Assert.Equal(2, check.Changes.Count);

        Assert.Equal(PresetFit.Incompatible, BiosPresets.Check(new BiosPreset { Platform = "Intel", Settings = preset.Settings }, current, Amd).Fit);
        var x3d = BiosPresets.Check(new BiosPreset { Platform = "AMD", CpuMatch = "(7950|9950)X3D", CpuMatchText = "dual-CCD X3D", Settings = preset.Settings }, current, Amd);
        Assert.Equal(PresetFit.Incompatible, x3d.Fit);
        Assert.Contains("dual-CCD X3D", x3d.Blocker);
        // Security features a preset would switch off start unticked.
        var secure = BiosPresets.Check(new BiosPreset { Settings = [new() { Name = "Secure Boot", Value = "Disabled" }, new() { Name = "Global C-state Control", Value = "Disabled" }] }, current, Amd);
        Assert.Equal([false, true], secure.Changes.Select(c => c.Include));
        var nothing = BiosPresets.Check(new BiosPreset { Settings = [new() { Name = "Missing", Value = "1" }] }, current, Amd);
        Assert.Equal(PresetFit.Incompatible, nothing.Fit);
    }

    [Fact]
    public void Applying_changes_and_reading_back()
    {
        var current = NvramScript.Parse(Fixture());
        var change = BiosChange.For(current.Settings[0], "Disabled", "test")!;
        Assert.Equal(("Auto", "Disabled", "00"), (change.From, change.To, change.ToCode));
        Assert.Null(BiosChange.For(current.Settings[2], "Disabled", "test")); // already set

        var script = current.Clone();
        Assert.True(script.Apply(change));
        Assert.True(script.Holds(change));
        Assert.False(current.Holds(change));
        // A change for a setting that moved (different name at that key) is refused, not applied blindly.
        Assert.False(script.Apply(new BiosChange { Key = "0A/03", Name = "Something Else", ToCode = "01" }));
    }

    [Fact]
    public void Diff_uses_keys_for_the_same_bios_and_unique_names_otherwise()
    {
        var current = NvramScript.Parse(Fixture());
        var target = current.Clone();
        target.SetOption(target.Settings[0], "00");
        target.SetOption(target.Settings[3], "00");
        var same = BiosDiff.Between(current, target, "backup");
        Assert.True(same.SameLayout);
        Assert.Equal(["0A/03", "31/11"], same.Changes.Select(c => c.Key));

        var other = NvramScript.Parse(Fixture("12345678"));
        other.SetOption(other.Settings[0], "00");
        other.SetOption(other.Settings[3], "00");
        var byName = BiosDiff.Between(current, other, "import");
        Assert.False(byName.SameLayout);
        Assert.Equal(["0A/03"], byName.Changes.Select(c => c.Key)); // "Power Down Enable" appears twice, so it isn't guessed
        Assert.Equal(2, byName.Unmatched);
    }

    [Fact]
    public void Risky_changes_are_flagged()
    {
        var s = NvramScript.Parse(Fixture());
        Assert.Equal(BiosRisk.High, BiosChange.For(s.Settings[6], "Disabled", "t")!.Risk);   // Secure Boot
        Assert.Contains("Security", BiosChange.For(s.Settings[6], "Disabled", "t")!.RiskReason);
        Assert.Equal(BiosRisk.High, BiosChange.For(s.Settings[1], "101", "t")!.Risk);        // base clock
        Assert.Equal(BiosRisk.Caution, BiosChange.For(s.Settings[0], "Disabled", "t")!.Risk); // C-states
        Assert.Equal(BiosRisk.High, BiosRisks.Classify("Some Unknown Number", numeric: true).Item1);
        Assert.Equal(BiosRisk.Low, BiosRisks.Classify("Wireless LAN Country Code", numeric: false).Item1);
    }

    [Fact]
    public void Bundled_presets_are_valid_and_never_switch_off_security_by_default()
    {
        var presets = BiosPresets.Bundled();
        Assert.Equal(["am5-daily", "am5-extreme", "amd", "intel-desktop", "intel-laptop"], presets.Select(p => p.Id));
        Assert.Equal(presets.Count, presets.Select(p => p.Id).Distinct().Count());
        foreach (var p in presets)
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Title + p.Description), p.Id);
            Assert.Contains(p.Platform, new[] { "AMD", "Intel", "Any" });
            Assert.NotEmpty(p.Settings);
            Assert.All(p.Settings, e => Assert.False(string.IsNullOrWhiteSpace(e.Name) || string.IsNullOrWhiteSpace(e.Value), p.Id));
        }
        // The bundled configs' security entries must be recognised, so they start unticked.
        Assert.All(presets.SelectMany(p => p.Settings).Where(e => e.Section?.Contains("Security") == true && e.Name is not ("Lock Legacy Resources" or "PAVP Enable" or "Enable RH Prevention" or "ASF Support" or "WatchDog")),
            e => Assert.True(BiosRisks.IsSecurity(e.Name), e.Name));
        foreach (var name in new[] { "SMEE", "TSME", "SVM Enable", "IOMMU", "BME DMA Mitigation", "SW Guard Extensions (SGX)", "Intel Platform Trust Technology",
                                     "Secure Boot", "TPM State", "Execute Disable Bit", "Intel AES-NI", "ME State", "VT-d", "Intel (VMX) Virtualization Technology", "Data Scramble" })
            Assert.True(BiosRisks.IsSecurity(name), name);
    }

    [Fact]
    public void Text_configs_keep_sections_and_warnings_and_security_is_opt_in()
    {
        var preset = BiosPresets.ParseText(
        [
            "# AM5 config by someone", "# Apply at your own risk.", "",
            "# --- Power ---", "Global C-state Control | Disabled",
            "Power Down Enable | Disabled | WARN=\"Test carefully.\"",
            "# --- Security / Virtualization ---", "Secure Boot | Disabled",
        ], "Mine");
        Assert.Equal("AM5 config by someone Apply at your own risk.", preset.Description);
        Assert.Equal(["Power", "Power", "Security / Virtualization"], preset.Settings.Select(e => e.Section));
        Assert.Equal("Test carefully.", preset.Settings[1].Note);

        var check = BiosPresets.Check(preset, NvramScript.Parse(Fixture()), Amd);
        var secure = Assert.Single(check.Changes, c => c.Name == "Secure Boot");
        Assert.False(secure.Include);
        Assert.True(secure.OptIn);
        Assert.Equal(BiosPresets.SecurityOptIn, secure.OptInReason);
        // Power Down Enable decides how memory is trained: an imported preset offers it unticked, with the reason.
        var training = Assert.Single(check.Changes, c => c.Name == "Power Down Enable");
        Assert.False(training.Include);
        Assert.Equal(BiosPresets.OverclockOptIn, training.OptInReason);
        Assert.All(check.Changes.Where(c => c.Name is not ("Secure Boot" or "Power Down Enable")), c => Assert.True(c.Include));
    }

    [Fact]
    public void Values_accept_hex_codes_and_loose_spacing()
    {
        var s = NvramScript.Parse(Fixture());
        Assert.Equal("Auto", s.Settings[0].FindOption("0x3")?.Label);
        Assert.Equal("3X", s.Settings[4].FindOption("0x12c")?.Label);
        Assert.Equal("Disabled", s.Settings[0].FindOption("disabled")?.Label);
        Assert.Equal("3X", s.Settings[4].FindOption("3 x")?.Label);
        Assert.Equal("Disabled", s.Settings[0].FindOption("Disable")?.Label);
        Assert.Null(s.Settings[0].FindOption("100.000"));
        Assert.Equal("32", BiosChange.For(s.Settings[1], "0x20", "t")!.To);
        Assert.False(NvramScript.ValidNumber(s.Settings[1], "100.000", out _));
    }

    [Fact]
    public void Custom_presets_import_from_text_and_json()
    {
        using var env = new TestEnv();
        var txt = Path.Combine(env.DataDir, "My Config.txt");
        File.WriteAllLines(txt, ["# My board config", "", "Global C-state Control | Disabled", "PM L1 SS | Disabled"]);
        var imported = BiosPresets.Import(txt);
        Assert.Equal(("My Config", "Custom", 2), (imported.Title, imported.Category, imported.Settings.Count));
        Assert.Equal("My board config", imported.Description);

        var json = Path.Combine(env.DataDir, "export.json");
        BiosPresets.Export(imported, json);
        var again = BiosPresets.Import(json);
        Assert.NotEqual(imported.Id, again.Id);
        Assert.Equal(2, BiosPresets.Custom().Count);
        BiosPresets.DeleteCustom(again);
        Assert.Single(BiosPresets.Custom());

        File.WriteAllLines(txt, ["no bar here"]);
        Assert.Throws<InvalidDataException>(() => BiosPresets.Import(txt));
    }

    [Fact]
    public void Backups_are_kept_in_the_data_folder()
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.DataDir, "nvram.txt");
        File.WriteAllText(file, Fixture());
        var info = BiosStore.ImportBackup(file);
        Assert.Equal(("imported", 7, "96554AB9"), (info.Kind, info.Count, info.HiiCrc32));
        Assert.StartsWith(env.DataDir, BiosStore.BackupPath(info.Id));
        Assert.Equal(Fixture(), File.ReadAllText(BiosStore.BackupPath(info.Id)));
        File.WriteAllText(file, "not a script");
        Assert.Throws<InvalidDataException>(() => BiosStore.ImportBackup(file));
        BiosStore.DeleteBackup(info.Id);
        Assert.Empty(BiosStore.Backups());
    }

    [Fact]
    public void Scewin_output_problems_are_detected()
    {
        // From a real import on an ASRock board with variable protection on.
        const string output = """
            ------------------------------------------------------------------------------
            |                       AMISCE Utility. Ver 5.05.01.0002                     |
            ------------------------------------------------------------------------------
            WARNING : Cannot update protected variable AMD_PBS_SETUP. Please use /cpwd <admin_pwd> to update protected variables.
            WARNING : Cannot update protected variable AmdSetupRPL. Please use /cpwd <admin_pwd> to update protected variables.

            System configuration not modified.
            """;
        var run = new ScewinRun(new Infrastructure.ProcessResult(0, output, "", false), "log", false);
        Assert.Equal(2, run.Problems.Count);
        Assert.True(run.NotModified);
    }

    [Fact]
    public void Bios_jobs_survive_the_trip_to_the_elevated_worker()
    {
        var change = BiosChange.For(NvramScript.Parse(Fixture()).Settings[0], "Disabled", "Preset: X")!;
        Elevation.OperationJob job = new BiosApplyJob { Title = "t", ScewinPath = @"C:\x\SCEWIN_64.exe", ExpectedHiiCrc32 = "96554AB9", Changes = [change], Backup = true, Source = "Preset: X" };
        var json = System.Text.Json.JsonSerializer.Serialize(job, Infrastructure.Json.Options);
        var back = Assert.IsType<BiosApplyJob>(System.Text.Json.JsonSerializer.Deserialize<Elevation.OperationJob>(json, Infrastructure.Json.Options));
        Assert.Equal(("96554AB9", true, "0A/03", "00", BiosRisk.Caution), (back.ExpectedHiiCrc32, back.Backup, back.Changes[0].Key, back.Changes[0].ToCode, back.Changes[0].Risk));
        Elevation.OperationJob read = new BiosReadJob { ScewinPath = "x", ConfirmRunId = "r1" };
        Assert.Equal("r1", Assert.IsType<BiosReadJob>(System.Text.Json.JsonSerializer.Deserialize<Elevation.OperationJob>(System.Text.Json.JsonSerializer.Serialize(read, Infrastructure.Json.Options), Infrastructure.Json.Options)).ConfirmRunId);
    }

    [Fact]
    public void Only_ami_signed_scewin_is_trusted()
    {
        using var env = new TestEnv();
        var fake = Path.Combine(env.DataDir, Scewin.ExeName);
        File.WriteAllBytes(fake, System.Text.Encoding.Latin1.GetBytes("MZ....AMISCE Utility. Ver 5.05.01.0002\0..."));
        var tool = Scewin.Inspect(fake);
        Assert.False(tool.SignatureValid);
        Assert.Contains("not signed by AMI", tool.Problem);

        // Validly signed, but by Microsoft: still refused.
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");
        if (File.Exists(notepad)) Assert.False(Scewin.VerifySignature(notepad).Valid);
    }
}
