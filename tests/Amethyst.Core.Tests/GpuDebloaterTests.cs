using System.Diagnostics;
using System.Text;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Tests;

/// <summary>
/// GPU Driver Debloater logic that can be checked without a GPU: the catalogs, parsing of Windows and vendor data,
/// package analysis and stripping on synthetic packages, and the safety checks. Nothing here changes the system.
/// </summary>
[Collection("registry")]
public class GpuDebloaterTests
{
    // ---------- Catalog ----------

    [Fact]
    public void Catalog_ids_are_unique_and_essentials_are_never_selectable()
    {
        var all = NvidiaCatalog.Rules.Concat(AmdCatalog.Rules).ToList();
        Assert.Equal(all.Count, all.Select(r => r.Id).Distinct().Count());
        foreach (var r in all)
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Name), r.Id);
            Assert.False(string.IsNullOrWhiteSpace(r.Description), r.Id);
            if (r.Category == ComponentCategory.Essential)
            {
                Assert.Equal(PresetLevel.CustomOnly, r.Preset);
                Assert.Equal(RemovalMethod.None, r.Method);
                var c = new GpuComponent { Id = r.Id, Category = r.Category, Method = r.Method };
                Assert.False(c.Selectable, r.Id);
            }
            else Assert.NotEqual(RemovalMethod.None, r.Method);
        }
    }

    [Fact]
    public void Essential_driver_parts_are_protected()
    {
        foreach (var id in new[] { "nv.driver", "nv.installer", "nv.physx", "nv.cuda", "nv.svc.display", "nv.controlpanel", "amd.driver", "amd.software" })
            Assert.Equal(ComponentCategory.Essential, GpuCatalog.Find(id)!.Category);
        // The display driver's own container service must never be a removal target.
        Assert.DoesNotContain(NvidiaCatalog.Rules.Where(r => r.Category != ComponentCategory.Essential).SelectMany(r => r.Services),
            s => s.Equals("NVDisplay.ContainerLocalSystem", StringComparison.OrdinalIgnoreCase));
        // No optional rule removes a folder the driver needs.
        var optionalFolders = NvidiaCatalog.Rules.Where(r => r.Category != ComponentCategory.Essential).SelectMany(r => r.PackageFolders);
        Assert.Empty(optionalFolders.Intersect(NvidiaCatalog.EssentialFolders, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Minimal_includes_everything_recommended_selects()
    {
        foreach (var r in NvidiaCatalog.Rules.Concat(AmdCatalog.Rules))
            if (GpuCatalog.InPreset(r.Preset, "recommended")) Assert.True(GpuCatalog.InPreset(r.Preset, "minimal"), r.Id);
        Assert.False(GpuCatalog.InPreset(PresetLevel.CustomOnly, "minimal"));
        Assert.False(GpuCatalog.InPreset(PresetLevel.Minimal, "recommended"));
        Assert.False(GpuCatalog.InPreset(PresetLevel.Recommended, "custom"));
    }

    [Fact]
    public void Only_reversible_methods_are_labelled_reversible()
    {
        GpuComponent C(RemovalMethod m) => new() { Method = m, Category = ComponentCategory.Background };
        Assert.True(C(RemovalMethod.DisableService).Reversible);
        Assert.True(C(RemovalMethod.DisableTask).Reversible);
        Assert.True(C(RemovalMethod.DisableStartup).Reversible);
        Assert.True(C(RemovalMethod.RegistrySetting).Reversible);
        Assert.False(C(RemovalMethod.Uninstall).Reversible);
        Assert.False(C(RemovalMethod.DeleteFiles).Reversible);
    }

    [Fact]
    public void Already_disabled_components_are_not_selectable()
    {
        var c = new GpuComponent { Category = ComponentCategory.Background, Method = RemovalMethod.DisableTask, AlreadyDone = true };
        Assert.False(c.Selectable);
    }

    [Fact]
    public void Amd_chipset_software_is_not_treated_as_graphics()
    {
        foreach (var name in new[] { "AMD Chipset Software", "AMD Ryzen Master", "AMD PSP Driver", "AMD SMBus Driver", "AMD 3D V-Cache Performance Optimizer" })
            Assert.Contains(AmdCatalog.NotGraphics, n => name.Contains(n, StringComparison.OrdinalIgnoreCase));
    }

    // ---------- Detection helpers ----------

    [Theory]
    [InlineData("PCI\\VEN_10DE&DEV_2705", "x", GpuVendor.Nvidia)]
    [InlineData("pci\\ven_1002&dev_73df", "x", GpuVendor.Amd)]
    [InlineData("PCI\\VEN_8086&DEV_A780", "x", GpuVendor.Intel)]
    public void Vendor_comes_from_the_pci_id(string id, string name, GpuVendor expected) => Assert.Equal(expected, GpuDetection.VendorOf(id, name));

    [Fact]
    public void Nvidia_version_is_read_from_the_windows_driver_version()
    {
        Assert.Equal("566.36", SystemInfo.SystemInfoService.NvidiaVersionFromWindows("32.0.15.6636"));
        Assert.Equal("621.47", SystemInfo.SystemInfoService.NvidiaVersionFromWindows("32.0.16.2147"));
    }

    [Fact]
    public void Versions_compare_numerically()
    {
        Assert.True(GpuDetection.CompareVersions("566.36", "566.14") > 0);
        Assert.True(GpuDetection.CompareVersions("26.1.1", "25.12.1") > 0);
        Assert.True(GpuDetection.CompareVersions("9.0", "10.0") < 0);
        Assert.Equal(0, GpuDetection.CompareVersions("24.10.1", "24.10.1"));
    }

    [Fact]
    public void Scheduled_task_xml_is_parsed_with_paths()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-16"?>
            <Tasks>
            <!-- \NvTmRep_CrashReport1_{B2FE1952-0186-46C3-BAEC-A80AA35AC5B8} -->
            <Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Author>NVIDIA Corporation</Author></RegistrationInfo>
              <Settings><Enabled>true</Enabled></Settings>
              <Actions Context="Author"><Exec><Command>C:\Program Files\NVIDIA Corporation\NvTelemetry\NvTelemetryContainer.exe</Command><Arguments>-r</Arguments></Exec></Actions>
            </Task>
            <!-- \AMD\StartDVR -->
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Author>Advanced Micro Devices</Author></RegistrationInfo>
              <Settings><Enabled>false</Enabled></Settings>
              <Actions Context="Author"><Exec><Command>"C:\Program Files\AMD\CNext\CNext\cncmd.exe"</Command></Exec></Actions>
            </Task>
            </Tasks>
            """;
        var tasks = GpuScanner.ParseTasks(xml);
        Assert.Equal(2, tasks.Count);
        Assert.Equal(@"\NvTmRep_CrashReport1_{B2FE1952-0186-46C3-BAEC-A80AA35AC5B8}", tasks[0].Path);
        Assert.True(tasks[0].Enabled);
        Assert.Contains("NvTelemetryContainer.exe -r", tasks[0].Command);
        Assert.Equal("StartDVR", tasks[1].Name);
        Assert.False(tasks[1].Enabled);
        Assert.Equal("Advanced Micro Devices", tasks[1].Author);
        Assert.Matches(GpuCatalog.Find("nv.task.telemetry")!.TaskName!, tasks[0].Name);
        Assert.Matches(GpuCatalog.Find("amd.task.relive")!.TaskName!, tasks[1].Name);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\NVIDIA Corporation\\Installer2\\setup.exe\" -uninstall x", "C:\\Program Files\\NVIDIA Corporation\\Installer2\\setup.exe", "-uninstall x")]
    [InlineData("C:\\Program Files\\AMD\\CIM\\Bin64\\RadeonInstaller.exe /uninstall", "C:\\Program Files\\AMD\\CIM\\Bin64\\RadeonInstaller.exe", "/uninstall")]
    [InlineData("C:\\Windows\\tool.exe", "C:\\Windows\\tool.exe", "")]
    public void Uninstall_commands_are_split_into_program_and_arguments(string command, string file, string args)
    {
        var (f, a) = GpuDebloater.SplitCommand(command);
        Assert.Equal(file, f);
        Assert.Equal(args, a);
    }

    // ---------- Vendor sources ----------

    [Fact]
    public void Nvidia_product_is_found_in_the_lookup_list()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <LookupValueSearch><LookupValues>
              <LookupValue ParentID="127"><Name>NVIDIA GeForce RTX 4070 Ti SUPER</Name><Value>1015</Value></LookupValue>
              <LookupValue ParentID="127"><Name>NVIDIA GeForce RTX 4070</Name><Value>1007</Value></LookupValue>
              <LookupValue ParentID="129"><Name>NVIDIA GeForce RTX 4070 Laptop GPU</Name><Value>1006</Value></LookupValue>
            </LookupValues></LookupValueSearch>
            """;
        Assert.Equal(new DriverSources.NvidiaProduct("NVIDIA GeForce RTX 4070 Ti SUPER", 1015, 127), DriverSources.FindNvidiaProduct(xml, "NVIDIA GeForce RTX 4070 Ti SUPER"));
        Assert.Equal(1007, DriverSources.FindNvidiaProduct(xml, "GeForce RTX 4070")!.ProductId);
        // Laptop GPUs report the plain name in some drivers.
        Assert.Equal(1006, DriverSources.FindNvidiaProduct(xml, "NVIDIA GeForce RTX 4070 Laptop GPU")!.ProductId);
        Assert.Null(DriverSources.FindNvidiaProduct(xml, "NVIDIA GeForce RTX 4080"));
    }

    [Fact]
    public void Nvidia_driver_list_is_parsed_and_betas_and_foreign_hosts_are_dropped()
    {
        const string json = """
            {"Success":"1","IDS":[
              {"downloadInfo":{"Success":"1","ID":"1","Version":"621.47","Name":"GeForce%20Game%20Ready%20Driver","ReleaseDateTime":"Tue Nov 18, 2025","DownloadURL":"https://us.download.nvidia.com/Windows/621.47/621.47-desktop-win10-win11-64bit-international-dch-whql.exe","DownloadURLFileSize":"1.04 GB","DetailsURL":"https://www.nvidia.com/download/driverResults.aspx/1/en-us/","IsBeta":"0","IsWHQL":"1"}},
              {"downloadInfo":{"Version":"622.10","Name":"Beta","DownloadURL":"https://us.download.nvidia.com/Windows/622.10/x.exe","IsBeta":"1","IsWHQL":"0"}},
              {"downloadInfo":{"Version":"600.00","Name":"Mirror","DownloadURL":"https://example.com/600.00.exe","IsBeta":"0","IsWHQL":"1"}}
            ]}
            """;
        var list = DriverSources.ParseNvidiaDrivers(json);
        var d = Assert.Single(list);
        Assert.Equal("621.47", d.Version);
        Assert.Equal("GeForce Game Ready Driver", d.Name);
        Assert.Equal(new DateTime(2025, 11, 18), d.Released);
        Assert.Equal("1.04 GB", d.SizeText);
        Assert.True(d.Whql);
        Assert.Equal("621.47-desktop-win10-win11-64bit-international-dch-whql.exe", d.FileName);
    }

    [Fact]
    public void Amd_product_page_and_installers_are_found()
    {
        const string index = """
            <a href="/en/support/downloads/drivers.html/graphics/radeon-rx/radeon-rx-6000-series/amd-radeon-rx-6600-xt.html">RX 6600 XT</a>
            <a href="/en/support/downloads/drivers.html/graphics/radeon-rx/radeon-rx-7000-series/amd-radeon-rx-7800-xt.html">RX 7800 XT</a>
            """;
        Assert.Equal("https://www.amd.com/en/support/downloads/drivers.html/graphics/radeon-rx/radeon-rx-7000-series/amd-radeon-rx-7800-xt.html",
            DriverSources.FindAmdProductPage(index, "AMD Radeon RX 7800 XT"));
        Assert.NotNull(DriverSources.FindAmdProductPage(index, "AMD Radeon(TM) RX 6600 XT"));
        Assert.Null(DriverSources.FindAmdProductPage(index, "AMD Radeon RX 6600"));

        const string page = """
            <a href="https://drivers.amd.com/drivers/installer/25.30/whql/amd-software-adrenalin-edition-26.11.2-minimalsetup-251120_web.exe">Web</a>
            <a href="https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-26.11.2-win11-b.exe">Full</a>
            <a href="https://drivers.amd.com/drivers/amd-software-adrenalin-edition-26.12.1-win11-b.exe">Optional</a>
            """;
        var list = DriverSources.ParseAmdDrivers(page);
        Assert.Equal(2, list.Count);
        Assert.Equal("26.11.2", list[0].Version); // WHQL first
        Assert.True(list[0].Whql);
        Assert.Equal("26.12.1", list[1].Version);
        Assert.DoesNotContain(list, r => r.Url.Contains("minimalsetup"));
    }

    [Theory]
    [InlineData(GpuVendor.Nvidia, "https://us.download.nvidia.com/Windows/621.47/x.exe", true)]
    [InlineData(GpuVendor.Nvidia, "http://us.download.nvidia.com/Windows/621.47/x.exe", false)]
    [InlineData(GpuVendor.Nvidia, "https://nvidia.com.example.org/x.exe", false)]
    [InlineData(GpuVendor.Nvidia, "https://evilnvidia.com/x.exe", false)]
    [InlineData(GpuVendor.Amd, "https://drivers.amd.com/drivers/x.exe", true)]
    [InlineData(GpuVendor.Amd, "https://drivers.amd.com.evil.net/x.exe", false)]
    [InlineData(GpuVendor.Amd, "https://us.download.nvidia.com/x.exe", false)]
    public void Only_official_https_hosts_are_accepted(GpuVendor vendor, string url, bool ok) =>
        Assert.Equal(ok, DriverSources.IsOfficialDownload(vendor, new Uri(url)));

    [Fact]
    public void Signer_organisation_is_read_from_the_subject()
    {
        Assert.Equal("NVIDIA Corporation", Authenticode.Organisation("CN=NVIDIA Corporation, O=NVIDIA Corporation, L=Santa Clara, S=California, C=US"));
        Assert.Equal("Advanced Micro Devices, Inc.", Authenticode.Organisation("CN=\"Advanced Micro Devices, Inc.\", O=\"Advanced Micro Devices, Inc.\", L=Santa Clara, C=US"));
        Assert.Null(Authenticode.Organisation("CN=Someone"));
    }

    [Fact]
    public void Unsigned_files_fail_verification()
    {
        var f = Path.Combine(Path.GetTempPath(), $"amethyst-unsigned-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(f, Encoding.ASCII.GetBytes("MZ not really a program"));
        try { Assert.False(Authenticode.Verify(f, "NVIDIA Corporation").Valid); }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Microsoft_signed_file_is_valid_but_rejected_for_the_wrong_signer()
    {
        // notepad.exe is catalog-signed on some builds, so use a file with an embedded signature when present.
        var file = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(file)) return;
        var r = Authenticode.Verify(file, "NVIDIA Corporation");
        Assert.False(r.Valid);
    }

    // ---------- Packages ----------

    [Fact]
    public void Crc32_matches_the_standard_check_value() =>
        Assert.Equal(0xCBF43926u, DriverPackages.Crc32("123456789"u8));

    [Fact]
    public void Seven_zip_header_is_found_after_a_stub_and_false_signatures_are_skipped()
    {
        var archive = EmptySevenZip();
        var stub = new byte[5000];
        new Random(1).NextBytes(stub);
        // A bare signature with a bad CRC inside the stub must not be taken for the archive.
        new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }.CopyTo(stub, 100);
        using var ms = new MemoryStream([.. stub, .. archive]);
        Assert.Equal(5000, DriverPackages.FindSevenZip(ms));
        using var none = new MemoryStream(stub);
        Assert.Null(DriverPackages.FindSevenZip(none));
    }

    private static byte[] EmptySevenZip()
    {
        var b = new byte[32];
        new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0x00, 0x04 }.CopyTo(b, 0);
        BitConverter.GetBytes(DriverPackages.Crc32(b.AsSpan(12, 20))).CopyTo(b, 8);
        return b;
    }

    [Fact]
    public void Nvidia_package_is_classified_and_stripped_without_touching_the_driver()
    {
        using var env = new TestEnv();
        var dir = Path.Combine(env.DataDir, "nv");
        foreach (var d in new[] { "Display.Driver", "NVI2", "PhysX", "HDAudio", "NvApp", "NvContainer", "FrameViewSDK", "ShadowPlay", "NvTelemetry", "GFExperience", "Mystery.Part" })
        {
            Directory.CreateDirectory(Path.Combine(dir, d));
            File.WriteAllText(Path.Combine(dir, d, "file.txt"), d);
        }
        File.WriteAllText(Path.Combine(dir, "setup.exe"), "");
        File.WriteAllLines(Path.Combine(dir, "setup.cfg"),
        [
            "<setup>", "<file name=\"${{EulaHtmlFile}}\"/>", "<file name=\"${{FunctionalConsentFile}}\"/>", "<file name=\"${{PrivacyPolicyFile}}\"/>", "<file name=\"keep.dll\"/>", "</setup>",
        ]);

        var pkg = DriverPackages.Analyse(dir, GpuVendor.Nvidia);
        Assert.Contains(pkg.Components, c => c.Id == "nv.driver" && c.Essential);
        Assert.Contains(pkg.Components, c => c.Id == "nv.app" && c.Items.Contains("NvApp") && c.Items.Contains("NvContainer"));
        Assert.Contains(pkg.Components, c => c.Id == "nv.pkg:Mystery.Part" && !c.Known);

        // Minimal preset, not "driver only": unknown parts stay.
        var exclude = pkg.Components.Where(c => !c.Essential && c.Known && GpuCatalog.InPreset(c.Preset, "minimal")).Select(c => c.Id).ToHashSet();
        // Even if an essential id is asked for, it is never removed.
        exclude.Add("nv.driver");
        var result = DriverPackages.Strip(pkg, exclude, driverOnly: false);
        Assert.True(Directory.Exists(Path.Combine(dir, "Display.Driver")));
        Assert.True(Directory.Exists(Path.Combine(dir, "NVI2")));
        Assert.True(Directory.Exists(Path.Combine(dir, "PhysX")));
        Assert.True(Directory.Exists(Path.Combine(dir, "HDAudio")));       // custom-only, not in Minimal
        Assert.True(Directory.Exists(Path.Combine(dir, "Mystery.Part")));
        Assert.False(Directory.Exists(Path.Combine(dir, "NvApp")));
        Assert.False(Directory.Exists(Path.Combine(dir, "NvContainer")));
        Assert.False(Directory.Exists(Path.Combine(dir, "ShadowPlay")));
        Assert.False(Directory.Exists(Path.Combine(dir, "FrameViewSDK")));
        Assert.Contains("NVIDIA App", string.Join(",", result.Removed));
        var cfg = File.ReadAllText(Path.Combine(dir, "setup.cfg"));
        Assert.DoesNotContain("EulaHtmlFile", cfg);
        Assert.DoesNotContain("PrivacyPolicyFile", cfg);
        Assert.Contains("keep.dll", cfg);

        // Driver only: the unknown part goes too, HD Audio stays.
        pkg = DriverPackages.Analyse(dir, GpuVendor.Nvidia);
        DriverPackages.Strip(pkg, new HashSet<string>(), driverOnly: true);
        Assert.False(Directory.Exists(Path.Combine(dir, "Mystery.Part")));
        Assert.True(Directory.Exists(Path.Combine(dir, "HDAudio")));
        Assert.True(Directory.Exists(Path.Combine(dir, "Display.Driver")));
        Assert.Equal(["Display.Driver", "HDAudio", "NVI2", "PhysX"], Directory.GetDirectories(dir).Select(d => Path.GetFileName(d)!).Order().ToArray());
    }

    [Fact]
    public void Not_a_driver_package_is_refused()
    {
        using var env = new TestEnv();
        var dir = Path.Combine(env.DataDir, "notapackage");
        Directory.CreateDirectory(dir);
        Assert.Throws<InvalidDataException>(() => DriverPackages.Analyse(dir, GpuVendor.Nvidia));
        Assert.Throws<InvalidDataException>(() => DriverPackages.Analyse(dir, GpuVendor.Amd));
    }

    [Fact]
    public void Amd_package_manifest_and_tasks_are_edited()
    {
        using var env = new TestEnv();
        var dir = Path.Combine(env.DataDir, "amd");
        Directory.CreateDirectory(Path.Combine(dir, "Config"));
        Directory.CreateDirectory(Path.Combine(dir, "Bin64"));
        File.WriteAllText(Path.Combine(dir, "Setup.exe"), "");
        const string manifest = """
            { "Packages": { "Package": [
              { "Info": { "productName": "AMD Display Driver", "url": "Packages\\Drivers\\Display" } },
              { "Info": { "productName": "AMD Software", "url": "Packages\\Apps\\CN" } },
              { "Info": { "productName": "AMD Bug Report Tool", "url": "Packages\\Apps\\BugReport" } },
              { "Info": { "productName": "AMD Privacy View", "url": "Packages\\Apps\\PV" } },
              { "Info": { "productName": "Something New", "url": "Packages\\Apps\\New" } }
            ] } }
            """;
        File.WriteAllText(Path.Combine(dir, "Config", "InstallManifest.json"), manifest);
        File.WriteAllText(Path.Combine(dir, "Bin64", "cccmanifest_64.json"), manifest);
        File.WriteAllText(Path.Combine(dir, "Config", "StartDVR.xml"), """
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Author>Advanced Micro Devices</Author><URI>\AMD\StartDVR</URI></RegistrationInfo>
              <Settings><Enabled>true</Enabled></Settings>
            </Task>
            """);

        var pkg = DriverPackages.Analyse(dir, GpuVendor.Amd);
        Assert.Contains(pkg.Components, c => c.Id == "amd.driver" && c.Essential);
        Assert.Contains(pkg.Components, c => c.Id == "amd.software" && c.Essential);
        Assert.Contains(pkg.Components, c => c.Id == "amd.bugreport");
        Assert.Contains(pkg.Components, c => c.Id == "amd.task.relive" && c.Kind == ComponentKind.Task);
        Assert.Contains(pkg.Components, c => c.Id == "amd.pkg:Something New" && !c.Known);

        DriverPackages.Strip(pkg, new HashSet<string> { "amd.bugreport", "amd.privacyview", "amd.task.relive", "amd.software" }, driverOnly: false);
        foreach (var m in new[] { Path.Combine(dir, "Config", "InstallManifest.json"), Path.Combine(dir, "Bin64", "cccmanifest_64.json") })
        {
            var names = DriverPackages.ManifestPackages(File.ReadAllText(m));
            Assert.Equal(["AMD Display Driver", "AMD Software", "Something New"], names); // AMD Software is essential unless "driver only"
            Assert.True(File.Exists(m + ".amethyst-original"));
        }
        Assert.Contains("<Enabled>false</Enabled>", File.ReadAllText(Path.Combine(dir, "Config", "StartDVR.xml")));

        // Driver only leaves out AMD Software and unknown packages, keeps the display driver.
        pkg = DriverPackages.Analyse(dir, GpuVendor.Amd);
        DriverPackages.Strip(pkg, new HashSet<string>(), driverOnly: true);
        Assert.Equal(["AMD Display Driver"], DriverPackages.ManifestPackages(File.ReadAllText(Path.Combine(dir, "Config", "InstallManifest.json"))));
    }

    [Fact]
    public void Amd_driver_only_is_refused_when_the_display_driver_isnt_recognised()
    {
        using var env = new TestEnv();
        var dir = Path.Combine(env.DataDir, "amd2");
        Directory.CreateDirectory(Path.Combine(dir, "Config"));
        File.WriteAllText(Path.Combine(dir, "Setup.exe"), "");
        File.WriteAllText(Path.Combine(dir, "Config", "InstallManifest.json"), """{ "Packages": { "Package": [ { "Info": { "productName": "Renamed Thing" } } ] } }""");
        var pkg = DriverPackages.Analyse(dir, GpuVendor.Amd);
        Assert.Throws<InvalidDataException>(() => DriverPackages.Strip(pkg, new HashSet<string>(), driverOnly: true));
        Assert.Equal(["Renamed Thing"], DriverPackages.ManifestPackages(File.ReadAllText(Path.Combine(dir, "Config", "InstallManifest.json"))));
    }

    [Fact]
    public void Self_extracting_package_is_unpacked()
    {
        // Needs 7-Zip to build the test archive (installed on GitHub's Windows runners); skipped without it.
        var sevenZip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");
        if (!File.Exists(sevenZip)) return;
        using var env = new TestEnv();
        var src = Path.Combine(env.DataDir, "src");
        Directory.CreateDirectory(Path.Combine(src, "Display.Driver"));
        File.WriteAllText(Path.Combine(src, "Display.Driver", "nv.inf"), "driver");
        File.WriteAllText(Path.Combine(src, "setup.exe"), "setup");
        var archive = Path.Combine(env.DataDir, "pkg.7z");
        var p = Process.Start(new ProcessStartInfo(sevenZip, $"a -t7z -ms=on \"{archive}\" .") { WorkingDirectory = src, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        var sfx = Path.Combine(env.DataDir, "driver.exe");
        var stub = new byte[70_000];
        new Random(2).NextBytes(stub);
        File.WriteAllBytes(sfx, [.. stub, .. File.ReadAllBytes(archive)]);

        var folder = DriverPackages.Extract(sfx, GpuVendor.Nvidia, "621.47");
        Assert.StartsWith(Path.GetFullPath(DriverPackages.PackagesFolder), folder);
        Assert.Equal("driver", File.ReadAllText(Path.Combine(folder, "Display.Driver", "nv.inf")));
        Assert.Equal("setup", File.ReadAllText(Path.Combine(folder, "setup.exe")));

        var plain = Path.Combine(env.DataDir, "plain.exe");
        File.WriteAllBytes(plain, stub);
        Assert.Throws<NotSupportedException>(() => DriverPackages.Extract(plain, GpuVendor.Nvidia, "1"));
    }

    // ---------- Records and safety ----------

    [Fact]
    public void Runs_are_saved_and_loaded_and_bad_ids_are_refused()
    {
        using var env = new TestEnv();
        var run = new GpuDebloatRun { RunId = "20260101-000000-abc123", Started = DateTime.Now, Vendor = GpuVendor.Amd, Title = "t" };
        run.Changes.Add(new GpuChange { ComponentId = "amd.task.relive", Name = "x", Method = RemovalMethod.DisableTask, Target = @"\AMD\StartDVR", Success = true, PreviousTaskEnabled = true });
        run.Changes.Add(new GpuChange { ComponentId = "amd.bugreport", Name = "y", Method = RemovalMethod.Uninstall, Success = true });
        GpuDebloater.Save(run);
        var back = GpuDebloater.Load(run.RunId)!;
        Assert.Equal(2, back.Changes.Count);
        Assert.True(back.Changes[0].CanRestore);
        Assert.False(back.Changes[1].CanRestore); // uninstall: never offered as undo
        Assert.Single(GpuDebloater.Runs());
        Assert.Null(GpuDebloater.Load(@"..\..\settings"));
    }

    [Fact]
    public void Only_one_gpu_operation_runs_at_a_time()
    {
        Assert.False(GpuDebloater.IsBusy());
        using (GpuDebloater.Acquire())
        {
            Assert.True(GpuDebloater.IsBusy());
            Assert.Throws<InvalidOperationException>(() => GpuDebloater.Acquire());
        }
        Assert.False(GpuDebloater.IsBusy());
    }

    [Fact]
    public async Task Debloat_with_unknown_ids_changes_nothing()
    {
        // Scans this machine read-only, then is asked for ids that can't exist: nothing is attempted.
        using var env = new TestEnv();
        var run = await GpuDebloater.ApplyAsync(GpuVendor.Nvidia, ["nv.does-not-exist"], "test", new Registry.RegistryAccess(null));
        var c = Assert.Single(run.Changes);
        Assert.True(c.Success);
        Assert.Contains("nothing to do", c.Message);
        Assert.Equal(RemovalMethod.None, c.Method);
    }

    [Fact]
    public async Task Scan_is_read_only_and_completes()
    {
        var result = await GpuScanner.ScanAsync();
        Assert.NotNull(result);
        foreach (var i in result.Installations)
            Assert.All(i.Components.Where(c => c.Category == ComponentCategory.Essential), c => Assert.False(c.Selectable));
        Console.WriteLine($"Scan: {result.Adapters.Count} adapter(s), {result.Installations.Count} installation(s), problems: {string.Join("; ", result.Problems)}");
    }
}
