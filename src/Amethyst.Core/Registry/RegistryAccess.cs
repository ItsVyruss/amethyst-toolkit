using System.Globalization;
using Microsoft.Win32;

namespace Amethyst.Core.Registry;

/// <summary>A registry value's state, serialisable for backups. Data is text: numbers in decimal,
/// multi-strings joined with \0, binary as hex.</summary>
public sealed class RegistrySnapshot
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Existed { get; set; }
    public string? Kind { get; set; }
    public string? Data { get; set; }
    /// <summary>Topmost key that did not exist before we wrote, so undo can remove keys we created.</summary>
    public string? CreatedKey { get; set; }
}

public sealed record RegistryLocation(RegistryHive Hive, string SubKey)
{
    public bool IsMachine => Hive == RegistryHive.LocalMachine;

    public static RegistryLocation Parse(string path)
    {
        var trimmed = path.Trim().TrimEnd('\\');
        var slash = trimmed.IndexOf('\\');
        var root = (slash < 0 ? trimmed : trimmed[..slash]).ToUpperInvariant();
        var sub = slash < 0 ? "" : trimmed[(slash + 1)..];
        var hive = root switch
        {
            "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKCR" or "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
            "HKU" or "HKEY_USERS" => RegistryHive.Users,
            _ => throw new FormatException($"Unknown registry root in '{path}'"),
        };
        return new RegistryLocation(hive, sub);
    }

    public override string ToString() => $"{Short(Hive)}\\{SubKey}";

    public static string Short(RegistryHive hive) => hive switch
    {
        RegistryHive.CurrentUser => "HKCU",
        RegistryHive.LocalMachine => "HKLM",
        RegistryHive.ClassesRoot => "HKCR",
        RegistryHive.Users => "HKU",
        _ => hive.ToString(),
    };
}

/// <summary>
/// All registry reads and writes go through here. When <see cref="UserSid"/> is set (the elevated worker),
/// HKCU paths are redirected to HKEY_USERS\{sid} so an elevated process still edits the signed-in user's
/// settings rather than the administrator account's.
/// </summary>
public sealed class RegistryAccess
{
    public string? UserSid { get; }

    public RegistryAccess(string? userSid = null) => UserSid = userSid;

    private RegistryKey? OpenBase(RegistryLocation loc, out string subKey)
    {
        subKey = loc.SubKey;
        if (loc.Hive == RegistryHive.CurrentUser && UserSid != null)
        {
            subKey = UserSid + (loc.SubKey.Length > 0 ? "\\" + loc.SubKey : "");
            return RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
        }
        return RegistryKey.OpenBaseKey(loc.Hive, RegistryView.Registry64);
    }

    public bool KeyExists(string path)
    {
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using var key = root!.OpenSubKey(sub);
        return key != null;
    }

    public RegistrySnapshot Read(string path, string name)
    {
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using var key = root!.OpenSubKey(sub);
        var snap = new RegistrySnapshot { Path = path, Name = name };
        if (key == null || !key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return snap;
        var kind = key.GetValueKind(name);
        var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        snap.Existed = true;
        snap.Kind = KindToText(kind);
        snap.Data = Encode(kind, value);
        return snap;
    }

    /// <summary>Writes a value, returning a snapshot of what was there before.</summary>
    public RegistrySnapshot Write(string path, string name, string kind, string data)
    {
        var before = Read(path, name);
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        before.CreatedKey = FindTopmostMissing(root!, sub, loc, path);
        using var key = root!.CreateSubKey(sub, writable: true)
            ?? throw new InvalidOperationException($"Could not open or create {path}");
        var regKind = TextToKind(kind);
        key.SetValue(name, Decode(regKind, data), regKind);
        return before;
    }

    /// <summary>Deletes a value if present, returning a snapshot of what was there before.</summary>
    public RegistrySnapshot Delete(string path, string name)
    {
        var before = Read(path, name);
        if (!before.Existed) return before;
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using var key = root!.OpenSubKey(sub, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
        return before;
    }

    /// <summary>Puts a value back exactly as captured, removing keys we created if they are now empty.</summary>
    public void Restore(RegistrySnapshot snap)
    {
        if (snap.Existed)
        {
            Write(snap.Path, snap.Name, snap.Kind!, snap.Data ?? "");
            return;
        }
        Delete(snap.Path, snap.Name);
        if (snap.CreatedKey != null) PruneEmpty(snap.Path, snap.CreatedKey);
    }

    public bool DeleteKeyTree(string path)
    {
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using var existing = root!.OpenSubKey(sub);
        if (existing == null) return false;
        root.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
        return true;
    }

    /// <summary>Exports a key with all values and subkeys (for playbook registryKey backups).</summary>
    public List<RegistrySnapshot> ExportTree(string path)
    {
        var result = new List<RegistrySnapshot>();
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using var key = root!.OpenSubKey(sub);
        if (key != null) Collect(key, path, result);
        return result;
    }

    private void Collect(RegistryKey key, string path, List<RegistrySnapshot> into)
    {
        foreach (var name in key.GetValueNames())
        {
            var kind = key.GetValueKind(name);
            into.Add(new RegistrySnapshot
            {
                Path = path, Name = name, Existed = true, Kind = KindToText(kind),
                Data = Encode(kind, key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)),
            });
        }
        if (key.ValueCount == 0 && key.SubKeyCount == 0)
            into.Add(new RegistrySnapshot { Path = path, Name = "", Existed = false, Kind = "key" });
        foreach (var child in key.GetSubKeyNames())
        {
            using var sub = key.OpenSubKey(child);
            if (sub != null) Collect(sub, path + "\\" + child, into);
        }
    }

    public void CreateKey(string path)
    {
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using var _ = root!.CreateSubKey(sub, writable: true);
    }

    private string? FindTopmostMissing(RegistryKey root, string sub, RegistryLocation loc, string originalPath)
    {
        var parts = sub.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var prefixLen = UserSid != null && loc.Hive == RegistryHive.CurrentUser ? 1 : 0;
        for (var i = prefixLen + 1; i <= parts.Length; i++)
        {
            var partial = string.Join('\\', parts.Take(i));
            using var k = root.OpenSubKey(partial);
            if (k == null)
            {
                var userParts = parts.Skip(prefixLen).Take(i - prefixLen);
                return RegistryLocation.Short(loc.Hive) + "\\" + string.Join('\\', userParts);
            }
        }
        return null;
    }

    private void PruneEmpty(string leafPath, string stopAt)
    {
        var current = leafPath.TrimEnd('\\');
        while (current.Length >= stopAt.Length)
        {
            var loc = RegistryLocation.Parse(current);
            using var root = OpenBase(loc, out var sub);
            using (var key = root!.OpenSubKey(sub))
            {
                if (key == null) { /* already gone */ }
                else if (key.ValueCount > 0 || key.SubKeyCount > 0) return;
            }
            root.DeleteSubKey(sub, throwOnMissingSubKey: false);
            if (string.Equals(current, stopAt, StringComparison.OrdinalIgnoreCase)) return;
            var cut = current.LastIndexOf('\\');
            if (cut < 0) return;
            current = current[..cut];
        }
    }

    public static string KindToText(RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.DWord => "dword",
        RegistryValueKind.QWord => "qword",
        RegistryValueKind.String => "string",
        RegistryValueKind.ExpandString => "expandString",
        RegistryValueKind.MultiString => "multiString",
        RegistryValueKind.Binary => "binary",
        RegistryValueKind.None => "none",
        _ => "unknown",
    };

    public static RegistryValueKind TextToKind(string kind) => kind.Trim().ToLowerInvariant() switch
    {
        "dword" or "reg_dword" => RegistryValueKind.DWord,
        "qword" or "reg_qword" => RegistryValueKind.QWord,
        "string" or "sz" or "reg_sz" => RegistryValueKind.String,
        "expandstring" or "reg_expand_sz" => RegistryValueKind.ExpandString,
        "multistring" or "reg_multi_sz" => RegistryValueKind.MultiString,
        "binary" or "reg_binary" => RegistryValueKind.Binary,
        "none" or "reg_none" => RegistryValueKind.None,
        _ => throw new FormatException($"Unknown registry value type '{kind}'"),
    };

    public static string Encode(RegistryValueKind kind, object? value) => kind switch
    {
        RegistryValueKind.DWord => unchecked((uint)(int)value!).ToString(CultureInfo.InvariantCulture),
        RegistryValueKind.QWord => unchecked((ulong)(long)value!).ToString(CultureInfo.InvariantCulture),
        RegistryValueKind.MultiString => string.Join('\0', (string[])value!),
        RegistryValueKind.Binary or RegistryValueKind.None => Convert.ToHexString(value as byte[] ?? []),
        _ => value?.ToString() ?? "",
    };

    public static object Decode(RegistryValueKind kind, string data) => kind switch
    {
        RegistryValueKind.DWord => unchecked((int)ParseUInt32(data)),
        RegistryValueKind.QWord => unchecked((long)ParseUInt64(data)),
        RegistryValueKind.MultiString => data.Length == 0 ? Array.Empty<string>() : data.Split('\0'),
        RegistryValueKind.Binary or RegistryValueKind.None => ParseHex(data),
        _ => data,
    };

    public static uint ParseUInt32(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return Convert.ToUInt32(s[2..], 16);
        if (s.StartsWith('-')) return unchecked((uint)int.Parse(s, CultureInfo.InvariantCulture));
        return uint.Parse(s, CultureInfo.InvariantCulture);
    }

    public static ulong ParseUInt64(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return Convert.ToUInt64(s[2..], 16);
        if (s.StartsWith('-')) return unchecked((ulong)long.Parse(s, CultureInfo.InvariantCulture));
        return ulong.Parse(s, CultureInfo.InvariantCulture);
    }

    public static byte[] ParseHex(string s)
    {
        var clean = new string(s.Where(Uri.IsHexDigit).ToArray());
        return clean.Length == 0 ? [] : Convert.FromHexString(clean);
    }

    /// <summary>True when two encoded values mean the same thing (case-insensitive hex, numeric forms).</summary>
    public static bool SameData(string kind, string? a, string? b)
    {
        if (a == null || b == null) return a == b;
        var k = TextToKind(kind);
        return k switch
        {
            RegistryValueKind.DWord => ParseUInt32(a) == ParseUInt32(b),
            RegistryValueKind.QWord => ParseUInt64(a) == ParseUInt64(b),
            RegistryValueKind.Binary or RegistryValueKind.None => ParseHex(a).AsSpan().SequenceEqual(ParseHex(b)),
            _ => string.Equals(a, b, StringComparison.Ordinal),
        };
    }
}
