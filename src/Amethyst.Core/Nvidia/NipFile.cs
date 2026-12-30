using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Amethyst.Core.Nvidia;

public enum NipValueType { Dword, String, Binary, AnsiString, Qword }

public sealed class NipSetting
{
    public string Name { get; set; } = "";
    public uint Id { get; set; }
    public string Value { get; set; } = "0";
    public NipValueType Type { get; set; } = NipValueType.Dword;

    public string DisplayValue => Type switch
    {
        NipValueType.Dword when uint.TryParse(Value, out var v) => $"{v} (0x{v:X8})",
        NipValueType.Qword when ulong.TryParse(Value, out var q) => $"{q} (0x{q:X16})",
        _ => Value,
    };
}

public sealed class NipProfile
{
    public string Name { get; set; } = "";
    public List<string> Executables { get; set; } = [];
    public List<NipSetting> Settings { get; set; } = [];

    /// <summary>
    /// Profile Inspector's ExecutableFindFiles: an executable only matches when this file is in the same folder
    /// (NVAPI's fileInFolder). Lets generic names like cod.exe match one game only. Keyed by executable, case-insensitive.
    /// </summary>
    public Dictionary<string, string> FindFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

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
        // Decode the text ourselves and parse from a string, so the XML declaration's encoding is ignored.
        // Profile Inspector writes encoding="utf-16" even when the file is saved as UTF-8, which XmlReader rejects.
        using (var reader = XmlReader.Create(new StringReader(DecodeText(bytes)), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            doc = XDocument.Load(reader);
        if (doc.Root == null) throw new InvalidDataException("The file has no XML root element.");

        var profiles = new List<NipProfile>();
        foreach (var p in doc.Root.Descendants().Where(e => e.Name.LocalName == "Profile"))
        {
            var profile = new NipProfile { Name = Child(p, "ProfileName")?.Value.Trim() ?? "" };
            if (profile.Name.Length == 0) throw new InvalidDataException("A profile in the file has no ProfileName.");
            var exes = Child(p, "Executeables") ?? Child(p, "Executables");
            if (exes != null) profile.Executables = exes.Elements().Select(e => e.Value.Trim()).Where(v => v.Length > 0).ToList();
            var findFiles = Child(p, "ExecutableFindFiles");
            if (findFiles != null)
                foreach (var f in findFiles.Elements().Where(e => e.Name.LocalName == "ExecutableFindFile"))
                {
                    var exe = f.Attribute("Executable")?.Value.Trim();
                    var file = f.Attribute("FindFile")?.Value.Trim();
                    if (!string.IsNullOrEmpty(exe) && !string.IsNullOrEmpty(file)) profile.FindFiles[exe] = file;
                }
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
                        Value = type == NipValueType.Binary ? BinaryFromFile(Child(s, "SettingValue")?.Value ?? "", profile.Name) : Child(s, "SettingValue")?.Value ?? "",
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
                    new XElement("SettingValue", s.Type == NipValueType.Binary ? BinaryToFile(s.Value) : s.Value),
                    new XElement("ValueType", s.Type.ToString())))),
                new XElement("ExecutableFindFiles", p.FindFiles.Select(f => new XElement("ExecutableFindFile",
                    new XAttribute("Executable", f.Key), new XAttribute("FindFile", f.Value)))))));
        var settings = new XmlWriterSettings { Encoding = new UnicodeEncoding(false, true), Indent = true };
        using var writer = XmlWriter.Create(path, settings);
        new XDocument(new XDeclaration("1.0", "utf-16", null), root).Save(writer);
    }

    /// <summary>
    /// Profile Inspector writes binary values as base64. Amethyst keeps them as "0x…" (as it also wrote them to files up to 0.8.0, so
    /// those are still understood).
    /// </summary>
    private static string BinaryFromFile(string text, string profile)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return text;
        try { return "0x" + Convert.ToHexString(Convert.FromBase64String(text)); }
        catch (FormatException) { throw new InvalidDataException($"A binary value in '{profile}' can't be read."); }
    }

    private static string BinaryToFile(string value) =>
        Convert.ToBase64String(Registry.RegistryAccess.ParseHex(value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value));

    /// <summary>Picks the encoding from the byte-order mark, else guesses UTF-16 from zero bytes, else UTF-8.</summary>
    internal static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[1] == 0 && bytes[0] != 0) return Encoding.Unicode.GetString(bytes);
        if (bytes.Length >= 2 && bytes[0] == 0 && bytes[1] != 0) return Encoding.BigEndianUnicode.GetString(bytes);
        return Encoding.UTF8.GetString(bytes);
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
        // A file can list a profile twice. The later one is applied last, so it is the one that counts.
        static Dictionary<string, NipProfile> ByName(IEnumerable<NipProfile> list) => list.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        var a = ByName(before);
        var b = ByName(after);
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
