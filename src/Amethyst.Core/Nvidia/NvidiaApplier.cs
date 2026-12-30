using System.Globalization;
using System.Text;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Nvidia;

public sealed class NvidiaSettingBackup
{
    public uint Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>False when the profile used the driver default; rollback then removes our value.</summary>
    public bool HadUserValue { get; set; }
    public NipValueType Type { get; set; }
    public string? Value { get; set; }
}

public sealed class NvidiaProfileBackup
{
    public string Name { get; set; } = "";
    public bool CreatedByUs { get; set; }
    public List<string> AppsAdded { get; set; } = [];
    public List<NvidiaSettingBackup> Settings { get; set; } = [];
}

public sealed class NvidiaBackup
{
    public string Id { get; set; } = "";
    public DateTime Created { get; set; }
    public string Source { get; set; } = "";
    public bool RolledBack { get; set; }
    public List<NvidiaProfileBackup> Profiles { get; set; } = [];
}

/// <summary>
/// Applies .nip profiles to the driver through NVAPI (needs administrator rights). Before writing, the
/// current value of every touched setting is saved so the change can be rolled back. After saving, each
/// setting is read back in a fresh session; anything that does not match is reported as a failure.
/// Settings in the file are merged into the profile: settings not listed are left untouched.
/// </summary>
public static class NvidiaApplier
{
    public static List<TweakResult> Apply(string nipPath, IReadOnlyCollection<string> profileNames, string sourceLabel, out string? backupId)
    {
        backupId = null;
        var results = new List<TweakResult>();
        if (!Nvapi.IsAvailable(out var reason)) return [new("nvidia", "NVIDIA driver", false, reason)];
        var all = NipFile.Load(nipPath);
        var selected = profileNames.Count == 0 ? all : all.Where(p => profileNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (selected.Count == 0) return [new("nvidia", "NVIDIA profile", false, "None of the selected profiles are in the file.")];

        void Store(NvidiaBackup b) => Json.Save(Path.Combine(AppPaths.NvidiaBackups, b.Id + ".json"), b);
        var saved = false;
        var backup = new NvidiaBackup { Id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6], Created = DateTime.Now, Source = sourceLabel };
        var session = Nvapi.CreateSession();
        try
        {
            Nvapi.LoadSettings(session);
            foreach (var profile in selected)
            {
                var pb = new NvidiaProfileBackup { Name = profile.Name };
                var problems = new List<string>();
                try
                {
                    var handle = OpenProfile(session, profile, create: true, out var created);
                    pb.CreatedByUs = created;
                    foreach (var exe in profile.Executables)
                    {
                        var owner = Nvapi.FindProfileOfApplication(session, exe);
                        if (owner == handle) continue;
                        if (owner != IntPtr.Zero)
                        {
                            problems.Add($"{exe} already belongs to another profile ('{Nvapi.GetProfileInfo(session, owner).Name}') and was not moved");
                            continue;
                        }
                        Nvapi.CreateApplication(session, handle, exe, profile.FindFiles.GetValueOrDefault(exe));
                        pb.AppsAdded.Add(exe);
                    }
                    foreach (var setting in profile.Settings)
                    {
                        if (setting.Type == NipValueType.AnsiString)
                        {
                            problems.Add($"{Label(setting)}: ANSI string settings are not supported");
                            continue;
                        }
                        // A setting listed twice is backed up once: a second capture would read our own new value.
                        if (!pb.Settings.Any(b => b.Id == setting.Id)) pb.Settings.Add(Capture(session, handle, setting));
                        try { Nvapi.SetSetting(session, handle, Build(setting)); }
                        catch (NvapiException ex) { problems.Add($"{Label(setting)}: {ex.Message}"); }
                    }
                }
                catch (Exception ex)
                {
                    problems.Add(ex.Message);
                }
                backup.Profiles.Add(pb);
                results.Add(new("nvidia:" + profile.Name, profile.Name, problems.Count == 0, problems.Count == 0 ? "" : string.Join("; ", problems)));
            }
            // Until SaveSettings, everything above exists in this session only. The original values are written to disk
            // first, so the driver never holds a change without a way back.
            Store(backup);
            saved = true;
            Nvapi.SaveSettings(session);
        }
        catch (Exception ex)
        {
            Log.Error("NVIDIA apply failed", ex);
            results.Add(new("nvidia", "NVIDIA driver", false, saved ? ex.Message : "Nothing was changed: " + ex.Message));
        }
        finally
        {
            Nvapi.DestroySession(session);
        }

        if (!saved)
        {
            OperationHistory.Add("NVIDIA", $"Applied {string.Join(", ", selected.Select(p => p.Name))} from {sourceLabel}", OperationOutcome.Failed, results[^1].Message);
            return [results[^1]];
        }
        backupId = backup.Id;

        // Verify in a fresh session that what the driver stored matches the file.
        var verified = Verify(selected);
        for (var i = 0; i < results.Count; i++)
        {
            var r = results[i];
            if (!r.TweakId.StartsWith("nvidia:", StringComparison.Ordinal)) continue;
            var name = r.TweakId["nvidia:".Length..];
            var mismatch = verified.GetValueOrDefault(name) ?? [];
            var ok = r.Success && mismatch.Count == 0;
            var count = selected.First(p => p.Name == name).Settings.Count;
            var message = ok
                ? $"{count} setting(s) applied and verified"
                : string.Join("; ", new[] { r.Message }.Concat(mismatch.Select(m => "Not stored: " + m)).Where(x => x.Length > 0));
            results[i] = r with { Success = ok, Message = message };
        }
        OperationHistory.Add("NVIDIA", $"Applied {string.Join(", ", selected.Select(p => p.Name))} from {sourceLabel}",
            results.All(r => r.Success) ? OperationOutcome.Success : results.Any(r => r.Success) ? OperationOutcome.Partial : OperationOutcome.Failed);
        return results;
    }

    private static Dictionary<string, List<string>> Verify(List<NipProfile> profiles)
    {
        var map = new Dictionary<string, List<string>>();
        var session = Nvapi.CreateSession();
        try
        {
            Nvapi.LoadSettings(session);
            foreach (var profile in profiles)
            {
                var list = map[profile.Name] = [];
                var handle = OpenProfile(session, profile, create: false, out _);
                if (handle == IntPtr.Zero) { list.Add("profile does not exist"); continue; }
                foreach (var s in profile.Settings.Where(s => s.Type != NipValueType.AnsiString))
                {
                    var raw = Nvapi.GetSetting(session, handle, s.Id);
                    var (type, value) = raw == null ? (s.Type, (string?)null) : Read(raw);
                    if (value == null || !SameValue(s, type, value)) list.Add(Label(s));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("NVIDIA verify failed", ex);
            foreach (var p in profiles) (map.TryGetValue(p.Name, out var l) ? l : map[p.Name] = []).Add("could not read back: " + ex.Message);
        }
        finally
        {
            Nvapi.DestroySession(session);
        }
        return map;
    }

    public static List<TweakResult> Rollback(string backupId)
    {
        var path = Path.Combine(AppPaths.NvidiaBackups, backupId + ".json");
        var backup = Json.LoadStored<NvidiaBackup>(path);
        if (backup == null) return [new("nvidia", "NVIDIA rollback", false, "Backup not found.")];
        if (backup.RolledBack) return [new("nvidia", "NVIDIA rollback", false, "This backup was already rolled back.")];
        if (!Nvapi.IsAvailable(out var reason)) return [new("nvidia", "NVIDIA driver", false, reason)];
        var results = new List<TweakResult>();
        var session = Nvapi.CreateSession();
        try
        {
            Nvapi.LoadSettings(session);
            foreach (var pb in backup.Profiles)
            {
                try
                {
                    var handle = OpenProfile(session, new NipProfile { Name = pb.Name }, create: false, out _);
                    if (handle == IntPtr.Zero) { results.Add(new("nvidia:" + pb.Name, pb.Name, true, "Profile no longer exists")); continue; }
                    if (pb.CreatedByUs)
                    {
                        Nvapi.DeleteProfile(session, handle);
                        results.Add(new("nvidia:" + pb.Name, pb.Name, true, "Removed the profile Amethyst created"));
                        continue;
                    }
                    // Newest first, so with an older backup that captured a setting twice the true original wins.
                    foreach (var s in Enumerable.Reverse(pb.Settings))
                    {
                        if (s.HadUserValue && s.Value != null)
                            Nvapi.SetSetting(session, handle, Build(new NipSetting { Id = s.Id, Type = s.Type, Value = s.Value }));
                        else
                            Nvapi.DeleteProfileSetting(session, handle, s.Id);
                    }
                    foreach (var exe in pb.AppsAdded) Nvapi.DeleteApplication(session, handle, exe);
                    results.Add(new("nvidia:" + pb.Name, pb.Name, true, $"Restored {pb.Settings.Count} setting(s)"));
                }
                catch (Exception ex)
                {
                    results.Add(new("nvidia:" + pb.Name, pb.Name, false, ex.Message));
                }
            }
            Nvapi.SaveSettings(session);
        }
        catch (Exception ex)
        {
            results.Add(new("nvidia", "NVIDIA rollback", false, ex.Message));
        }
        finally
        {
            Nvapi.DestroySession(session);
        }
        // Read the driver again: a rollback only counts when the old values are actually back.
        var notRestored = VerifyRollback(backup);
        for (var i = 0; i < results.Count; i++)
        {
            var r = results[i];
            if (!r.Success || !r.TweakId.StartsWith("nvidia:", StringComparison.Ordinal)) continue;
            if (notRestored.GetValueOrDefault(r.TweakId["nvidia:".Length..]) is { Count: > 0 } off)
                results[i] = r with { Success = false, Message = "Not restored: " + string.Join(", ", off) };
        }
        if (results.All(r => r.Success)) { backup.RolledBack = true; Json.Save(path, backup); }
        OperationHistory.Add("NVIDIA", $"Rolled back {backup.Source}", results.All(r => r.Success) ? OperationOutcome.Success : OperationOutcome.Partial);
        return results;
    }

    /// <summary>Per profile, what isn't back the way the backup recorded it (read in a fresh session).</summary>
    private static Dictionary<string, List<string>> VerifyRollback(NvidiaBackup backup)
    {
        var map = new Dictionary<string, List<string>>();
        var session = IntPtr.Zero;
        try
        {
            session = Nvapi.CreateSession();
            Nvapi.LoadSettings(session);
            foreach (var pb in backup.Profiles)
            {
                var list = map[pb.Name] = [];
                var handle = OpenProfile(session, new NipProfile { Name = pb.Name }, create: false, out _);
                if (pb.CreatedByUs)
                {
                    if (handle != IntPtr.Zero && !pb.Name.Equals("Base Profile", StringComparison.OrdinalIgnoreCase)) list.Add("the profile Amethyst created is still there");
                    continue;
                }
                if (handle == IntPtr.Zero) continue; // reported by the rollback itself
                foreach (var s in pb.Settings.GroupBy(x => x.Id).Select(g => g.First()))
                {
                    var raw = Nvapi.GetSetting(session, handle, s.Id);
                    var userValue = raw != null
                                    && BitConverter.ToUInt32(raw, Nvapi.OffLocation) == (uint)Nvapi.SettingLocation.CurrentProfile
                                    && BitConverter.ToUInt32(raw, Nvapi.OffIsCurrentPredefined) == 0;
                    var label = string.IsNullOrWhiteSpace(s.Name) ? $"0x{s.Id:X8}" : s.Name;
                    if (s.HadUserValue && s.Value != null)
                    {
                        var (type, value) = userValue ? Read(raw!) : (s.Type, (string?)null);
                        if (value == null || !SameValue(new NipSetting { Id = s.Id, Type = s.Type, Value = s.Value }, type, value)) list.Add(label);
                    }
                    else if (userValue) list.Add(label);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("NVIDIA rollback verify failed", ex);
            foreach (var pb in backup.Profiles) (map.TryGetValue(pb.Name, out var l) ? l : map[pb.Name] = []).Add("could not read back: " + ex.Message);
        }
        finally
        {
            if (session != IntPtr.Zero) Nvapi.DestroySession(session);
        }
        return map;
    }

    public static List<NvidiaBackup> ListBackups() =>
        Directory.EnumerateFiles(AppPaths.NvidiaBackups, "*.json")
            .Select(Json.Load<NvidiaBackup>).Where(b => b != null).Cast<NvidiaBackup>()
            .OrderByDescending(b => b.Created).ToList();

    /// <summary>Reads profiles from the driver and returns them as .nip profiles (user-set values only).</summary>
    public static List<NipProfile> ReadFromDriver(IEnumerable<string> names)
    {
        if (!Nvapi.IsAvailable(out var reason)) throw new InvalidOperationException(reason);
        var list = new List<NipProfile>();
        var session = Nvapi.CreateSession();
        try
        {
            Nvapi.LoadSettings(session);
            foreach (var name in names)
            {
                var handle = OpenProfile(session, new NipProfile { Name = name }, create: false, out _);
                if (handle == IntPtr.Zero) continue;
                var profile = new NipProfile { Name = name };
                foreach (var raw in Nvapi.EnumSettings(session, handle))
                {
                    var location = BitConverter.ToUInt32(raw, Nvapi.OffLocation);
                    var predefined = BitConverter.ToUInt32(raw, Nvapi.OffIsCurrentPredefined) != 0;
                    if (location != (uint)Nvapi.SettingLocation.CurrentProfile || predefined) continue;
                    var (type, value) = Read(raw);
                    if (value == null) continue;
                    profile.Settings.Add(new NipSetting { Id = BitConverter.ToUInt32(raw, Nvapi.OffId), Name = Nvapi.ReadUnicode(raw, Nvapi.OffName), Type = type, Value = value });
                }
                list.Add(profile);
            }
        }
        finally
        {
            Nvapi.DestroySession(session);
        }
        return list;
    }

    private static IntPtr OpenProfile(IntPtr session, NipProfile profile, bool create, out bool created)
    {
        created = false;
        if (profile.IsBaseProfile) return Nvapi.GetBaseProfile(session);
        var handle = Nvapi.FindProfileByName(session, profile.Name);
        if (handle != IntPtr.Zero || !create) return handle;
        created = true;
        return Nvapi.CreateProfile(session, profile.Name);
    }

    private static NvidiaSettingBackup Capture(IntPtr session, IntPtr profile, NipSetting setting)
    {
        var b = new NvidiaSettingBackup { Id = setting.Id, Name = setting.Name, Type = setting.Type };
        var raw = Nvapi.GetSetting(session, profile, setting.Id);
        if (raw == null) return b;
        var location = BitConverter.ToUInt32(raw, Nvapi.OffLocation);
        var predefined = BitConverter.ToUInt32(raw, Nvapi.OffIsCurrentPredefined) != 0;
        if (location == (uint)Nvapi.SettingLocation.CurrentProfile && !predefined)
        {
            var (type, value) = Read(raw);
            b.HadUserValue = value != null;
            b.Type = type;
            b.Value = value;
        }
        return b;
    }

    internal static byte[] Build(NipSetting s)
    {
        var buf = Nvapi.NewSetting();
        BitConverter.GetBytes(s.Id).CopyTo(buf, Nvapi.OffId);
        switch (s.Type)
        {
            case NipValueType.Dword:
                BitConverter.GetBytes((uint)Nvapi.SettingType.Dword).CopyTo(buf, Nvapi.OffType);
                BitConverter.GetBytes(Registry.RegistryAccess.ParseUInt32(s.Value)).CopyTo(buf, Nvapi.OffCurrent);
                break;
            case NipValueType.Qword:
                BitConverter.GetBytes((uint)Nvapi.SettingType.Qword).CopyTo(buf, Nvapi.OffType);
                BitConverter.GetBytes(ParseUInt64(s.Value)).CopyTo(buf, Nvapi.OffCurrent);
                break;
            case NipValueType.String:
                BitConverter.GetBytes((uint)Nvapi.SettingType.WString).CopyTo(buf, Nvapi.OffType);
                Nvapi.WriteUnicode(buf, Nvapi.OffCurrent, s.Value);
                break;
            case NipValueType.Binary:
                var data = Registry.RegistryAccess.ParseHex(s.Value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s.Value[2..] : s.Value);
                if (data.Length > Nvapi.BinaryMax) throw new InvalidDataException("Binary value is too large.");
                BitConverter.GetBytes((uint)Nvapi.SettingType.Binary).CopyTo(buf, Nvapi.OffType);
                BitConverter.GetBytes((uint)data.Length).CopyTo(buf, Nvapi.OffCurrent);
                data.CopyTo(buf, Nvapi.OffCurrent + 4);
                break;
            default:
                throw new NotSupportedException($"{s.Type} settings are not supported.");
        }
        return buf;
    }

    internal static (NipValueType Type, string? Value) Read(byte[] raw)
    {
        var type = (Nvapi.SettingType)BitConverter.ToUInt32(raw, Nvapi.OffType);
        return type switch
        {
            Nvapi.SettingType.Dword => (NipValueType.Dword, BitConverter.ToUInt32(raw, Nvapi.OffCurrent).ToString(CultureInfo.InvariantCulture)),
            Nvapi.SettingType.Qword => (NipValueType.Qword, BitConverter.ToUInt64(raw, Nvapi.OffCurrent).ToString(CultureInfo.InvariantCulture)),
            Nvapi.SettingType.WString => (NipValueType.String, Nvapi.ReadUnicode(raw, Nvapi.OffCurrent)),
            Nvapi.SettingType.String => (NipValueType.AnsiString, Encoding.ASCII.GetString(raw, Nvapi.OffCurrent, Array.IndexOf(raw, (byte)0, Nvapi.OffCurrent) - Nvapi.OffCurrent)),
            Nvapi.SettingType.Binary => (NipValueType.Binary, "0x" + Convert.ToHexString(raw, Nvapi.OffCurrent + 4, (int)Math.Min(BitConverter.ToUInt32(raw, Nvapi.OffCurrent), Nvapi.BinaryMax))),
            _ => (NipValueType.Dword, null),
        };
    }

    private static ulong ParseUInt64(string text)
    {
        text = text.Trim();
        return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : ulong.Parse(text, CultureInfo.InvariantCulture);
    }

    private static bool SameValue(NipSetting expected, NipValueType actualType, string actual) => expected.Type switch
    {
        NipValueType.Qword => actualType == NipValueType.Qword && ParseUInt64(expected.Value) == ParseUInt64(actual),
        NipValueType.Dword => actualType == NipValueType.Dword && Registry.RegistryAccess.ParseUInt32(expected.Value) == Registry.RegistryAccess.ParseUInt32(actual),
        NipValueType.Binary => Registry.RegistryAccess.ParseHex(expected.Value.Replace("0x", "", StringComparison.OrdinalIgnoreCase)).AsSpan()
            .SequenceEqual(Registry.RegistryAccess.ParseHex(actual.Replace("0x", "", StringComparison.OrdinalIgnoreCase))),
        _ => expected.Value == actual,
    };

    private static string Label(NipSetting s) => string.IsNullOrWhiteSpace(s.Name) ? $"0x{s.Id:X8}" : s.Name;
}
