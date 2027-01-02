using System.IO.Compression;
using System.Text;
using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;

namespace Amethyst.Core.Tests;

/// <summary>
/// Driver choice, the Builder, installing, backup and rollback. Everything runs on a made-up package laid out like NVIDIA's
/// and a made-up Windows: no driver is downloaded, started or changed.
/// </summary>
[Collection("registry")]
public class DriverBuilderTests
{
    // ---------- A made-up package ----------

    private const string Consent = """
            <file name="setup.exe" core="true" />
            <file name="${{InstallerDllDirectory}}/NVI2.dll" core="true" />
            <file name="${{EulaHtmlFile}}" />
            <file name="${{FunctionalConsentFile}}" />
            <file name="${{PrivacyPolicyFile}}" />
        """;

    private static string Nvi(string name, string version, string dependencies = "") =>
        $$$"""<?xml version="1.0"?><nvi name="{{{name}}}" title="${{title}}" version="${{version}}"><strings><string name="title" value="NVIDIA {{{name}}}"/><string name="version" value="{{{version}}}"/></strings><dependencies>{{{dependencies}}}</dependencies></nvi>""";

    private static void Put(string root, string path, string text)
    {
        var f = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, text);
    }

    private static string MakePackage(string root, string version = "617.14", bool experience = false)
    {
        Put(root, "setup.exe", "signed setup");
        Put(root, "ListDevices.txt", "devices");
        Put(root, @"NVI2\NVI2.dll", "signed installer");
        Put(root, @"NVI2\theme.cfg", "theme");
        Put(root, @"Display.Driver\DisplayDriver.nvi", Nvi("Display.Driver", version, """<package type="uninstalls" package="Display.3DVision"/>"""));
        Put(root, @"Display.Driver\NV_DISP.CAT", "catalog");
        Put(root, @"Display.Driver\NVCPL\panel.appx", "panel");
        Put(root, @"Display.Driver\nv_dispi.inf", """
            [Version]
            DriverVer = 09/17/2026, 32.0.16.1714
            [Manufacturer]
            %NVIDIA_A% = NVIDIA_Devices,NTamd64.10.0...17134,NTamd64.10.0...26200
            [NVIDIA_Devices.NTamd64.10.0...17134]
            %A% = Section001, PCI\VEN_10DE&DEV_2C05
            %B% = Section002, PCI\VEN_10DE&DEV_2560&SUBSYS_88D1103C
            [NVIDIA_Devices.NTamd64.10.0...26200]
            %A% = Section003, PCI\VEN_10DE&DEV_2C05
            [Strings]
            A = "PCI\VEN_10DE&DEV_FFFF isn't a device row"
            """);
        Put(root, @"PhysX\PhysX.nvi", Nvi("Display.PhysX", "9.23", """<package type="after" package="Display.Driver"/>"""));
        Put(root, @"HDAudio\HDAudio.nvi", Nvi("HDAudio.Driver", "1.4"));
        Put(root, @"PPC\UCSI.nvi", Nvi("USBC", "1.5"));
        Put(root, @"NvMystery\Mystery.nvi", Nvi("Mystery", "1.0"));
        Put(root, @"NvNoManifest\data.bin", "?");
        Put(root, @"NvTelemetry\NvTelemetry.nvi", Nvi("NvTelemetry", "19"));
        Put(root, @"NvContainer\NvContainer.nvi", Nvi("NvContainer", "1.4"));
        if (experience) Put(root, @"GFExperience\GFExperience.nvi", Nvi("Display.GFExperience", "3.28", """<package type="requires" package="NvContainer"/>"""));
        else
        {
            Put(root, @"NvApp\NvApp.nvi", Nvi("Display.NvApp", "11", """<package type="installs" package="VirtualAudio.Driver"/><package type="requires" package="NvContainer"/>"""));
            Put(root, @"NvApp\EULA.html", "terms");
            Put(root, @"ShadowPlay\ShadowPlay.nvi", Nvi("ShadowPlay", "11", """<package type="requires" package="Display.NvApp"/>"""));
            Put(root, @"FrameViewSDK\FrameView.nvi", Nvi("FrameViewSdk", "1.4"));
        }
        var app = """<bool name="IsNvAppComponent" value="true"/>""";
        Put(root, "setup.cfg", $$$"""
            <?xml version="1.0"?>
            <setup title="${{ProductTitle}}" version="{{{version}}}">
              <strings>
                <string name="EulaHtmlFile" value="NvApp/EULA.html" />
                <string name="FunctionalConsentFile" value="NvApp\Consent.html" />
                <string name="PrivacyPolicyFile" value="NvApp\Privacy.html" />
                <string name="EulaHtmlFileFullPath" value="${{InstallerDirectory}}/${{EulaHtmlFile}}" />
                <string name="InstallerDllDirectory" value="NVI2" />
              </strings>
              <filter name="isDCHPackage" />
              <install>
                <sub-package name="Display.Driver" disposition="critical" />
                <sub-package name="Display.NvApp">{{{app}}}</sub-package>
                <sub-package name="NvContainer">{{{app}}}</sub-package>
                <sub-package name="ShadowPlay">{{{app}}}</sub-package>
                <sub-package name="FrameViewSdk">{{{app}}}</sub-package>
                <sub-package name="Display.PhysX" />
              </install>
              <manifest>
            {{{Consent}}}
              </manifest>
            </setup>
            """.Trim());
        return root;
    }

    private static readonly BuildHardware Desktop = new() { AudioConnected = false, AudioDefault = false, UsbC = false, WindowsBuild = 26300, Device = 0x2C05, GpuName = "GeForce RTX 5070 Ti" };

    private static Authenticode.Result AllSigned(string file, string? signer) => new(true, signer ?? "Microsoft Corporation", "Signed.");

    private static (DriverSource Source, NvidiaPackage Package) Unpacked(string version = "617.14", bool experience = false)
    {
        var source = new DriverSource { Id = version + "-0123abcd", FileName = version + "-desktop.exe", Sha256 = new string('a', 64), Signer = "NVIDIA Corporation", Version = version, Prepared = DateTime.Now };
        MakePackage(source.Folder, version, experience);
        Json.Save(source.Folder + ".json", source);
        return (source, NvidiaPackage.Analyse(source.Folder));
    }

    private static Dictionary<string, string> Snapshot(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(folder, f), f => NvidiaBuilder.Hash(f));

    // ---------- Which driver ----------

    private static DriverRelease Release(string v, bool studio = false) => new(GpuVendor.Nvidia, v, studio ? "NVIDIA Studio Driver" : "GeForce Game Ready Driver", null, null, $"https://us.download.nvidia.com/Windows/{v}/{v}{(studio ? "-nsd" : "")}.exe", null, true) { Studio = studio };

    [Fact]
    public void The_preferred_version_is_used_only_when_nvidia_offers_it()
    {
        var yes = DriverPlan.Choose([Release("621.47"), Release("617.14"), Release("616.64")]);
        Assert.True(yes.IsPreferred);
        Assert.Equal("617.14", yes.Release!.Version);

        // GTX 10 cards: their drivers end before it.
        var old = DriverPlan.Choose([Release("582.78"), Release("581.80")]);
        Assert.False(old.IsPreferred);
        Assert.Equal("582.78", old.Release!.Version);
        Assert.Contains("end at 582.78", old.Reason);

        // Same generation first, then the nearest number.
        Assert.Equal("617.40", DriverPlan.Choose([Release("621.47"), Release("617.40"), Release("616.99")]).Release!.Version);
        Assert.Equal("616.64", DriverPlan.Choose([Release("621.47"), Release("616.64"), Release("610.88")]).Release!.Version);
        var none = DriverPlan.Choose([]);
        Assert.Null(none.Release);
        Assert.False(none.IsPreferred);
    }

    [Theory]
    [InlineData("621.47", "617.14", DriverStep.Downgrade)]
    [InlineData("617.14", "617.14", DriverStep.Same)]
    [InlineData("99.9", "617.14", DriverStep.Update)]
    [InlineData(null, "617.14", DriverStep.Fresh)]
    public void Steps_compare_as_numbers(string? installed, string target, DriverStep step) => Assert.Equal(step, DriverPlan.Compare(installed, target));

    [Fact]
    public void Newest_prefers_game_ready_and_the_edition_is_only_told_when_certain()
    {
        List<DriverRelease> list = [Release("617.14"), Release("621.47", studio: true), Release("621.47")];
        Assert.False(DriverPlan.Latest(list)!.Studio);
        Assert.Equal("Game Ready", DriverPlan.EditionOf("617.14", list));
        Assert.Null(DriverPlan.EditionOf("621.47", list)); // released as both
        Assert.Null(DriverPlan.EditionOf("600.00", list));
    }

    [Fact]
    public void Installed_driver_details_come_from_what_windows_says()
    {
        Assert.Equal("DCH", InstalledDriver.TypeOf(@"\SystemRoot\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_1\nvlddmkm.sys"));
        Assert.Equal("Standard", InstalledDriver.TypeOf(@"\SystemRoot\system32\DRIVERS\nvlddmkm.sys".Replace("DRIVERS", "drivers")));
        Assert.Null(InstalledDriver.TypeOf(null));
        Assert.Equal("R615", InstalledDriver.BranchName("r615_00"));
        Assert.Null(InstalledDriver.BranchName("other"));
    }

    [Fact]
    public void A_laptop_gets_the_laptop_product_when_names_are_shared()
    {
        const string products = """<r><LookupValue ParentID="107"><Name>GeForce RTX 2060</Name><Value>887</Value></LookupValue><LookupValue ParentID="111"><Name>GeForce RTX 2060</Name><Value>888</Value></LookupValue></r>""";
        var notebooks = DriverSources.NotebookSeries("""<r><LookupValue><Name>GeForce RTX 20 Series</Name><Value>107</Value></LookupValue><LookupValue><Name>GeForce RTX 20 Series (Notebooks)</Name><Value>111</Value></LookupValue></r>""");
        Assert.Equal([111], notebooks);
        Assert.Equal(887, DriverSources.FindNvidiaProduct(products, "NVIDIA GeForce RTX 2060", notebooks, laptop: false)!.ProductId);
        Assert.Equal(888, DriverSources.FindNvidiaProduct(products, "NVIDIA GeForce RTX 2060", notebooks, laptop: true)!.ProductId);
    }

    [Fact]
    public void Release_notes_become_plain_text()
    {
        var text = DriverSources.PlainNotes("%3Cb%3EGame%20Ready%3C%2Fb%3E%3Cul%3E%3Cli%3EFixes%20A%20%26amp%3B%20B%3C%2Fli%3E%3Cscript%3Ealert(1)%3C%2Fscript%3E%3C%2Ful%3E");
        Assert.Contains("Game Ready", text);
        Assert.Contains("• Fixes A & B", text);
        Assert.DoesNotContain("<", text);
    }

    // ---------- Reading a package ----------

    [Fact]
    public void Parts_requirements_and_reasons_are_read_from_nvidias_files()
    {
        using var env = new TestEnv();
        var (_, p) = Unpacked();
        Assert.Equal("617.14", p.Version);
        Assert.Equal("NVIDIA App", p.Generation);
        Assert.Null(p.NotCustomizable);
        Assert.False(p.Part("nv.driver")!.Removable);
        Assert.False(p.Part("nv.installer")!.Removable);
        // Inside the driver's folder: shown, but not removable, and not counted twice.
        Assert.False(p.Part("nv.controlpanel")!.Removable);
        Assert.Equal(0, p.Part("nv.controlpanel")!.Bytes);
        Assert.All(new[] { "nv.physx", "nv.hdaudio", "nv.usbc", "nv.app", "nv.shadowplay", "nv.frameview", "nv.telemetry.client", "nv.pkg:NvMystery" }, id => Assert.True(p.Part(id)!.Removable, id));
        Assert.Contains("no manifest", p.Part("nv.pkg:NvNoManifest")!.Locked);
        Assert.Contains("nv.app", p.Part("nv.shadowplay")!.Needs.Keys);
        Assert.Contains("nv.app", p.Part("nv.frameview")!.Needs.Keys); // only NVIDIA's own mark ties it
        Assert.Empty(p.Part("nv.physx")!.Needs); // "after" is an order, not a requirement
        Assert.Equal("9.23", p.Part("nv.physx")!.Version);
        Assert.Equal("NVIDIA Mystery", p.Part("nv.pkg:NvMystery")!.Name);
        Assert.Equal(Directory.EnumerateFiles(p.Folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length), p.Bytes);
    }

    [Fact]
    public void A_geforce_experience_package_keeps_its_container_with_geforce_experience()
    {
        using var env = new TestEnv();
        var (_, p) = Unpacked("472.12", experience: true);
        Assert.Equal("GeForce Experience", p.Generation);
        Assert.Null(p.Part("nv.app"));
        Assert.Contains("NvContainer", p.Part("nv.gfe")!.Folders);
    }

    [Fact]
    public void A_part_the_driver_requires_cannot_be_left_out()
    {
        using var env = new TestEnv();
        var (s, _) = Unpacked();
        Put(s.Folder, @"Display.Driver\DisplayDriver.nvi", Nvi("Display.Driver", "617.14", """<package type="requires" package="Mystery"/>"""));
        var p = NvidiaPackage.Analyse(s.Folder);
        Assert.Contains("requires it", p.Part("nv.pkg:NvMystery")!.Locked);
        Assert.Contains("nv.pkg:NvMystery", BuildPlan.FromPreset(p, BuildPreset.Minimal, Desktop).Kept);
    }

    [Fact]
    public void An_unfamiliar_layout_is_shown_but_nothing_can_be_left_out()
    {
        using var env = new TestEnv();
        var (s, _) = Unpacked();
        File.WriteAllText(Path.Combine(s.Folder, "setup.cfg"), "not xml");
        var p = NvidiaPackage.Analyse(s.Folder);
        Assert.NotNull(p.NotCustomizable);
        Assert.All(p.Parts, x => Assert.False(x.Removable));
        Assert.False(BuildPlan.FromPreset(p, BuildPreset.Minimal, Desktop).Reduced);
        Assert.Equal("617.14", p.Version); // from the driver itself

        Directory.Delete(Path.Combine(s.Folder, "Display.Driver"), true);
        Assert.Throws<InvalidDataException>(() => NvidiaPackage.Analyse(s.Folder));
    }

    [Theory]
    [InlineData(0x2C05, null, 26300, true)]
    [InlineData(0x2C05, null, 22631, true)]
    [InlineData(0x2C05, null, 10240, false)]  // Windows too old for any list
    [InlineData(0x1B80, null, 22631, false)]  // a card it isn't for
    [InlineData(0xFFFF, null, 22631, false)]  // named only in the text section
    [InlineData(0x2560, "88D1103C", 22631, true)]
    [InlineData(0x2560, "00000000", 22631, false)] // another maker's laptop
    [InlineData(0x2560, "88D1103C", 26300, false)] // only in the list for older Windows
    public void Cards_and_windows_builds_are_matched_like_windows_does(int device, string? subsystem, int build, bool supported)
    {
        using var env = new TestEnv();
        var (_, p) = Unpacked();
        Assert.Equal(supported, p.Support.Supports(device, subsystem, build));
    }

    [Fact]
    public void Compatibility_says_why()
    {
        using var env = new TestEnv();
        var (_, p) = Unpacked();
        Assert.True(BuildPlan.Compatibility(p, Desktop).Compatible);
        Assert.Contains("17134", BuildPlan.Compatibility(p, Desktop with { WindowsBuild = 10240 }).Message);
        Assert.False(BuildPlan.Compatibility(p, Desktop with { Device = 0x1B80 }).Compatible);
        Assert.Null(BuildPlan.Compatibility(p, new BuildHardware()).Compatible); // no NVIDIA card
    }

    // ---------- Choosing ----------

    [Fact]
    public void Presets_follow_the_hardware()
    {
        using var env = new TestEnv();
        var (_, p) = Unpacked();
        var minimal = BuildPlan.FromPreset(p, BuildPreset.Minimal, Desktop);
        Assert.Equal(["nv.controlpanel", "nv.driver", "nv.installer", "nv.pkg:NvNoManifest"], minimal.Kept.Order(StringComparer.Ordinal));
        var gaming = BuildPlan.FromPreset(p, BuildPreset.Gaming, Desktop);
        Assert.Equal(minimal.Kept.Concat(["nv.physx", "nv.pkg:NvMystery"]).Order(), gaming.Kept.Order());

        var monitorSound = Desktop with { AudioConnected = true };
        Assert.DoesNotContain("nv.hdaudio", BuildPlan.FromPreset(p, BuildPreset.Minimal, monitorSound).Kept);
        Assert.Contains("nv.hdaudio", BuildPlan.FromPreset(p, BuildPreset.Gaming, monitorSound).Kept);
        Assert.Contains("nv.hdaudio", BuildPlan.FromPreset(p, BuildPreset.Minimal, monitorSound with { AudioDefault = true }).Kept);
        Assert.Contains("nv.usbc", BuildPlan.FromPreset(p, BuildPreset.Minimal, Desktop with { UsbC = true }).Kept);
        // Not knowing is no reason to take something away.
        var unknown = BuildPlan.FromPreset(p, BuildPreset.Minimal, new BuildHardware());
        Assert.Superset(new HashSet<string> { "nv.hdaudio", "nv.usbc" }, unknown.Kept);

        var full = BuildPlan.FromPreset(p, BuildPreset.Full, Desktop);
        Assert.False(full.Reduced);
        Assert.All(full.Parts, x => Assert.True(x.Keep));
    }

    [Theory]
    [InlineData(@"{1}.HDAUDIO\FUNC_01&VEN_10DE&DEV_00AB&SUBSYS_10DE0000\5&1", true)] // also with Windows' own sound driver
    [InlineData(@"{1}.HDAUDIO\FUNC_01&VEN_1002&DEV_AA01\5&1", false)]
    [InlineData(@"{1}.USB\VID_26CE&PID_0A0B\9", false)]
    [InlineData(null, false)]
    public void Sound_outputs_are_matched_by_hardware_not_by_name(string? device, bool nvidia) => Assert.Equal(nvidia, BuildHardware.OnNvidiaCard(device));

    [Fact]
    public void Switching_a_part_takes_what_it_is_tied_to_along()
    {
        using var env = new TestEnv();
        var (_, p) = Unpacked();
        var plan = BuildPlan.FromPreset(p, BuildPreset.Minimal, Desktop).With("nv.shadowplay", true, Desktop);
        Assert.Equal(BuildPreset.Custom, plan.Preset);
        Assert.Superset(new HashSet<string> { "nv.shadowplay", "nv.app" }, plan.Kept);
        Assert.DoesNotContain("nv.app", plan.With("nv.app", false, Desktop).Kept);
        Assert.DoesNotContain("nv.shadowplay", plan.With("nv.app", false, Desktop).Kept);
        Assert.Contains("nv.driver", plan.With("nv.driver", false, Desktop).Kept);
        // Asked for directly, a missing requirement is added and explained.
        var direct = BuildPlan.FromSelection(p, ["nv.shadowplay"], Desktop);
        Assert.Contains("Needed by", direct.Parts.Single(x => x.Part.Id == "nv.app").Reason);
    }

    [Fact]
    public void Leaving_out_something_in_use_warns()
    {
        using var env = new TestEnv();
        var (_, p) = Unpacked();
        var used = Desktop with { AudioConnected = true, AudioDefault = true, UsbC = true, Laptop = true };
        var plan = BuildPlan.FromSelection(p, [], used);
        Assert.Contains(plan.Warnings, w => w.Contains("sound plays through this graphics card"));
        Assert.Contains(plan.Warnings, w => w.Contains("USB-C"));
        Assert.Contains(plan.Warnings, w => w.Contains("Battery Boost"));
        Assert.Contains(plan.Warnings, w => w.Contains("NVIDIA Mystery"));
        Assert.Empty(BuildPlan.FromPreset(p, BuildPreset.Full, used).Warnings);
    }

    // ---------- Building ----------

    [Fact]
    public void A_build_holds_exactly_the_chosen_parts_and_the_original_is_untouched()
    {
        using var env = new TestEnv();
        var (s, p) = Unpacked();
        var before = Snapshot(s.Folder);
        var builder = new NvidiaBuilder(AllSigned);
        var b = builder.Build(s, BuildPlan.FromPreset(p, BuildPreset.Gaming, Desktop), "1.0");

        Assert.Equal(before, Snapshot(s.Folder));
        Assert.True(b.Reduced);
        Assert.Equal(["Display.Driver", "NVI2", "NvMystery", "NvNoManifest", "PhysX"], Directory.GetDirectories(b.Folder).Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal));
        // Everything kept is byte for byte NVIDIA's, except the one text file.
        foreach (var (file, hash) in Snapshot(b.Folder).Where(f => f.Key is not ("setup.cfg" or NvidiaBuilder.ManifestName))) Assert.Equal(before[file], hash);
        var config = File.ReadAllText(Path.Combine(b.Folder, "setup.cfg"));
        Assert.DoesNotContain("""<file name="${{EulaHtmlFile}}" />""", config);
        Assert.Contains("""<string name="EulaHtmlFileFullPath" """, config);
        Assert.Contains("""<file name="${{InstallerDllDirectory}}/NVI2.dll" core="true" />""", config);
        Assert.Equal(3, b.Edits.Count);

        var saved = Assert.Single(NvidiaBuilder.Builds());
        Assert.Equal(s.Sha256, saved.SourceSha256);
        Assert.Contains(saved.Parts, x => x is { Id: "nv.app", Kept: false, Reason.Length: > 0 });
        Assert.Contains(saved.Warnings, w => w == NvidiaBuilder.SignatureNote);
        Assert.NotEmpty(saved.Log);
        Assert.Empty(builder.Verify(b.Folder));
    }

    [Fact]
    public void A_full_build_is_the_same_as_nvidias_and_is_not_called_reduced()
    {
        using var env = new TestEnv();
        var (s, p) = Unpacked();
        var b = new NvidiaBuilder(AllSigned).Build(s, BuildPlan.FromPreset(p, BuildPreset.Full, Desktop), "1.0");
        Assert.False(b.Reduced);
        Assert.Empty(b.Edits);
        var built = Snapshot(b.Folder);
        built.Remove(NvidiaBuilder.ManifestName);
        Assert.Equal(Snapshot(s.Folder), built);
    }

    [Fact]
    public void A_plan_that_leaves_out_something_required_is_refused()
    {
        using var env = new TestEnv();
        var (s, p) = Unpacked();
        var good = BuildPlan.FromPreset(p, BuildPreset.Full, Desktop);
        BuildPlan Without(string id) => new() { Package = p, Preset = BuildPreset.Custom, Parts = good.Parts.Select(d => d.Part.Id == id ? d with { Keep = false } : d).ToList() };
        var builder = new NvidiaBuilder(AllSigned);
        Assert.Throws<InvalidOperationException>(() => builder.Build(s, Without("nv.driver"), "1.0"));
        Assert.Throws<InvalidOperationException>(() => builder.Build(s, Without("nv.app"), "1.0")); // ShadowPlay is kept and needs it
        Assert.Empty(Directory.GetDirectories(NvidiaBuilder.BuildsFolder));
    }

    [Fact]
    public void A_failed_or_cancelled_build_leaves_nothing_behind()
    {
        using var env = new TestEnv();
        var (s, p) = Unpacked();
        var plan = BuildPlan.FromPreset(p, BuildPreset.Gaming, Desktop);
        Assert.Throws<InvalidDataException>(() => new NvidiaBuilder((f, _) => f.EndsWith(".CAT", StringComparison.OrdinalIgnoreCase) ? new(false, null, "bad") : new(true, "x", "")).Build(s, plan, "1.0"));
        Assert.ThrowsAny<OperationCanceledException>(() => new NvidiaBuilder(AllSigned).Build(s, plan, "1.0", ct: new CancellationToken(true)));
        Assert.Empty(Directory.GetDirectories(NvidiaBuilder.BuildsFolder));
    }

    [Fact]
    public void Changed_missing_and_added_files_are_found()
    {
        using var env = new TestEnv();
        var (s, p) = Unpacked();
        var builder = new NvidiaBuilder(AllSigned);
        var b = builder.Build(s, BuildPlan.FromPreset(p, BuildPreset.Minimal, Desktop), "1.0");
        File.WriteAllText(Path.Combine(b.Folder, "NVI2", "NVI2.dll"), "signed instaLLer"); // same length
        File.Delete(Path.Combine(b.Folder, "ListDevices.txt"));
        File.WriteAllText(Path.Combine(b.Folder, "version.dll"), "planted");
        var problems = builder.Verify(b.Folder);
        Assert.Equal(3, problems.Count);
        Assert.Contains(@"Changed: NVI2\NVI2.dll", problems);
        Assert.Contains("Missing: ListDevices.txt", problems);
        Assert.Contains("Added later: version.dll", problems);
    }

    [Fact]
    public void The_config_keeps_its_encoding_and_line_endings()
    {
        using var env = new TestEnv();
        var (s, _) = Unpacked();
        var path = Path.Combine(s.Folder, "setup.cfg");
        var text = File.ReadAllText(path).ReplaceLineEndings("\r\n").Replace("ProductTitle", "Prodüct");
        File.WriteAllText(path, text, new UTF8Encoding(true));
        var b = new NvidiaBuilder(AllSigned).Build(s, BuildPlan.FromPreset(NvidiaPackage.Analyse(s.Folder), BuildPreset.Minimal, Desktop), "1.0");
        var bytes = File.ReadAllBytes(Path.Combine(b.Folder, "setup.cfg"));
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var after = Encoding.UTF8.GetString(bytes[3..]);
        Assert.Contains("Prodüct", after);
        Assert.Equal(after.Count(c => c == '\n'), after.Split("\r\n").Length - 1);
        Assert.Equal(text.Split("\r\n").Length - 3, after.Split("\r\n").Length);
    }

    [Fact]
    public void Zip_and_cleanup()
    {
        using var env = new TestEnv();
        var (s, p) = Unpacked();
        var b = new NvidiaBuilder(AllSigned).Build(s, BuildPlan.FromPreset(p, BuildPreset.Minimal, Desktop), "1.0");
        var zip = Path.Combine(env.DataDir, "out.zip");
        NvidiaBuilder.ExportZip(b, zip);
        using (var z = ZipFile.OpenRead(zip)) Assert.Equal(b.Files.Count + 1, z.Entries.Count);
        Assert.False(File.Exists(zip + ".partial"));

        Directory.CreateDirectory(Path.Combine(NvidiaBuilder.BuildsFolder, "building-old"));
        Assert.Equal(p.Bytes, NvidiaBuilder.TemporaryBytes());
        Assert.Equal(p.Bytes, NvidiaBuilder.CleanTemporary());
        Assert.Empty(NvidiaBuilder.Sources());
        Assert.Single(NvidiaBuilder.Builds()); // finished ones stay
        NvidiaBuilder.Delete(b);
        Assert.Empty(NvidiaBuilder.Builds());
        Assert.Throws<InvalidOperationException>(() => NvidiaBuilder.Delete(new BuildManifest { Id = @"..\..\.." }));
    }

    [Fact]
    public void Installers_are_checked_unpacked_once_and_cleaned_up_after_a_failure()
    {
        using var env = new TestEnv();
        var junk = Path.Combine(env.DataDir, "junk.exe");
        File.WriteAllBytes(junk, new byte[5000]);
        // The real check: an unsigned file never gets as far as being unpacked.
        Assert.Contains("wasn't used", Assert.Throws<InvalidDataException>(() => new NvidiaBuilder().Prepare(junk, "test")).Message);
        // Signed, but not an archive.
        Assert.Throws<NotSupportedException>(() => new NvidiaBuilder(AllSigned).Prepare(junk, "test"));
        Assert.Empty(Directory.GetFileSystemEntries(NvidiaBuilder.SourcesFolder));
        Assert.True(File.Exists(junk));

        if (SelfExtracting(env, d => MakePackage(d)) is not { } installer) return; // needs 7-Zip to make the archive
        var builder = new NvidiaBuilder(AllSigned);
        var s = builder.Prepare(installer, "test");
        Assert.Equal("617.14", s.Version);
        Assert.Equal(NvidiaBuilder.Hash(installer), s.Sha256);
        Assert.Equal(s.Id, builder.Prepare(installer, "test").Id); // recognised, not unpacked again
        Assert.Single(NvidiaBuilder.Sources());

        // Damaged halfway: whatever came out before the damage is deleted.
        var bytes = File.ReadAllBytes(installer);
        for (var i = 70_000 + 40; i < 70_000 + 200; i++) bytes[i] ^= 0x5A;
        var damaged = Path.Combine(env.DataDir, "damaged.exe");
        File.WriteAllBytes(damaged, bytes);
        Assert.ThrowsAny<Exception>(() => builder.Prepare(damaged, "test"));
        // Signed by NVIDIA, but not a graphics driver.
        var other = SelfExtracting(env, d => Put(d, "setup.exe", "another program"), "other")!;
        Assert.Throws<InvalidDataException>(() => builder.Prepare(other, "test"));
        Assert.Equal(2, Directory.GetFileSystemEntries(NvidiaBuilder.SourcesFolder).Length); // the good one and its record
    }

    private static string? SelfExtracting(TestEnv env, Action<string> fill, string name = "driver")
    {
        var sevenZip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");
        if (!File.Exists(sevenZip)) return null;
        var src = Path.Combine(env.DataDir, name);
        Directory.CreateDirectory(src);
        fill(src);
        var archive = src + ".7z";
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(sevenZip, $"a -t7z \"{archive}\" .") { WorkingDirectory = src, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        File.WriteAllBytes(src + ".exe", [.. new byte[70_000], .. File.ReadAllBytes(archive)]);
        return src + ".exe";
    }

    // ---------- Installing, backing up, rolling back ----------

    /// <summary>A PC that only exists here.</summary>
    private sealed class FakeWindows : IDriverSystem
    {
        public string Version = "621.47";
        public string Device = "pci\\ven_10de&dev_2c05";
        public string? Inf = "oem36.inf";
        public int Exit;
        public string? InstallsVersion = "617.14";
        public bool ExportWorks = true, InfWorks = true;
        public Func<string, string?, Authenticode.Result> Signatures = AllSigned;
        public List<string> Calls { get; } = [];

        private static string Windows(string v) { var d = v.Replace(".", "").PadLeft(5, '0'); return $"32.0.1{d[0]}.{d[1..]}"; }
        public List<GpuAdapter> Adapters() => [new(GpuVendor.Nvidia, "GeForce RTX 5070 Ti", Windows(Version), Version, Device, null) { InfFile = Inf }];
        public Authenticode.Result Verify(string file, string? signer) => Signatures(file, signer);
        public Task SettleAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<int> RunAsync(string file, string arguments, string folder, bool showWindow, TimeSpan timeout, CancellationToken ct)
        {
            Calls.Add($"run {Path.GetFileName(file)} {arguments}{(showWindow ? " window" : "")}");
            if (InstallsVersion != null) Version = InstallsVersion;
            return Task.FromResult(Exit);
        }
        public Task<(bool, string)> ExportAsync(string inf, string folder, CancellationToken ct)
        {
            Calls.Add("export " + inf);
            if (!ExportWorks) return Task.FromResult((false, "no"));
            File.WriteAllText(Path.Combine(folder, "nv_dispi.inf"), Version);
            File.WriteAllText(Path.Combine(folder, "nv_disp.cat"), "c");
            return Task.FromResult((true, ""));
        }
        public (bool, bool, string) InstallInf(string inf)
        {
            Calls.Add("inf " + Path.GetFileName(inf));
            if (!InfWorks) return (false, false, "Access is denied.");
            Version = File.ReadAllText(inf);
            return (true, false, "");
        }
    }

    private static BuildManifest Built()
    {
        var (s, p) = Unpacked();
        return new NvidiaBuilder(AllSigned).Build(s, BuildPlan.FromPreset(p, BuildPreset.Gaming, Desktop), "1.0");
    }

    private static Task<JobResult> Install(FakeWindows w, BuildManifest b, Action<GpuDriverInstallJob>? change = null)
    {
        var job = new GpuDriverInstallJob { Vendor = GpuVendor.Nvidia, PackageFolder = b.Folder, Version = "617.14", AllowDowngrade = true, Backup = true };
        change?.Invoke(job);
        return DriverInstaller.InstallAsync(job, new RegistryAccess(null), null, default, w);
    }

    [Fact]
    public async Task Installing_a_build_backs_up_first_and_checks_the_version_afterwards()
    {
        using var env = new TestEnv();
        var w = new FakeWindows();
        var r = await Install(w, Built(), j => j.Clean = true);
        Assert.True(r.AllSucceeded, string.Join("; ", r.Results.Select(x => x.Message)));
        Assert.Equal(["export oem36.inf", "run setup.exe -s -noreboot -noeula -clean"], w.Calls);
        Assert.Equal("621.47", Assert.Single(DriverBackups.All()).Version);

        w = new FakeWindows { Version = "610.88" };
        await Install(w, NvidiaBuilder.Builds()[0], j => j.ShowSetup = true);
        Assert.Equal("run setup.exe -noreboot -noeula window", w.Calls[^1]);
    }

    [Fact]
    public async Task Nothing_is_installed_when_something_is_wrong_beforehand()
    {
        using var env = new TestEnv();
        var b = Built();
        async Task Refused(FakeWindows w, Action<GpuDriverInstallJob>? change = null)
        {
            var r = await Install(w, b, change);
            Assert.False(r.AllSucceeded);
            Assert.DoesNotContain(w.Calls, c => c.StartsWith("run"));
        }
        await Refused(new(), j => j.AllowDowngrade = false);           // an older version nobody agreed to
        await Refused(new() { ExportWorks = false });                  // no backup
        Assert.Empty(DriverBackups.All());
        Assert.Empty(Directory.GetFileSystemEntries(DriverBackups.Root));
        await Refused(new() { Signatures = (_, _) => new(false, null, "bad") });
        await Refused(new(), j => j.Version = "621.47");               // not the version that was confirmed
        await Refused(new(), j => j.PackageFolder = env.DataDir);      // not one of Amethyst's folders
        File.WriteAllText(Path.Combine(b.Folder, "planted.dll"), "x");
        await Refused(new());
    }

    [Fact]
    public async Task A_failed_installation_is_reported_as_one()
    {
        using var env = new TestEnv();
        var b = Built();
        var r = await Install(new FakeWindows { Exit = 5, InstallsVersion = null }, b);
        Assert.Contains("error 5", r.Results[^1].Message);
        Assert.False(r.Results[^1].Success);
        r = await Install(new FakeWindows { Exit = 0, InstallsVersion = null }, b); // setup says fine, Windows doesn't
        Assert.False(r.Results[^1].Success);
        r = await Install(new FakeWindows { Exit = -1, InstallsVersion = null }, b);
        Assert.Contains("in time", r.Results[^1].Message);
    }

    [Fact]
    public async Task Rolling_back_puts_the_old_version_in_place()
    {
        using var env = new TestEnv();
        var w = new FakeWindows();
        await Install(w, Built());
        Assert.Equal("617.14", w.Version);
        var backup = Assert.Single(DriverBackups.All());

        Assert.False((await DriverBackups.RestoreAsync(new FakeWindows { Device = "pci\\ven_10de&dev_1b80" }, backup.Id, default)).Success);
        Assert.False((await DriverBackups.RestoreAsync(new FakeWindows { Signatures = (_, _) => new(false, null, "bad") }, backup.Id, default)).Success);
        var denied = await DriverBackups.RestoreAsync(new FakeWindows { Version = "617.14", InfWorks = false }, backup.Id, default);
        Assert.Contains("617.14, stays", denied.Message);
        Assert.False((await DriverBackups.RestoreAsync(w, "missing", default)).Success);

        var ok = await DriverBackups.RestoreAsync(w, backup.Id, default);
        Assert.True(ok.Success, ok.Message);
        Assert.Equal("621.47", w.Version);
        DriverBackups.Delete(backup);
        Assert.Empty(DriverBackups.All());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("display.inf")]
    [InlineData("oem1.inf & calc.exe")]
    public async Task Only_an_added_driver_can_be_backed_up(string? inf)
    {
        using var env = new TestEnv();
        var w = new FakeWindows { Inf = inf };
        Assert.False((await DriverBackups.CreateAsync(w, GpuVendor.Nvidia, "test", default)).Result.Success);
        Assert.False((await DriverBackups.CreateAsync(w, GpuVendor.Amd, "test", default)).Result.Success); // no such card
        Assert.Empty(w.Calls);
    }

    [Fact]
    public async Task The_same_driver_is_backed_up_once()
    {
        using var env = new TestEnv();
        var w = new FakeWindows();
        await DriverBackups.CreateAsync(w, GpuVendor.Nvidia, "test", default);
        Assert.True((await DriverBackups.CreateAsync(w, GpuVendor.Nvidia, "test", default)).Result.Success);
        Assert.Single(w.Calls);
    }
}
