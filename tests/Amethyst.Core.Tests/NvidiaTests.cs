using Amethyst.Core.Nvidia;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Tests;

public class NvidiaTests
{
    private const string Sample = """
        <?xml version="1.0" encoding="utf-16"?>
        <ArrayOfProfile xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
          <Profile>
            <ProfileName>Base Profile</ProfileName>
            <Executeables />
            <Settings>
              <ProfileSetting>
                <SettingNameInfo>Power management mode</SettingNameInfo>
                <SettingID>274197361</SettingID>
                <SettingValue>1</SettingValue>
                <ValueType>Dword</ValueType>
              </ProfileSetting>
            </Settings>
          </Profile>
          <Profile>
            <ProfileName>My Game</ProfileName>
            <Executeables><string>game.exe</string><string>game-dx12.exe</string></Executeables>
            <Settings>
              <ProfileSetting>
                <SettingNameInfo> </SettingNameInfo>
                <SettingID>0x00A879CF</SettingID>
                <SettingValue>138504007</SettingValue>
                <ValueType>Dword</ValueType>
              </ProfileSetting>
            </Settings>
          </Profile>
        </ArrayOfProfile>
        """;

    private static byte[] Utf16(string s) => System.Text.Encoding.Unicode.GetPreamble().Concat(System.Text.Encoding.Unicode.GetBytes(s)).ToArray();

    [Fact]
    public void Parses_profile_inspector_files()
    {
        var profiles = NipFile.Parse(Utf16(Sample));
        Assert.Equal(2, profiles.Count);
        Assert.True(profiles[0].IsBaseProfile);
        Assert.Equal(274197361u, profiles[0].Settings[0].Id);
        Assert.Equal(["game.exe", "game-dx12.exe"], profiles[1].Executables);
        Assert.Equal(0x00A879CFu, profiles[1].Settings[0].Id);
    }

    [Fact]
    public void Round_trips_through_save()
    {
        var path = Path.GetTempFileName();
        try
        {
            NipFile.Save(path, NipFile.Parse(Utf16(Sample)));
            var again = NipFile.Load(path);
            Assert.Empty(NipDiff.Compare(NipFile.Parse(Utf16(Sample)), again));
            Assert.Contains("<ArrayOfProfile", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Diff_reports_changes()
    {
        var a = NipFile.Parse(Utf16(Sample));
        var b = NipFile.Parse(Utf16(Sample));
        b[0].Settings[0].Value = "0";
        b[1].Executables.Add("new.exe");
        b.Add(new NipProfile { Name = "Extra" });
        var diff = NipDiff.Compare(a, b);
        Assert.Contains(diff, d => d.Kind == DiffKind.Changed && d.What == "Power management mode" && d.After!.StartsWith("0"));
        Assert.Contains(diff, d => d.Kind == DiffKind.Added && d.After == "new.exe");
        Assert.Contains(diff, d => d.Kind == DiffKind.Added && d.What == "Profile");
    }

    [Fact]
    public void Rejects_non_nip_files()
    {
        Assert.Throws<InvalidDataException>(() => NipFile.Parse("<root><nothing/></root>"u8.ToArray()));
        Assert.ThrowsAny<Exception>(() => NipFile.Parse("not xml"u8.ToArray()));
    }

    [Fact]
    public void Setting_buffers_round_trip()
    {
        foreach (var s in new[]
                 {
                     new NipSetting { Id = 1, Type = NipValueType.Dword, Value = "4294967295" },
                     new NipSetting { Id = 2, Type = NipValueType.String, Value = "hello" },
                     new NipSetting { Id = 3, Type = NipValueType.Binary, Value = "0x0102FF" },
                 })
        {
            var (type, value) = NvidiaApplier.Read(NvidiaApplier.Build(s));
            Assert.Equal(s.Type, type);
            Assert.Equal(s.Value.ToUpperInvariant(), value!.ToUpperInvariant());
        }
    }

    [Theory]
    [InlineData("32.0.15.6094", "560.94")]
    [InlineData("31.0.15.5222", "552.22")]
    [InlineData("32.0.16.1714", "617.14")]
    public void Converts_windows_driver_versions(string windows, string nvidia) =>
        Assert.Equal(nvidia, SystemInfoService.NvidiaVersionFromWindows(windows));

    [Fact]
    public void Bundled_collection_is_valid_and_complete()
    {
        var manifest = NvidiaLibrary.BundledManifest();
        Assert.False(string.IsNullOrWhiteSpace(manifest.Version), "collection.json needs a version");
        foreach (var entry in manifest.Profiles)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Title), $"{entry.File}: title is required");
            var bytes = NvidiaLibrary.ReadResourceBytes("nvidia/" + entry.File);
            Assert.True(bytes != null, $"{entry.File} is listed in collection.json but missing from profiles/nvidia");
            Assert.NotEmpty(NipFile.Parse(bytes!));
        }
        // Every .nip in the folder must be listed, so nothing ships by accident or goes missing from the app.
        var listed = manifest.Profiles.Select(p => "nvidia/" + p.File.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shipped = typeof(NvidiaLibrary).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("nvidia/") && n.EndsWith(".nip", StringComparison.OrdinalIgnoreCase));
        Assert.All(shipped, n => Assert.True(listed.Contains(n), $"{n} is in profiles/nvidia but not listed in collection.json"));
    }
}
