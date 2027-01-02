using System.Globalization;
using Amethyst.Core.Infrastructure;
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

    /// <summary>True when <see cref="UserSid"/> is someone other than the account this process runs as.</summary>
    private readonly bool _otherUser;

    public RegistryAccess(string? userSid = null)
    {
        UserSid = userSid;
        _otherUser = userSid != null && !string.Equals(userSid, Admin.CurrentUserSid, StringComparison.OrdinalIgnoreCase);
    }

    private RegistryKey? OpenBase(RegistryLocation loc, out string subKey) => OpenBase(loc, out subKey, out _);

    /// <param name="prefixParts">How many leading parts of <paramref name="subKey"/> were added by redirection.</param>
    private RegistryKey OpenBase(RegistryLocation loc, out string subKey, out int prefixParts)
    {
        subKey = loc.SubKey;
        prefixParts = 0;
        static string Join(string a, string b) => b.Length > 0 ? a + "\\" + b : a;
        if (loc.Hive == RegistryHive.CurrentUser && UserSid != null)
        {
            subKey = Join(UserSid, loc.SubKey);
            prefixParts = 1;
            return RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
        }
        if (loc.Hive == RegistryHive.ClassesRoot && _otherUser)
        {
            // HKCR is the user's classes laid over the machine's. When the admin worker runs as a different account
            // (a standard user who typed an administrator's password), its own HKCR would show the administrator's
            // classes, so build the signed-in user's view instead: their key where they have one, otherwise the
            // machine's, which is also where Windows puts a new HKCR key.
            var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
            var userSub = Join(UserSid + "_Classes", loc.SubKey);
            using (var own = users.OpenSubKey(userSub))
            {
                if (own != null)
                {
                    subKey = userSub;
                    prefixParts = 1;
                    return users;
                }
            }
            users.Dispose();
            subKey = Join(@"SOFTWARE\Classes", loc.SubKey);
            prefixParts = 2;
            return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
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

    /// <summary>The names of a key's subkeys; empty when the key doesn't exist.</summary>
    public IReadOnlyList<string> SubKeyNames(string path)
    {
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using var key = root!.OpenSubKey(sub);
        return key?.GetSubKeyNames() ?? [];
    }

    private static readonly object Missing = new();

    public RegistrySnapshot Read(string path, string name)
    {
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using var key = root!.OpenSubKey(sub);
        var snap = new RegistrySnapshot { Path = path, Name = name };
        if (key == null) return snap;
        var value = key.GetValue(name, Missing, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (ReferenceEquals(value, Missing)) value = null; // not there, or of a type .NET has no form for; the next line tells
        RegistryValueKind kind;
        // Not by listing the names: in a key with hundreds of values that takes milliseconds per read.
        try { kind = key.GetValueKind(name); }
        catch (IOException) { return snap; }
        snap.Existed = true;
        snap.Kind = KindToText(kind);
        snap.Data = Encode(kind, value);
        return snap;
    }

    /// <summary>A value of a type that can't be written back isn't changed in the first place.</summary>
    private static RegistrySnapshot Restorable(RegistrySnapshot s) => s.Kind != "unknown" ? s
        : throw new NotSupportedException($"{s.Path}\\{s.Name} has a type Amethyst can't back up, so it was left alone.");

    /// <summary>
    /// What is there now, with everything needed to put it back after a write: also which keys the write would create.
    /// Changes nothing.
    /// </summary>
    public RegistrySnapshot Capture(string path, string name)
    {
        var before = Restorable(Read(path, name));
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub, out var prefixParts);
        before.CreatedKey = FindTopmostMissing(root, sub, loc, prefixParts);
        return before;
    }

    /// <summary>Writes a value, returning a snapshot of what was there before.</summary>
    public RegistrySnapshot Write(string path, string name, string kind, string data)
    {
        ReadOnlySession.Guard("write to the registry");
        var before = Capture(path, name);
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using var key = root!.CreateSubKey(sub, writable: true)
            ?? throw new InvalidOperationException($"Could not open or create {path}");
        var regKind = TextToKind(kind);
        key.SetValue(name, Decode(regKind, data), regKind);
        return before;
    }

    /// <summary>Deletes a value if present, returning a snapshot of what was there before.</summary>
    public RegistrySnapshot Delete(string path, string name)
    {
        ReadOnlySession.Guard("write to the registry");
        var before = Restorable(Read(path, name));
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
        ReadOnlySession.Guard("write to the registry");
        if (snap.Existed)
        {
            Write(snap.Path, snap.Name, snap.Kind!, snap.Data ?? "");
            return;
        }
        Delete(snap.Path, snap.Name);
        if (snap.CreatedKey != null) PruneEmpty(snap.Path, snap.CreatedKey);
    }

    /// <summary>Deletes a key and everything under it, but only if no value is left anywhere in it.</summary>
    public bool DeleteKeyIfEmpty(string path)
    {
        ReadOnlySession.Guard("write to the registry");
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using (var key = root!.OpenSubKey(sub))
        {
            if (key == null || HasValues(key)) return false;
        }
        root.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
        return true;
    }

    /// <summary>Whether the key, or any key under it, holds a value. One that holds none has no effect on anything.</summary>
    public bool HasValues(string path)
    {
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using var key = root!.OpenSubKey(sub);
        return key != null && HasValues(key);
    }

    private static bool HasValues(RegistryKey key)
    {
        if (key.ValueCount > 0) return true;
        foreach (var child in key.GetSubKeyNames())
        {
            using var sub = key.OpenSubKey(child);
            if (sub != null && HasValues(sub)) return true;
        }
        return false;
    }

    public bool DeleteKeyTree(string path)
    {
        ReadOnlySession.Guard("write to the registry");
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
        ReadOnlySession.Guard("write to the registry");
        var loc = RegistryLocation.Parse(path);
        using var root = OpenBase(loc, out var sub);
        using var _ = root!.CreateSubKey(sub, writable: true);
    }

    private static string? FindTopmostMissing(RegistryKey root, string sub, RegistryLocation loc, int prefixLen)
    {
        var parts = sub.Split('\\', StringSplitOptions.RemoveEmptyEntries);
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
