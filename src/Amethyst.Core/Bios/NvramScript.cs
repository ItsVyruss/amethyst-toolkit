using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Amethyst.Core.Bios;

public enum NvramKind
{
    /// <summary>A list of choices; the selected one is marked with "*".</summary>
    Options,
    /// <summary>A number written as Value =&lt;n&gt;.</summary>
    Number,
    /// <summary>Any other value (Value =FFFFFFFF, strings). Shown, never edited.</summary>
    Raw,
}

public sealed record NvramOption(string Code, string Label);

/// <summary>One "Setup Question" block of a SCEWIN script.</summary>
public sealed class NvramSetting
{
    public string Name { get; init; } = "";
    public string Help { get; init; } = "";
    public string Token { get; init; } = "";
    public string Offset { get; init; } = "";
    public string Width { get; init; } = "";
    public NvramKind Kind { get; init; }
    public List<NvramOption> Options { get; init; } = [];
    /// <summary>Index of the option marked "*", or -1 when none is marked.</summary>
    public int Selected { get; internal set; } = -1;
    /// <summary>For numbers, the digits between &lt; and &gt;; for raw values, the text as exported.</summary>
    public string Value { get; internal set; } = "";

    /// <summary>The board maker's default, as SCEWIN exports it: an option's code, or a number's digits. Null when it doesn't say.</summary>
    public string? Default { get; init; }

    /// <summary>Whether the current value is the board maker's default. Null when that isn't known.</summary>
    public bool? IsDefault => Default == null || Kind == NvramKind.Raw || (Kind == NvramKind.Options && Selected < 0) ? null
        : Kind == NvramKind.Options ? SameCode(CurrentCode!, Default) : TryNumber(Default, out var d) && TryNumber(Value, out var v) ? d == v : null;

    /// <summary>Token and offset together identify a setting within one BIOS build.</summary>
    public string Key => $"{Token}/{Offset}";

    public string CurrentLabel => Kind switch
    {
        NvramKind.Options => Selected >= 0 ? Options[Selected].Label : "(nothing selected)",
        _ => Value,
    };

    public string? CurrentCode => Kind == NvramKind.Options && Selected >= 0 ? Options[Selected].Code : null;

    /// <summary>Largest number the setting's width can hold (Width is in bytes, hex).</summary>
    public ulong MaxNumber
    {
        get
        {
            var bytes = int.TryParse(Width, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var w) ? w : 8;
            return bytes >= 8 ? ulong.MaxValue : (1UL << (8 * bytes)) - 1;
        }
    }

    public NvramOption? FindOption(string labelOrCode)
    {
        var wanted = labelOrCode.Trim();
        if (wanted.StartsWith('[') && wanted.EndsWith(']'))
        {
            var code = wanted[1..^1];
            return Options.FirstOrDefault(o => SameCode(o.Code, code));
        }
        // "0x3" in community configs means option code 03.
        if (wanted.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && wanted.Length > 2)
            return Options.FirstOrDefault(o => SameCode(o.Code, wanted[2..]));
        return Options.FirstOrDefault(o => o.Label.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            // "1kb" for "1 KB", "Enabled" for "Enable": only when exactly one option matches that way.
            ?? (Options.Where(o => Loose(o.Label) == Loose(wanted)).ToList() is [var only] ? only : null);
    }

    private static string Loose(string s)
    {
        var t = string.Concat(s.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
        return t switch { "enabled" => "enable", "disabled" => "disable", _ => t };
    }

    /// <summary>A whole number, decimal or "0x" hex.</summary>
    public static bool TryNumber(string text, out ulong n)
    {
        var t = text.Trim();
        return t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && t.Length > 2
            ? ulong.TryParse(t[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out n)
            : ulong.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out n);
    }

    public static bool SameCode(string a, string b) =>
        ulong.TryParse(a, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var x)
        && ulong.TryParse(b, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var y) && x == y;

    // Where the block lives in the script, so edits touch only these lines.
    internal List<int> OptionLines { get; } = [];
    internal int ValueLine { get; set; } = -1;
}

/// <summary>
/// An AMISCE/SCEWIN NVRAM script (nvram.txt), as written by "SCEWIN_64.exe /o /s nvram.txt". The file is kept
/// line for line; changing a setting only moves its "*" or rewrites its &lt;value&gt;, so everything else SCEWIN
/// wrote (comments, commented-out blocks, spacing) goes back exactly as it was.
/// </summary>
public sealed class NvramScript
{
    private readonly List<string> _lines;
    /// <summary>What each line ends with. SCEWIN mixes "\n" and "\r\n" in one file on some versions.</summary>
    private readonly List<string> _endings;

    public string? HiiCrc32 { get; }
    public string? UtilityVersion { get; }
    public IReadOnlyList<NvramSetting> Settings { get; }
    private readonly Dictionary<string, NvramSetting> _byKey;
    /// <summary>Every copy of a setting: some BIOSes list the same question (same token and offset) more than once.</summary>
    private readonly Dictionary<string, List<NvramSetting>> _copies;

    private static readonly Regex Field = new(@"^(?<name>[A-Za-z][A-Za-z0-9 ]*?)\s*=\s?(?<value>.*)$", RegexOptions.Compiled);
    private static readonly Regex OptionLine = new(@"^(?<lead>Options\s*=|\s+)(?<star>\*?)\[(?<code>[0-9A-Fa-f]+)\](?<label>.*?)(?<tail>\t//.*)?$", RegexOptions.Compiled);
    private static readonly Regex NumberValue = new(@"^(?<lead>Value\s*=\s*)<(?<v>[^>]*)>(?<tail>.*)$", RegexOptions.Compiled);
    private static readonly Regex NameNoise = new(@"\{\w+#\s*", RegexOptions.Compiled);

    private NvramScript(List<string> lines, List<string> endings)
    {
        _lines = lines;
        _endings = endings;
        var settings = new List<NvramSetting>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.StartsWith("HIICrc32", StringComparison.OrdinalIgnoreCase)) HiiCrc32 = line[(line.IndexOf('=') + 1)..].Trim();
            else if (line.StartsWith("// AMISCE Utility", StringComparison.OrdinalIgnoreCase) && line.IndexOf("Ver", StringComparison.OrdinalIgnoreCase) is var v and > 0)
                UtilityVersion = line[(v + 3)..].Trim().TrimStart('.').Trim();
            else if (line.StartsWith("Setup Question", StringComparison.Ordinal)) i = ReadBlock(i, settings) - 1;
        }
        Settings = settings;
        _byKey = new Dictionary<string, NvramSetting>(StringComparer.OrdinalIgnoreCase);
        _copies = new Dictionary<string, List<NvramSetting>>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in settings)
        {
            _byKey.TryAdd(s.Key, s);
            if (!_copies.TryGetValue(s.Key, out var list)) _copies[s.Key] = list = [];
            list.Add(s);
        }
    }

    public static NvramScript Parse(string text)
    {
        var raw = text.Split('\n');
        // The last piece has no line end of its own.
        var endings = raw.Select((l, i) => i == raw.Length - 1 ? "" : l.EndsWith('\r') ? "\r\n" : "\n").ToList();
        var lines = raw.Select((l, i) => i < raw.Length - 1 && l.EndsWith('\r') ? l[..^1] : l).ToList();
        var script = new NvramScript(lines, endings);
        if (script.Settings.Count == 0) throw new InvalidDataException("This is not a SCEWIN NVRAM script: it has no \"Setup Question\" entries.");
        return script;
    }

    public static NvramScript Load(string path) => Parse(File.ReadAllText(path, Encoding.Latin1));

    public void Save(string path) => File.WriteAllText(path, ToText(), Encoding.Latin1);

    public string ToText() => string.Concat(_lines.Select((l, i) => l + _endings[i]));

    public NvramScript Clone() => Parse(ToText());

    public NvramSetting? Find(string key) => _byKey.GetValueOrDefault(key);

    /// <summary>
    /// The copies of a setting a change applies to: every block with its key and name. They describe the same NVRAM
    /// bytes, so all of them must carry the new value: SCEWIN would otherwise also import an unchanged copy.
    /// </summary>
    private List<NvramSetting> CopiesOf(BiosChange change) =>
        _copies.GetValueOrDefault(change.Key)?.Where(s => s.Name.Equals(change.Name, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];

    /// <summary>Display name: SCEWIN keeps the setup screen's indentation and format codes such as "{a3#".</summary>
    public static string CleanName(string raw) => Regex.Replace(NameNoise.Replace(raw, ""), @"\s+", " ").Trim();

    private int ReadBlock(int start, List<NvramSetting> into)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var options = new List<NvramOption>();
        var optionLines = new List<int>();
        var selected = -1;
        var valueLine = -1;
        string? value = null;
        var kind = NvramKind.Raw;
        var i = start;
        for (; i < _lines.Count && _lines[i].Trim().Length > 0; i++)
        {
            var line = _lines[i];
            if (OptionLine.Match(line) is { Success: true } om && (optionLines.Count > 0 || line.StartsWith("Options", StringComparison.Ordinal)))
            {
                if (om.Groups["star"].Value == "*") selected = options.Count;
                options.Add(new NvramOption(om.Groups["code"].Value.ToUpperInvariant(), om.Groups["label"].Value.Trim()));
                optionLines.Add(i);
                kind = NvramKind.Options;
                continue;
            }
            if (line.StartsWith("Value", StringComparison.Ordinal))
            {
                valueLine = i;
                if (NumberValue.Match(line) is { Success: true } nm && long.TryParse(nm.Groups["v"].Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    kind = NvramKind.Number;
                    value = nm.Groups["v"].Value.Trim();
                }
                else value = line[(line.IndexOf('=') + 1)..].Split("\t//")[0].Trim();
                continue;
            }
            if (Field.Match(line) is { Success: true } fm)
                fields[fm.Groups["name"].Value.Trim()] = fm.Groups["value"].Value.Split("\t//")[0];
        }
        var setting = new NvramSetting
        {
            Name = CleanName(fields.GetValueOrDefault("Setup Question", "")),
            Help = fields.GetValueOrDefault("Help String", "").Trim(),
            Token = fields.GetValueOrDefault("Token", "").Trim(),
            Offset = fields.GetValueOrDefault("Offset", "").Trim(),
            Width = fields.GetValueOrDefault("Width", "").Trim(),
            Kind = kind,
            Options = options,
            Selected = selected,
            Value = value ?? "",
            Default = fields.TryGetValue("BIOS Default", out var def) && Regex.Match(def, @"^\s*[\[<]\s*([^\]>]+?)\s*[\]>]") is { Success: true } d ? d.Groups[1].Value : null,
        };
        setting.OptionLines.AddRange(optionLines);
        setting.ValueLine = valueLine;
        into.Add(setting);
        return i;
    }

    /// <summary>Selects an option by its code (as shown in brackets, e.g. "00").</summary>
    public void SetOption(NvramSetting s, string code)
    {
        if (s.Kind != NvramKind.Options) throw new InvalidOperationException($"{s.Name} is not a list of options.");
        var index = s.Options.FindIndex(o => NvramSetting.SameCode(o.Code, code));
        if (index < 0) throw new ArgumentException($"{s.Name} has no option [{code}].");
        for (var n = 0; n < s.OptionLines.Count; n++)
        {
            var li = s.OptionLines[n];
            var m = OptionLine.Match(_lines[li]);
            _lines[li] = m.Groups["lead"].Value + (n == index ? "*" : "") + "[" + m.Groups["code"].Value + "]" + m.Groups["label"].Value + m.Groups["tail"].Value;
        }
        s.Selected = index;
    }

    public void SetNumber(NvramSetting s, string value)
    {
        if (s.Kind != NvramKind.Number) throw new InvalidOperationException($"{s.Name} is not a number.");
        if (!ValidNumber(s, value, out var error)) throw new ArgumentException(error);
        var m = NumberValue.Match(_lines[s.ValueLine]);
        NvramSetting.TryNumber(value, out var parsed);
        var clean = parsed.ToString(CultureInfo.InvariantCulture);
        _lines[s.ValueLine] = m.Groups["lead"].Value + "<" + clean + ">" + m.Groups["tail"].Value;
        s.Value = clean;
    }

    public static bool ValidNumber(NvramSetting s, string value, out string error)
    {
        error = "";
        if (!NvramSetting.TryNumber(value, out var n))
        {
            error = $"{s.Name}: '{value}' is not a whole number.";
            return false;
        }
        if (n > s.MaxNumber)
        {
            error = $"{s.Name}: {n} is larger than this setting can hold ({s.MaxNumber}).";
            return false;
        }
        return true;
    }

    /// <summary>Applies a change (option code or number) to the matching setting. Returns false if it isn't there.</summary>
    public bool Apply(BiosChange change)
    {
        var copies = CopiesOf(change);
        var first = Find(change.Key);
        if (copies.Count == 0 || first == null || !copies.Contains(first)) return false;
        // Check every copy first, so a change is either made to all of them or to none.
        foreach (var s in copies)
        {
            var ok = s.Kind == NvramKind.Options && change.ToCode != null
                ? s.Options.Any(o => NvramSetting.SameCode(o.Code, change.ToCode))
                : s.Kind == NvramKind.Number && ValidNumber(s, change.To, out _);
            if (!ok) return false;
        }
        foreach (var s in copies)
        {
            if (s.Kind == NvramKind.Options) SetOption(s, change.ToCode!);
            else SetNumber(s, change.To);
        }
        return true;
    }

    /// <summary>True when the setting now holds the change's target value.</summary>
    public bool Holds(BiosChange change)
    {
        var copies = CopiesOf(change);
        // Every copy, or the first by key when the name no longer matches (reported as not written by the caller).
        if (copies.Count == 0) return Find(change.Key) is { } only && Holds(only, change);
        return copies.All(s => Holds(s, change));
    }

    private static bool Holds(NvramSetting s, BiosChange change)
    {
        return s.Kind == NvramKind.Options
            ? change.ToCode != null && s.CurrentCode != null && NvramSetting.SameCode(s.CurrentCode, change.ToCode)
            : s.Value == change.To
              // Compare numbers as numbers, so a read-back written as "016" still matches 16.
              || (s.Kind == NvramKind.Number && NvramSetting.TryNumber(s.Value, out var now) && NvramSetting.TryNumber(change.To, out var wanted) && now == wanted);
    }
}
