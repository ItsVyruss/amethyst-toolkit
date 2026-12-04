using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Amethyst.Core.Nvidia;

public enum NipValueType { Dword, String, Binary, AnsiString }

public sealed class NipSetting
{
    public string Name { get; set; } = "";
    public uint Id { get; set; }
    public string Value { get; set; } = "0";
    public NipValueType Type { get; set; } = NipValueType.Dword;

    public string DisplayValue => Type == NipValueType.Dword && uint.TryParse(Value, out var v) ? $"{v} (0x{v:X8})" : Value;
}

public sealed class NipProfile
{
    public string Name { get; set; } = "";
    public List<string> Executables { get; set; } = [];
    public List<NipSetting> Settings { get; set; } = [];

    public bool IsBaseProfile => string.Equals(Name, "Base Profile", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Reads and writes NVIDIA Profile Inspector .nip files (XML; root ArrayOfProfile, one Profile per driver
/// profile). Unknown elements are ignored so newer files still import.
/// </summary>
public static class NipFile
{
    public static List<NipProfile> Load(string path) => Parse(File.ReadAllBytes(path));

    public static List<NipProfile> Parse(byte[] bytes)
    {
        XDocument doc;
        using (var ms = new MemoryStream(bytes))
        using (var reader = XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            doc = XDocument.Load(reader);
        if (doc.Root == null) throw new InvalidDataException("The file has no XML root element.");

        var profiles = new List<NipProfile>();
        foreach (var p in doc.Root.Descendants().Where(e => e.Name.LocalName == "Profile"))
        {
            var profile = new NipProfile { Name = Child(p, "ProfileName")?.Value.Trim() ?? "" };
            if (profile.Name.Length == 0) throw new InvalidDataException("A profile in the file has no ProfileName.");
            var exes = Child(p, "Executeables") ?? Child(p, "Executables");
            if (exes != null) profile.Executables = exes.Elements().Select(e => e.Value.Trim()).Where(v => v.Length > 0).ToList();
            var settings = Child(p, "Settings");
            if (settings != null)
            {
                foreach (var s in settings.Elements().Where(e => e.Name.LocalName == "ProfileSetting"))
                {
                    var idText = Child(s, "SettingID")?.Value.Trim() ?? throw new InvalidDataException($"A setting in '{profile.Name}' has no SettingID.");
                    var typeText = Child(s, "ValueType")?.Value.Trim() ?? "Dword";
                    if (!Enum.TryParse<NipValueType>(typeText, true, out var type))
                        throw new InvalidDataException($"Unknown ValueType '{typeText}' in '{profile.Name}'.");
                    profile.Settings.Add(new NipSetting
                    {
                        Name = Child(s, "SettingNameInfo")?.Value ?? "",
                        Id = ParseUInt(idText),
                        Value = Child(s, "SettingValue")?.Value ?? "",
                        Type = type,
                    });
                }
            }
            profiles.Add(profile);
        }
        if (profiles.Count == 0) throw new InvalidDataException("No profiles were found. Is this an NVIDIA Profile Inspector .nip file?");
        return profiles;
    }

    /// <summary>Writes UTF-16 XML in the same shape NVIDIA Profile Inspector exports.</summary>
    public static void Save(string path, IEnumerable<NipProfile> profiles)
    {
        var root = new XElement("ArrayOfProfile",
            new XAttribute(XNamespace.Xmlns + "xsi", "http://www.w3.org/2001/XMLSchema-instance"),
            new XAttribute(XNamespace.Xmlns + "xsd", "http://www.w3.org/2001/XMLSchema"),
            profiles.Select(p => new XElement("Profile",
                new XElement("ProfileName", p.Name),
                new XElement("Executeables", p.Executables.Select(e => new XElement("string", e))),
                new XElement("Settings", p.Settings.Select(s => new XElement("ProfileSetting",
                    new XElement("SettingNameInfo", s.Name),
                    new XElement("SettingID", s.Id.ToString(CultureInfo.InvariantCulture)),
                    new XElement("SettingValue", s.Value),
                    new XElement("ValueType", s.Type.ToString())))))));
        var settings = new XmlWriterSettings { Encoding = new UnicodeEncoding(false, true), Indent = true };
        using var writer = XmlWriter.Create(path, settings);
        new XDocument(new XDeclaration("1.0", "utf-16", null), root).Save(writer);
    }

    private static XElement? Child(XElement e, string name) => e.Elements().FirstOrDefault(x => x.Name.LocalName == name);

    private static uint ParseUInt(string s) =>
        s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.Parse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : uint.Parse(s, CultureInfo.InvariantCulture);
}

public enum DiffKind { Added, Removed, Changed }

public sealed record NipDifference(string Profile, DiffKind Kind, string What, string? Before, string? After);

public static class NipDiff
{
    /// <summary>Lists differences between two sets of profiles: profiles, executables and setting values.</summary>
    public static List<NipDifference> Compare(IEnumerable<NipProfile> before, IEnumerable<NipProfile> after)
    {
        var diffs = new List<NipDifference>();
        var a = before.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var b = after.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var name in a.Keys.Except(b.Keys, StringComparer.OrdinalIgnoreCase)) diffs.Add(new(name, DiffKind.Removed, "Profile", name, null));
        foreach (var name in b.Keys.Except(a.Keys, StringComparer.OrdinalIgnoreCase)) diffs.Add(new(name, DiffKind.Added, "Profile", null, name));
        foreach (var name in a.Keys.Intersect(b.Keys, StringComparer.OrdinalIgnoreCase))
        {
            var pa = a[name]; var pb = b[name];
            foreach (var exe in pa.Executables.Except(pb.Executables, StringComparer.OrdinalIgnoreCase)) diffs.Add(new(name, DiffKind.Removed, "Executable", exe, null));
            foreach (var exe in pb.Executables.Except(pa.Executables, StringComparer.OrdinalIgnoreCase)) diffs.Add(new(name, DiffKind.Added, "Executable", null, exe));
            var sa = pa.Settings.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.Last());
            var sb = pb.Settings.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.Last());
            foreach (var id in sa.Keys.Union(sb.Keys))
            {
                sa.TryGetValue(id, out var x); sb.TryGetValue(id, out var y);
                var label = Label(x ?? y!);
                if (x == null) diffs.Add(new(name, DiffKind.Added, label, null, y!.DisplayValue));
                else if (y == null) diffs.Add(new(name, DiffKind.Removed, label, x.DisplayValue, null));
                else if (x.Value != y.Value || x.Type != y.Type) diffs.Add(new(name, DiffKind.Changed, label, x.DisplayValue, y.DisplayValue));
            }
        }
        return diffs;
    }

    private static string Label(NipSetting s) => string.IsNullOrWhiteSpace(s.Name) ? $"Setting 0x{s.Id:X8}" : s.Name;
}
