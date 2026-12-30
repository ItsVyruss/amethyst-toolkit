using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Checkup;

/// <summary>One write that would put a playbook entry right. Only kinds with a full backup are ever made.</summary>
/// <param name="Kind">"value", "delete", "service" or "task".</param>
public sealed record Repair(string Kind, string Path, string Name, string ValueKind, string Data);

/// <summary>A playbook entry and what was found on the PC.</summary>
public sealed record PlaybookCheck
{
    public required CheckItem Item { get; init; }
    /// <summary>The playbook action it belongs to. One action can carry many entries (a script that sets a list of them).</summary>
    public int Action { get; init; }
    public string File { get; init; } = "";
    /// <summary>The option that switches it on; empty for entries that always apply.</summary>
    public string Option { get; init; } = "";
    /// <summary>Whether the chosen options include it.</summary>
    public bool Selected { get; init; }
    /// <summary>A record says it was run: Amethyst's own, or the playbook's log. Says nothing about the state now.</summary>
    public bool Recorded { get; init; }
    /// <summary>A later entry sets the same thing differently, and that one decides.</summary>
    public string? ReplacedBy { get; init; }
    [JsonIgnore] public IReadOnlyList<Repair> Repairs { get; init; } = [];
    /// <summary>The registry values it covers, as <see cref="PlaybookVerifier.PlaceOf"/> writes them.</summary>
    [JsonIgnore] public IReadOnlyCollection<string> Places { get; init; } = [];
}

/// <summary>Which options were used the last time the playbook ran, and how that is known.</summary>
public sealed record PlaybookEvidence(DateTime? LastRun, IReadOnlySet<string> Options, string Origin)
{
    public static readonly PlaybookEvidence None = new(null, new HashSet<string>(), "");

    public static readonly string DefaultLogFolder = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "AmethystBackup");

    /// <summary>
    /// What the playbook wrote down itself. AME Wizard keeps no record Amethyst can read, but the playbook logs every script
    /// it runs, and each one belongs to an option. Options without a script of their own can't be told from it.
    /// </summary>
    public static PlaybookEvidence FromLog(string folder, ParsedPlaybook playbook, PlaybookCatalog catalog)
    {
        try
        {
            var log = Path.Combine(folder, "Amethyst-Apply.log");
            if (!File.Exists(log)) return None;
            var lines = File.ReadLines(log).ToList();
            // A run starts by naming its backup folder. The newest run that got as far as the services counts.
            var starts = lines.Select((l, i) => (l, i)).Where(x => x.l.Contains("[Backup] Backup directory:")).Select(x => x.i).Append(lines.Count).ToList();
            for (var r = starts.Count - 2; r >= 0; r--)
            {
                var run = lines[starts[r]..starts[r + 1]];
                var parts = run.Select(l => Regex.Match(l, @"^\uFEFF?(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d) \[\w+\s*\] \[([^\]]+)\]")).Where(m => m.Success).ToList();
                var components = parts.Select(m => m.Groups[2].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (parts.Count == 0 || !components.Contains("Services:Default")) continue;
                var started = DateTime.Parse(parts[0].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                var ended = DateTime.Parse(parts[^1].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                var options = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in playbook.Actions.Where(a => a.Options.Count > 0))
                {
                    var option = a.Options.FirstOrDefault(o => !o.StartsWith('!'));
                    if (option == null || ScriptCall.Parse(a.P("command")) is not { } call) continue;
                    if (call.Script == "Services.ps1" && components.Contains("Services:" + call["Group"])) options.Add(option);
                    if (call.Script == "Power.ps1" && components.Contains("Power:" + call["Mode"])) options.Add(option);
                    if (call.Script == "Network.ps1" && components.Contains("Network")) options.Add(option);
                    if (call.Script == "Install.ps1" && components.Contains("Software:" + call["Name"])) options.Add(option);
                }
                var history = Path.Combine(folder, "Tweaks", "history.csv");
                if (File.Exists(history))
                    foreach (var l in File.ReadLines(history))
                    {
                        var m = Regex.Match(l, "^\"([^\"]+)\",\"[^\"]*\",\"[^\"]*\",\"Apply\",\"([^\"]+)\"");
                        if (m.Success && DateTime.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var at) && at >= started && at <= ended.AddMinutes(30)
                            && catalog.Find(m.Groups[2].Value) is { Option: not ("control" or "core" or "retired" or "") } t) options.Add(t.Option);
                    }
                return new(ended, options, "the playbook's own log");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { Log.Warn("Playbook log: " + ex.Message); }
        return None;
    }
}

public sealed class PlaybookVerification
{
    public string PlaybookId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTime Checked { get; init; } = DateTime.Now;
    /// <summary>In Amethyst's library, rather than read from the copy that came with the app.</summary>
    public bool Imported { get; init; }
    public DateTime? LastRun { get; init; }
    /// <summary>How it is known that it ran, e.g. "the playbook's own log". Empty when there is no record.</summary>
    public string RunOrigin { get; init; } = "";
    public List<string> Options { get; init; } = [];
    public string OptionsOrigin { get; init; } = "";
    public List<PlaybookCheck> Checks { get; init; } = [];
    /// <summary>Actions that only show a message.</summary>
    public int Messages { get; init; }
    public int Actions { get; init; }
    public List<string> Problems { get; init; } = [];

    [JsonIgnore] public IEnumerable<PlaybookCheck> Selected => Checks.Where(c => c.Selected && c.ReplacedBy == null);
    [JsonIgnore] public CheckScore Score => CheckScore.Of(Selected.Select(c => c.Item));
    /// <summary>Every selected entry that could be checked is in place, and nothing was left unread.</summary>
    [JsonIgnore] public bool FullyVerified => Selected.Any() && Selected.All(c => c.Item.Status is CheckStatus.Applied or CheckStatus.Unsupported || c.Item.OneTime);
}

/// <summary>
/// Compares a playbook with the PC, entry by entry. The playbook is the source of truth for what a setting should be; the PC
/// is the only source for what it is. That the playbook exists, was imported or has run proves nothing here.
/// </summary>
public sealed class PlaybookVerifier(ISystemReader pc, DefinitionCatalog? definitions = null)
{
    private readonly DefinitionCatalog _definitions = definitions ?? DefinitionCatalog.Default;

    /// <summary>What Amethyst itself last set, by place: decides whether a difference is a conflict between two of its own features.</summary>
    public IReadOnlyDictionary<string, (string Data, string By)> Claims { get; init; } = new Dictionary<string, (string, string)>();
    /// <summary>The playbook's record of how the PC was before its first run. Tests point it elsewhere.</summary>
    public string BackupFolder { get; init; } = PlaybookEvidence.DefaultLogFolder;

    private PlaybookCatalog _catalog = new();
    private ParsedPlaybook _playbook = new();
    private string _source = "";
    private Dictionary<string, Tweak> _tweakByPlace = [];
    private Dictionary<string, CatalogTweak> _catalogByPlace = [];

    public PlaybookVerification Verify(ParsedPlaybook playbook, string id, string title, string version, IReadOnlySet<string> options, IReadOnlySet<string> disabled, bool imported = true,
        PlaybookEvidence? evidence = null, IReadOnlySet<string>? recorded = null, string optionsOrigin = "", CancellationToken ct = default, Action<int, int>? progress = null)
    {
        _playbook = playbook;
        _catalog = PlaybookCatalog.Load(Path.Combine(playbook.Root, "Executables"));
        _source = $"{title} {version}";
        IndexPlaces();
        var list = new List<Entry>();
        var group = "";
        var messages = 0;
        for (var i = 0; i < playbook.Actions.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(i, playbook.Actions.Count);
            var a = playbook.Actions[i];
            if (a.Type is "status" or "writeStatus") { group = a.P("status") ?? ""; messages++; continue; }
            var selected = !disabled.Contains(a.Key) && PlaybookParser.Applies(a, new HashSet<string>(options, StringComparer.OrdinalIgnoreCase), pc.Build, out _);
            var wrongBuild = a.Builds.Count > 0 && !PlaybookParser.BuildMatches(a.Builds, pc.Build);
            foreach (var e in Entries(a, group))
            {
                e.Action = a;
                e.Selected = selected || (wrongBuild && a.Options.All(o => options.Contains(o)));
                if (wrongBuild) { e.Status = CheckStatus.Unsupported; e.Detail = $"Not for Windows build {pc.Build}"; e.Repairs.Clear(); }
                e.Recorded = recorded?.Contains(a.Key) == true || (evidence?.LastRun != null && selected);
                list.Add(e);
            }
        }
        progress?.Invoke(playbook.Actions.Count, playbook.Actions.Count);
        Replace(list);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        return new PlaybookVerification
        {
            PlaybookId = id, Title = title, Version = version, Imported = imported, LastRun = evidence?.LastRun, RunOrigin = evidence?.Origin ?? "", Options = [.. options.Order()], OptionsOrigin = optionsOrigin,
            Messages = messages, Actions = playbook.Actions.Count, Problems = [.. _catalog.Problems, .. playbook.Warnings],
            Checks = list.Select(e =>
            {
                var key = $"playbook:{e.Action!.Index}:{e.Sub}";
                // Two entries of one action can only share an id if the playbook repeats itself.
                if (seen.TryGetValue(key, out var n)) { seen[key] = n + 1; key += "#" + (n + 1); } else seen[key] = 1;
                return e.Finish(key, _source);
            }).ToList(),
        };
    }

    /// <summary>An entry while it is being worked out.</summary>
    private sealed class Entry
    {
        public string Sub = "", Title = "", Expected = "", Current = "", Detail = "", Why = "", Drawback = "", Restart = "", FixTarget = "", FixText = "";
        public string? ReplacedBy;
        public CheckArea Area;
        public CheckStatus Status;
        public FixKind Fix;
        public bool Passive, OneTime, Selected, Recorded, Deliberate;
        public PlaybookAction? Action;
        /// <summary>Place → wanted state, to find entries that overrule each other.</summary>
        public Dictionary<string, string> Places = new(StringComparer.OrdinalIgnoreCase);
        public List<Repair> Repairs = [];

        public PlaybookCheck Finish(string id, string source)
        {
            var problem = Status is CheckStatus.NotApplied or CheckStatus.Incorrect or CheckStatus.Conflicting;
            var fix = Fix;
            if (fix == FixKind.None && problem && Repairs.Count > 0) fix = FixKind.Playbook;
            if (fix == FixKind.Playbook && Repairs.Count == 0) fix = FixKind.None;
            if (fix == FixKind.None && problem) fix = FixKind.Manual;
            var text = !problem ? "" : FixText.Length > 0 ? FixText : fix switch
            {
                FixKind.Tweak or FixKind.Playbook => "Amethyst can set this now. The current value is saved first.",
                FixKind.Page => "Open the page that manages this.",
                _ => "Apply the playbook again to change this. Amethyst doesn't change it on its own because it couldn't be undone.",
            };
            return new PlaybookCheck
            {
                Action = Action!.Index, File = Path.GetFileName(Action.SourceFile), Option = string.Join(", ", Action.Options), Selected = Selected, Recorded = Recorded, ReplacedBy = ReplacedBy, Repairs = Repairs, Places = Places.Keys,
                Item = new CheckItem
                {
                    Id = id, Title = Title, Area = Area, Status = Status, Expected = Expected, Current = Current, Detail = Detail, Why = Why, Drawback = Drawback, Restart = Restart, Source = source,
                    Fix = problem ? fix : FixKind.None, FixTarget = FixTarget, FixText = text, Passive = Passive, OneTime = OneTime, Deliberate = Deliberate || Status == CheckStatus.Incorrect,
                },
            };
        }
    }

    // ---------- What an action does ----------

    private IEnumerable<Entry> Entries(PlaybookAction a, string group)
    {
        switch (a.Type.ToLowerInvariant())
        {
            case "registryvalue": case "registrykey": return [Registry(a, group)];
            case "service": return [DirectService(a)];
            case "scheduledtask" when a.P("path") is { Length: > 0 } path && a.P("operation")?.ToLowerInvariant() is { } op && (op is "disable" or "enable" or "delete"):
                return [TaskEntry(path, op == "enable", deleted: op == "delete", passive: false)];
            case "file": return [Removed(a.P("path") ?? "")];
            case "appx": return [App(a, group)];
            case "taskkill": return [Once(a, $"Close {a.P("name")}", "Closes a running program once. Nothing stays on the PC to read.")];
            case "powershell": return Script(a);
            case "run": case "cmd": return [Command(a)];
            default: return [new Entry { Title = a.Summary, Status = CheckStatus.Unverifiable, Detail = $"Amethyst has no way to check '{a.Type}' actions", Area = CheckArea.Performance }];
        }
    }

    private static Entry Once(PlaybookAction a, string title, string why) => new()
    {
        Sub = "step", Title = title, Status = CheckStatus.Unverifiable, OneTime = true, Detail = why, Area = CheckArea.Performance, Expected = "Ran once", Current = "Not recorded by Windows",
    };

    private Entry Registry(PlaybookAction a, string group)
    {
        var check = PlaybookExecutor.ExpectedState(a, "").FirstOrDefault();
        var path = check?.Path ?? "";
        var name = check?.Name ?? "";
        var e = new Entry { Area = AreaOf(path, name), Why = group.Length > 0 ? $"Part of \"{group}\"." : "" };
        if (check == null) { e.Title = a.Summary; e.Status = CheckStatus.Unverifiable; e.Detail = "The entry names no registry path"; return e; }
        if (check.Kind is "key" or "keyAbsent")
        {
            var gone = check.Kind == "keyAbsent";
            e.Title = (gone ? "Remove " : "Add ") + KeyLabel(path);
            e.Expected = gone ? "Key absent" : "Key present";
            e.Passive = gone;
            Try(e, () =>
            {
                var there = pc.KeyExists(path);
                e.Current = there ? "Key present" : "Key absent";
                e.Status = there != gone ? CheckStatus.Applied : CheckStatus.NotApplied;
                // Some uninstallers leave the bare key behind. With nothing in it, it registers nothing.
                if (gone && there && !pc.HasValues(path)) { e.Status = CheckStatus.Applied; e.Current = "Empty key"; e.Detail = "Only an empty key is left, which does nothing."; return; }
                e.Detail = e.Status == CheckStatus.Applied ? "" : gone ? "The key is still there, or something put it back." : "The key isn't there.";
            });
            return e;
        }
        var delete = check.Kind == "valueAbsent";
        var v = new CatalogValue(path, name, delete ? null : check.Data, check.ValueKind ?? "", delete, false, [], false);
        e.Passive = delete;
        e.Title = ValueLabel(path, name);
        if (delete) e.Title = "Leave " + e.Title + " at the Windows default";
        Describe(e, path, name, delete ? null : check.Data);
        Try(e, () => Judge(e, [Look(v)]));
        return e;
    }

    // ---------- Registry values ----------

    private sealed record Seen(CatalogValue Want, bool Done, bool Exists, string Current);

    private Seen Look(CatalogValue v)
    {
        var now = pc.Value(v.Key, v.Name);
        if (!now.Existed) return new(v, v.Delete || v.SameMissing, false, "Not set");
        var text = Show(now.Data, now.Kind);
        if (v.Same.Any(s => SameLoose(now, CatalogValue.Encode(s)))) return new(v, true, true, text);
        if (v.Delete) return new(v, false, true, text);
        var (has, wants) = (RegistryAccess.TextToKind(now.Kind!), RegistryAccess.TextToKind(v.Kind));
        // Text with %variables% stored as the kind that fills them in is what Windows itself uses, and does the same.
        var done = (has == wants || (has == Microsoft.Win32.RegistryValueKind.ExpandString && wants == Microsoft.Win32.RegistryValueKind.String)) && RegistryAccess.SameData(v.Kind, now.Data, v.Data);
        // The same text stored as another type isn't the same to every program that reads it: say which.
        if (!done && !v.Delete && text == Show(v.Data, v.Kind)) text += $" (stored as {now.Kind}, not {v.Kind})";
        return new(v, done, true, text);
    }

    private static bool SameLoose(RegistrySnapshot now, string wanted)
    {
        try { return RegistryAccess.SameData(now.Kind!, now.Data, wanted); }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException) { return false; }
    }

    private void Judge(Entry e, IReadOnlyList<Seen> seen)
    {
        foreach (var s in seen)
        {
            var place = Place(s.Want.Key, s.Want.Name);
            e.Places[place] = s.Want.Delete ? "(absent)" : s.Want.Data;
            if (!s.Done && Repairable(s.Want.Key, s.Want.Name))
                e.Repairs.Add(new(s.Want.Delete ? "delete" : "value", s.Want.Key, s.Want.Name, s.Want.Kind, s.Want.Data));
        }
        string Line(Seen s, string state) => seen.Count == 1 ? state : $"{Leaf(s.Want.Name)}: {state}";
        e.Expected = string.Join("\n", seen.Select(s => Line(s, s.Want.Delete ? "Not set" : Show(s.Want.Data, s.Want.Kind))));
        e.Current = string.Join("\n", seen.Select(s => Line(s, s.Current)));
        var off = seen.Where(s => !s.Done).ToList();
        if (off.Count == 0) { e.Status = CheckStatus.Applied; return; }
        // Only part of it repairable: fixing half an entry would leave it just as wrong.
        if (e.Repairs.Count < off.Count) e.Repairs.Clear();
        var claimed = off.Select(s => Claims.TryGetValue(Place(s.Want.Key, s.Want.Name), out var c) && SameLoose(pc.Value(s.Want.Key, s.Want.Name), c.Data) ? c.By : null).FirstOrDefault(x => x != null);
        if (claimed != null)
        {
            e.Status = CheckStatus.Conflicting;
            e.Detail = $"\"{claimed}\" in Amethyst sets this differently. Both can't be in place: keep the one you want.";
        }
        else if (off.All(s => !s.Exists) && off.Count == seen.Count) { e.Status = CheckStatus.NotApplied; e.Detail = seen.Count == 1 ? "The setting isn't there, so Windows uses its default." : "None of its settings are there."; }
        else if (off.Count == seen.Count) { e.Status = CheckStatus.Incorrect; e.Detail = seen.Count == 1 ? "It is set to something else." : $"None of its {seen.Count} settings match."; }
        else { e.Status = CheckStatus.Incorrect; e.Detail = $"{seen.Count - off.Count} of {seen.Count} settings match."; }
    }

    // ---------- Catalog tweaks ----------

    private Entry Catalog(CatalogTweak t)
    {
        var e = new Entry { Sub = t.Id, Title = t.Name, Why = t.Benefit, Drawback = t.Drawback, Restart = CheckText.Restart(t.Restart), Area = AreaOfCategory(t), Passive = t.Category == "Repair" };
        if (Unsupported(t) is { } why) { e.Status = CheckStatus.Unsupported; e.Detail = why; e.Expected = t.Description; return e; }
        Try(e, () =>
        {
            if (t.Incomplete) throw new UnreadableException("This version of Amethyst can't read all of this entry");
            var values = t.Values.ToList();
            if (t.ValuesCode != null) values.AddRange(Generated(t) ?? throw new UnreadableException("The entry works out its settings with code of its own, which Amethyst doesn't run"));
            var settings = t.Settings.ToList();
            if (t.SettingsCode != null) settings.AddRange(GeneratedSettings(t) ?? throw new UnreadableException("The entry works out its settings with code of its own, which Amethyst doesn't run"));
            if (values.Count > 0) Judge(e, values.Select(Look).ToList());
            if (settings.Count > 0) JudgeSettings(e, settings, values.Count > 0);
            if (values.Count + settings.Count > 0 && t.Test == null) return;
            if (values.Count + settings.Count == 0 && t.ValuesCode != null) { e.Status = CheckStatus.Applied; e.Expected = "No leftovers"; e.Current = "None found"; return; }
            if (t.Test == null) throw new UnreadableException("The entry has nothing to read");
            Tested(e, t);
        });
        return e;
    }

    private string? Unsupported(CatalogTweak t)
    {
        if (t.MinBuild > 0 && pc.Build < t.MinBuild) return $"Needs Windows build {t.MinBuild} or newer";
        if (t.MaxBuild > 0 && pc.Build > t.MaxBuild) return $"Only for Windows builds up to {t.MaxBuild}";
        if (t.DesktopOnly && pc.Hardware.Battery) return "Only for PCs without a battery";
        foreach (var c in t.When) if (pc.Hardware.Meets(c) == false) return HardwareProfile.Explain(c);
        foreach (var v in t.Values.Where(v => v.RequireKey))
            try { if (!pc.KeyExists(v.Key)) return "This Windows doesn't have " + KeyLabel(v.Key); } catch (UnreadableException) { }
        return null;
    }

    /// <summary>
    /// The few generated lists the playbook applies, rebuilt natively. Each is recognised by what its code names, so an entry
    /// that changes in a later playbook goes back to "Unable to verify" instead of being checked against an old idea of it.
    /// </summary>
    private List<CatalogValue>? Generated(CatalogTweak t)
    {
        var code = t.ValuesCode!;
        static CatalogValue Absent(string key, string name, params long[] same) => new(key, name, null, "dword", true, false, same.Cast<object?>().ToList(), false);
        if (t.Id == "fix-process-priorities" && code.Contains("PerfOptions") && code.Contains("CpuPriorityClass") && code.Contains("IoPriority"))
        {
            const string b = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
            return pc.SubKeys(b).Where(n => pc.KeyExists($@"{b}\{n}\PerfOptions")).SelectMany(n => new[] { Absent($@"{b}\{n}\PerfOptions", "CpuPriorityClass", 1, 2, 5), Absent($@"{b}\{n}\PerfOptions", "IoPriority", 0, 1, 2) }).ToList();
        }
        if (t.Id == "fix-tcp-registry" && code.Contains(@"Tcpip\Parameters\Interfaces"))
        {
            const string b = @"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
            return pc.SubKeys(b).SelectMany(n => new[] { "TcpAckFrequency", "TCPNoDelay", "TcpDelAckTicks", "TcpWindowSize" }.Where(code.Contains).Select(v => Absent($@"{b}\{n}", v))).ToList();
        }
        return null;
    }

    private List<CatalogSetting>? GeneratedSettings(CatalogTweak t)
    {
        if (t.Id == "task-office-telemetry" && t.SettingsCode!.Contains(@"\Microsoft\Office\") && t.SettingsCode.Contains("Telemetry"))
            return pc.TasksIn(@"\Microsoft\Office\").Where(p => p.Contains("Telemetry", StringComparison.OrdinalIgnoreCase)).Select(p => new CatalogSetting("task", p, "disabled")).ToList() is { Count: > 0 } l
                ? l : throw new MissingException("No Office telemetry tasks on this PC");
        return null;
    }

    private sealed class MissingException(string why) : Exception(why);

    /// <summary>Entries whose state the playbook reads with code. Known ones are read the same way here, without running it.</summary>
    private void Tested(Entry e, CatalogTweak t)
    {
        void Set(bool done, string expected, string current, string problem)
        {
            e.Expected = expected;
            e.Current = current;
            e.Status = done ? CheckStatus.Applied : CheckStatus.NotApplied;
            e.Detail = done ? "" : problem;
        }
        var code = t.Test!;
        switch (t.Id)
        {
            case "storage-trim" when code.Contains("DisableDeleteNotify"):
            {
                var v = pc.Value(@"HKLM\SYSTEM\CurrentControlSet\Control\FileSystem", "DisableDeleteNotification");
                var on = !v.Existed || v.Data == "0";
                e.Passive = true;
                Set(on, "On", on ? "On" : "Off", "Windows isn't telling SSDs which blocks are free, which slows them down over time.");
                if (!on) e.Repairs.Add(new("value", @"HKLM\SYSTEM\CurrentControlSet\Control\FileSystem", "DisableDeleteNotification", "dword", "0"));
                return;
            }
            case "game-windowed-optimizations" when code.Contains("SwapEffectUpgradeEnable=1"):
            {
                var v = pc.Value(@"HKCU\Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings");
                var on = v.Existed && Regex.IsMatch(v.Data ?? "", "(^|;)SwapEffectUpgradeEnable=1;");
                Set(on, "On", on ? "On" : "Off", "Windowed DirectX 10 and 11 games use the older presentation path.");
                if (!on)
                {
                    var parts = (v.Data ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.StartsWith("SwapEffectUpgradeEnable=", StringComparison.OrdinalIgnoreCase)).Append("SwapEffectUpgradeEnable=1");
                    e.Repairs.Add(new("value", @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings", "string", string.Join(';', parts) + ";"));
                }
                return;
            }
            case "adv-hibernate-off" when code.Contains("HibernateEnabled"):
            {
                var v = pc.Value(@"HKLM\SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled");
                if (!v.Existed) throw new UnreadableException("Windows doesn't record whether hibernation is on");
                Set(v.Data == "0", "Off", v.Data == "0" ? "Off" : "On", "Hibernation is on.");
                e.Fix = FixKind.Manual;
                return;
            }
            case "brave-vpn-services" when code.Contains("BraveVpnService"):
            {
                var found = new[] { "BraveVpnService", "BraveVpnWireguardService" }.Where(s => pc.KeyExists(ServiceKey + s)).ToList();
                if (found.Count == 0) throw new MissingException("Brave's VPN services aren't installed");
                JudgeSettings(e, found.Select(s => new CatalogSetting("service", s, "disabled")).ToList(), false);
                return;
            }
        }
        if (code == "$null") { e.OneTime = true; throw new UnreadableException("Cleans up once. The playbook itself has no way to tell afterwards whether it ran."); }
        throw new UnreadableException("Its state is worked out by code that Amethyst doesn't run");
    }

    // ---------- Services, tasks, power, network ----------

    private const string ServiceKey = @"HKLM\SYSTEM\CurrentControlSet\Services\";

    private void JudgeSettings(Entry e, IReadOnlyList<CatalogSetting> settings, bool add)
    {
        var rows = new List<(string Label, string Want, string Now, bool Done, bool Repairable)>();
        foreach (var s in settings)
        {
            var (label, want, now, done, repair) = Setting(s);
            if (now == null) continue; // not on this PC
            rows.Add((label, want, now, done, repair != null));
            e.Places[$"{s.Kind}|{s.Target}".ToLowerInvariant()] = s.Value;
            if (!done && repair != null) e.Repairs.Add(repair);
        }
        if (rows.Count == 0) { if (add) return; throw new MissingException("Nothing on this PC has this setting"); }
        string Line(string label, string v) => rows.Count == 1 && !add ? v : $"{label}: {v}";
        e.Expected = (add ? e.Expected + "\n" : "") + string.Join("\n", rows.Select(r => Line(r.Label, r.Want)));
        e.Current = (add ? e.Current + "\n" : "") + string.Join("\n", rows.Select(r => Line(r.Label, r.Now)));
        var off = rows.Where(r => !r.Done).ToList();
        if (off.Any(r => !r.Repairable)) { e.Repairs.Clear(); var k = settings[0].Kind; e.Fix = k is "powerset" or "powerplan" or "tcp" or "feature" ? FixKind.Page : FixKind.Manual; e.FixTarget = k switch { "tcp" => "nettcp", "feature" => "features", _ => "power" }; }
        if (off.Count == 0) { if (!add) e.Status = CheckStatus.Applied; return; }
        if (add && e.Status == CheckStatus.Applied) { e.Status = CheckStatus.Incorrect; e.Detail = "Part of it is in place."; return; }
        if (add) return;
        e.Status = off.Count == rows.Count ? CheckStatus.NotApplied : CheckStatus.Incorrect;
        e.Detail = off.Count == rows.Count ? "It isn't set that way." : $"{rows.Count - off.Count} of {rows.Count} are set that way.";
    }

    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e"), HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static string PlanName(Guid? g) => g == null ? "Unknown" : g == Balanced ? "Balanced" : g == HighPerformance ? "High performance" : g == AmethystPlan ? "Amethyst" : "Another plan";

    private (string Label, string Want, string? Now, bool Done, Repair? Repair) Setting(CatalogSetting s)
    {
        switch (s.Kind)
        {
            case "service":
            {
                var v = pc.Value(ServiceKey + s.Target, "Start");
                if (!v.Existed) return (s.Target, "", null, false, null);
                var want = s.Value switch { "disabled" => 4, "demand" => 3, "boot" => 0, "system" => 1, _ => 2 };
                var now = (int)RegistryAccess.ParseUInt32(v.Data!);
                return (s.Target, StartName(want), StartName(now), now == want, Repairable(ServiceKey + s.Target, "Start") ? new("service", ServiceKey + s.Target, "Start", "dword", want.ToString()) : null);
            }
            case "task":
            {
                var on = pc.TaskEnabled(s.Target);
                var label = s.Target[(s.Target.LastIndexOf('\\') + 1)..];
                return (label, s.Value == "enabled" ? "Enabled" : "Disabled", on switch { true => "Enabled", false => "Disabled", _ => null }, on == (s.Value == "enabled"), new("task", s.Target, "", "", s.Value));
            }
            case "feature":
            {
                var on = pc.Feature(s.Target);
                return (s.Target, s.Value == "enabled" ? "On" : "Off", on switch { true => "On", false => "Off", _ => null }, on == (s.Value == "enabled"), null);
            }
            case "powerplan":
            {
                Guid.TryParse(s.Value, out var want);
                if (!pc.PlanExists(want)) return ("Power plan", "", null, false, null);
                var now = pc.ActivePlan ?? throw new UnreadableException("Windows doesn't say which power plan is active");
                return ("Power plan", PlanName(want), PlanName(now), now == want, null);
            }
            case "powerset":
            {
                var parts = s.Target.Split('|');
                if (_catalog.Power(parts[0]) is not { } p) throw new UnreadableException($"Unknown power setting '{parts[0]}'");
                var now = pc.PowerValue(p.Subgroup, p.Setting, parts[^1] == "dc");
                return (parts[0], s.Value, now?.ToString(), now?.ToString() == s.Value, null);
            }
            case "tcp":
            {
                var t = pc.Network.Tcp;
                var now = s.Target switch { "autotuning" => t.AutoTuning, "rss" => t.Rss, "rsc" => t.Rsc, "ecn" => t.Ecn, "congestion" => t.CongestionProvider, _ => null };
                if (string.IsNullOrEmpty(now)) throw new UnreadableException($"Windows didn't report the TCP setting '{s.Target}'");
                return (s.Target, s.Value, now, now.Equals(s.Value, StringComparison.OrdinalIgnoreCase), null);
            }
            case "dxglobal":
            {
                var v = pc.Value(@"HKCU\Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings").Data ?? "";
                var now = v.Split(';').FirstOrDefault(x => x.StartsWith(s.Target + "=", StringComparison.OrdinalIgnoreCase))?[(s.Target.Length + 1)..] ?? "Not set";
                return (s.Target, s.Value, now, now == s.Value, null);
            }
            case "boot": throw new UnreadableException("Only administrators may read the boot entry");
            case "memory": throw new UnreadableException("Only administrators may read the memory manager's settings");
            default: throw new UnreadableException($"Amethyst can't read '{s.Kind}' settings");
        }
    }

    private static string StartName(int start) => start switch { 0 => "Boot", 1 => "System", 2 => "Automatic", 3 => "Manual", 4 => "Disabled", _ => start.ToString() };

    private Entry DirectService(PlaybookAction a)
    {
        var name = a.P("name") ?? "";
        var e = new Entry { Title = "Service " + name, Area = AreaOfService(name), Sub = name };
        if ((a.P("operation") ?? "").Equals("delete", StringComparison.OrdinalIgnoreCase))
        {
            e.Title = $"Remove the service {name}";
            e.Passive = true;
            e.Expected = "Not installed";
            Try(e, () => { var there = pc.KeyExists(ServiceKey + name); e.Current = there ? "Installed" : "Not installed"; e.Status = there ? CheckStatus.NotApplied : CheckStatus.Applied; if (there) e.Detail = "The service is still installed."; });
            return e;
        }
        if (!int.TryParse(a.P("startup"), out var start)) { e.OneTime = true; e.Status = CheckStatus.Unverifiable; e.Detail = "Starts or stops the service once."; return e; }
        Service(e, name, start, "");
        return e;
    }

    private void Service(Entry e, string name, int want, string group) => Try(e, () =>
    {
        e.Restart = "Restart";
        if (_catalog.ProtectedServices.Contains(name)) throw new MissingException("The playbook protects this service and never changes it");
        var v = pc.Value(ServiceKey + name, "Start");
        if (!v.Existed) throw new MissingException("This Windows doesn't have this service");
        var now = (int)RegistryAccess.ParseUInt32(v.Data!);
        e.Current = StartName(now);
        e.Places["service|" + name.ToLowerInvariant()] = want == 4 ? "off" : "on";
        if (want != 4)
        {
            // "Windows default": any start type but Disabled is Windows' or your own choice, and fine.
            e.Passive = true;
            e.Expected = "Not disabled";
            e.Status = now != 4 ? CheckStatus.Applied : CheckStatus.NotApplied;
            if (now == 4) e.Detail = "The service is disabled, and something in Windows may need it.";
        }
        else
        {
            e.Expected = "Disabled";
            if (now == 0) throw new MissingException("Windows needs this driver to start, so the playbook leaves it alone");
            if (group == "NoSensors" && pc.Hardware.Battery) throw new MissingException("Left on for PCs with a battery: it drives rotation and brightness");
            if (now != 4 && NeededBy(name, group) is { } other) throw new MissingException($"{other} starts with Windows and needs it, so the playbook leaves it on");
            e.Status = now == 4 ? CheckStatus.Applied : CheckStatus.NotApplied;
            if (now != 4) e.Detail = "The service can still start.";
        }
        if (e.Status != CheckStatus.Applied && Repairable(ServiceKey + name, "Start")) e.Repairs.Add(new("service", ServiceKey + name, "Start", "dword", want.ToString()));
    });

    private Dictionary<string, string>? _dependents;

    /// <summary>An automatic service that needs this one and isn't switched off by the same group. The playbook has the same rule.</summary>
    private string? NeededBy(string name, string group)
    {
        if (_dependents == null)
        {
            _dependents = new(StringComparer.OrdinalIgnoreCase);
            var list = _catalog.ServiceGroups.GetValueOrDefault(group)?.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            foreach (var s in pc.SubKeys(ServiceKey.TrimEnd('\\')).Where(s => !list.Contains(s.Split('_')[0])))
                try
                {
                    if (pc.Value(ServiceKey + s, "Start").Data == "2" && pc.Value(ServiceKey + s, "DependOnService").Data is { } needs)
                        foreach (var n in needs.Split('\0', StringSplitOptions.RemoveEmptyEntries)) _dependents.TryAdd(n, s);
                }
                catch (UnreadableException) { /* a service this account can't see can't be named as the reason */ }
        }
        return _dependents.GetValueOrDefault(name);
    }

    private Entry TaskEntry(string path, bool enabled, bool deleted, bool passive)
    {
        var name = path[(path.LastIndexOf('\\') + 1)..];
        var e = new Entry { Sub = path, Title = (enabled ? "Keep the task " : deleted ? "Remove the task " : "Turn off the task ") + name, Area = enabled ? CheckArea.Performance : CheckArea.Privacy, Passive = passive || deleted };
        e.Why = enabled ? "Windows needs it for upkeep. Earlier tools and playbooks turned it off." : "It runs in the background to collect or send usage data.";
        e.Places["task|" + path.ToLowerInvariant()] = enabled ? "on" : "off";
        Try(e, () =>
        {
            var on = pc.TaskEnabled(path);
            if (on == null) { if (deleted) { e.Expected = e.Current = "Not there"; e.Status = CheckStatus.Applied; return; } throw new MissingException("This Windows doesn't have this task"); }
            e.Expected = enabled ? "Enabled" : deleted ? "Not there" : "Disabled";
            e.Current = on.Value ? "Enabled" : "Disabled";
            e.Status = !deleted && on == enabled ? CheckStatus.Applied : CheckStatus.NotApplied;
            if (e.Status == CheckStatus.Applied) return;
            e.Deliberate = enabled;
            if (enabled && passive && ShippedOff(path) is var shipped && shipped != false)
            {
                // Windows ships some of these tasks switched off. Only a record from before the playbook can tell the two apart.
                if (shipped == true) { e.Status = CheckStatus.Applied; e.Expected = "As Windows had it"; return; }
                e.Expected = "Enabled, unless Windows shipped it disabled";
                throw new UnreadableException("Disabled, but Windows ships some tasks that way and there is no record from before to compare with");
            }
            e.Detail = enabled ? "The task is switched off." : "The task still runs.";
            if (!deleted && !ProtectedTask(path)) e.Repairs.Add(new("task", path, "", "", enabled ? "enabled" : "disabled"));
        });
        return e;
    }

    private Dictionary<string, bool>? _before;

    /// <summary>Whether a task was already disabled before the playbook first ran, from its own backup. Null when there is no record.</summary>
    private bool? ShippedOff(string path)
    {
        if (_before == null)
        {
            _before = new(StringComparer.OrdinalIgnoreCase);
            try
            {
                var file = Path.Combine(BackupFolder, "Original", "tasks.csv");
                if (File.Exists(file))
                {
                    var rows = File.ReadLines(file).Select(l => Regex.Matches(l, "\"((?:[^\"]|\"\")*)\"").Select(m => m.Groups[1].Value).ToList()).ToList();
                    int p = rows[0].IndexOf("TaskPath"), n = rows[0].IndexOf("TaskName"), s = rows[0].IndexOf("State");
                    if (p >= 0 && n >= 0 && s >= 0) foreach (var r in rows.Skip(1).Where(r => r.Count > Math.Max(p, Math.Max(n, s)))) _before[r[p] + r[n]] = r[s] == "Disabled";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { Log.Warn("Task record: " + ex.Message); }
        }
        return _before.Count == 0 ? null : _before.GetValueOrDefault(path);
    }

    private Entry Removed(string raw)
    {
        var path = Environment.ExpandEnvironmentVariables(raw);
        var e = new Entry { Sub = raw, Title = "Remove " + raw, Area = CheckArea.Privacy, Passive = true, Expected = "Not there" };
        Try(e, () =>
        {
            if (path.Contains('*') || path.Contains('%')) throw new UnreadableException("The path is a pattern, not one file");
            var there = pc.PathExists(path);
            e.Current = there ? "Still there" : "Not there";
            e.Status = there ? CheckStatus.NotApplied : CheckStatus.Applied;
            if (there) e.Detail = "The file or folder exists.";
        });
        return e;
    }

    private Entry App(PlaybookAction a, string group)
    {
        var pattern = a.P("name") ?? "";
        var family = (a.P("type") ?? "app").Equals("family", StringComparison.OrdinalIgnoreCase);
        var e = new Entry { Sub = pattern, Title = "Remove the app " + pattern.TrimEnd('*').Split('_')[0], Area = CheckArea.Privacy, Passive = true, Expected = "Not installed", Why = group.Length > 0 ? $"Part of \"{group}\"." : "" };
        Try(e, () =>
        {
            var there = pc.PackageInstalled(pattern, family);
            e.Current = there ? "Installed" : "Not installed for your account";
            e.Status = there ? CheckStatus.NotApplied : CheckStatus.Applied;
            if (!there) return;
            e.Detail = "The app is installed. Windows updates and the Store can bring apps back.";
            e.Fix = FixKind.Page;
            e.FixTarget = "installed";
            e.FixText = "Uninstall it yourself if you don't use it. Amethyst doesn't remove apps on its own because that can't be undone.";
        });
        return e;
    }

    // ---------- Scripts and commands ----------

    private static readonly Guid AmethystPlan = new("11111111-1111-1111-1111-111111111111");

    private IEnumerable<Entry> Script(PlaybookAction a)
    {
        var call = ScriptCall.Parse(a.P("command"));
        switch (call?.Script.ToLowerInvariant())
        {
            case "tweaks.ps1" when call["Mode"] == "Apply" && _catalog.Tweaks.Any(t => t.Option == call["Option"]):
                return _catalog.Tweaks.Where(t => t.Option == call["Option"] && !t.Retired).Select(Catalog).ToList();
            case "tweaks.ps1" when call["Mode"] == "Profile" && _catalog.Profiles.TryGetValue(call["Name"], out var ids):
                return ids.Select(_catalog.Find).OfType<CatalogTweak>().Where(t => !t.Retired).Select(Catalog).ToList();
            case "services.ps1" when _catalog.ServiceGroups.TryGetValue(call["Group"], out var services):
                return services.Select(s =>
                {
                    var e = new Entry { Sub = s.Key, Title = s.Value == 4 ? $"Disable the service {s.Key}" : $"Keep the service {s.Key}", Area = AreaOfService(s.Key),
                        Why = s.Value == 4 ? "It runs in the background for something most home PCs don't use, or collects usage data." : "Windows needs it. Earlier tools and playbooks turned it off." };
                    Service(e, s.Key, s.Value, call["Group"]);
                    e.Deliberate = s.Value != 4; // Windows doesn't ship it switched off, so somebody did that
                    return e;
                }).ToList();
            case "tasks.ps1" when _catalog.TasksOff.Count > 0:
                // The script switches tasks on again first, then the others off.
                return _catalog.TasksOn.Select(t => TaskEntry(t, true, false, passive: true)).Concat(_catalog.TasksOff.Select(t => TaskEntry(t, false, false, passive: false))).ToList();
            case "features.ps1" when _catalog.FeaturesOff.Count > 0: return FeatureEntries().ToList();
            case "power.ps1" when call["Mode"] is "Default" or "Max": return PowerEntries(call["Mode"]).ToList();
            case "network.ps1" when _catalog.NetworkKeywords.Count > 0: return [EnergyEfficientEthernet()];
            case "install.ps1" when call["Name"].Length > 0: return [Installed(call)];
            case "backup.ps1": return [Once(a, "Back up the current settings", "The playbook saves the original settings before it changes anything.")];
            case "restorepoint-diag.ps1": return [Once(a, "Create a restore point", "Runs once, before anything is changed.")];
            case "repair.ps1": return [Once(a, "Undo settings of earlier versions", "Runs once and only changes what an earlier version left behind.")];
            case "check-browser.ps1": return [Once(a, "Check that a browser is installed", "Runs once.")];
            case "wallpaper.ps1": return [Once(a, "Set the wallpaper", "Runs once. The wallpaper is yours to change.")];
            case "tweaks.ps1" when call["Mode"] is "Status" or "Record": return [Once(a, call["Mode"] == "Status" ? "Write a status report" : "Record the original settings", "Runs once and changes nothing.")];
            case "tweaks.ps1" when call["Mode"] == "Undo": return [Once(a, "Undo retired tweaks", "Runs once and only undoes tweaks that this playbook no longer uses.")];
        }
        return [new Entry { Sub = "script", Title = a.Summary, Status = CheckStatus.Unverifiable, Detail = "Runs code whose result Amethyst has no way to check", Area = CheckArea.Performance }];
    }

    private IEnumerable<Entry> FeatureEntries()
    {
        foreach (var f in _catalog.FeaturesOff)
        {
            var e = new Entry { Sub = f, Title = "Turn off the Windows feature " + f, Area = f.StartsWith("SMB1", StringComparison.Ordinal) || f.Contains("PowerShellV2") ? CheckArea.Security : CheckArea.Privacy, Expected = "Off", Restart = "Restart",
                Why = f.StartsWith("SMB1", StringComparison.Ordinal) ? "SMB 1.0 is obsolete and was used by ransomware to spread." : "An old or unused component.", Fix = FixKind.Page, FixTarget = "features" };
            Try(e, () =>
            {
                var on = pc.Feature(f) ?? throw new MissingException("This Windows doesn't have this feature");
                e.Current = on ? "On" : "Off";
                e.Status = on ? CheckStatus.NotApplied : CheckStatus.Applied;
                e.Detail = on ? "The feature is on." : "";
            });
            yield return e;
        }
        yield return new Entry { Sub = "capabilities", Title = "Remove Internet Explorer mode files", Area = CheckArea.Privacy, Status = CheckStatus.Unverifiable, Expected = "Not installed", Current = "Unknown", Detail = "Only administrators may list Windows capabilities" };
    }

    private IEnumerable<Entry> PowerEntries(string mode)
    {
        var plan = new Entry { Sub = "plan", Title = mode == "Max" ? "Amethyst power plan" : "Windows' own power plan", Area = CheckArea.Performance, Fix = FixKind.Page, FixTarget = "power" };
        plan.Places["power|plan"] = mode;
        if (mode == "Max" && pc.Hardware.DualX3D)
        {
            plan.Status = CheckStatus.Unsupported;
            plan.Detail = "This processor needs core parking to run games on its 3D V-Cache cores, so the playbook uses Windows' own plan.";
            yield return plan;
            yield break;
        }
        Try(plan, () =>
        {
            var there = pc.PlanExists(AmethystPlan);
            if (mode == "Default")
            {
                plan.Passive = true;
                plan.Why = "Balanced reaches the same clocks under load and lets idle cores rest.";
                plan.Expected = "No Amethyst plan from an earlier version";
                plan.Current = there ? "An earlier Amethyst plan is still there" : PlanName(pc.ActivePlan);
                plan.Status = there ? CheckStatus.NotApplied : CheckStatus.Applied;
                if (there) plan.Detail = "Choose another plan, then delete the old one.";
                return;
            }
            var now = pc.ActivePlan ?? throw new UnreadableException("Windows doesn't say which power plan is active");
            plan.Why = "Keeps the processor at high clocks while plugged in. More heat and power use, for slightly quicker reactions after idle.";
            plan.Expected = "Amethyst";
            plan.Current = PlanName(now);
            plan.Status = now == AmethystPlan ? CheckStatus.Applied : there ? CheckStatus.Incorrect : CheckStatus.NotApplied;
            plan.Detail = plan.Status switch { CheckStatus.Applied => "", CheckStatus.Incorrect => "The plan exists but another one is active.", _ => "The plan doesn't exist." };
        });
        yield return plan;
        if (mode != "Max" || plan.Status != CheckStatus.Applied) yield break;
        var processor = new Guid("54533251-82be-4824-96c1-47b60b740d00");
        foreach (var (title, sub, setting, want) in new (string, Guid, Guid, uint)[]
        {
            ("Minimum processor state", processor, new("893dee8e-2bef-41e0-89c6-b55d0929964c"), 100), ("Maximum processor state", processor, new("bc5038f7-23e0-4960-96da-33abaf5935ec"), 100),
            ("Processor boost mode", processor, new("be337238-0d82-4146-a960-4f3749d470c7"), 2), ("Processor energy preference", processor, new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863"), 0),
            ("PCI Express link power saving", new("501a4d13-42af-4429-9fd1-a8218c268e20"), new("ee12f906-d277-404b-b6da-e5fa1a576df5"), 0),
            ("USB selective suspend", new("2a737441-1930-4402-8d77-b2bebba308a3"), new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226"), 0),
        })
        {
            var e = new Entry { Sub = title, Title = title + " (Amethyst plan)", Area = CheckArea.Performance, Expected = want.ToString(), Fix = FixKind.Page, FixTarget = "power" };
            Try(e, () =>
            {
                var now = pc.PowerValue(sub, setting, battery: false) ?? throw new MissingException("This PC doesn't have this power setting");
                e.Current = now.ToString();
                e.Status = now == want ? CheckStatus.Applied : CheckStatus.Incorrect;
                if (now != want) e.Detail = "It was changed after the plan was made.";
            });
            yield return e;
        }
    }

    private Entry EnergyEfficientEthernet()
    {
        var e = new Entry { Sub = "eee", Title = "Energy-Efficient Ethernet off", Area = CheckArea.Network, Expected = "Off", Restart = "Restart", Fix = FixKind.Page, FixTarget = "netethernet",
            Why = "Fixes wired connections that drop out with some switches. It doesn't make a stable connection faster." };
        Try(e, () =>
        {
            var found = pc.Network.Adapters.Where(n => n.Kind == Network.ConnectionKind.Ethernet).SelectMany(n => n.Properties.Where(p => _catalog.NetworkKeywords.Contains(p.Keyword, StringComparer.OrdinalIgnoreCase)).Select(p => (n, p))).ToList();
            if (found.Count == 0) throw new MissingException("No wired adapter here has this setting");
            var on = found.Where(x => x.p.Value != "0").ToList();
            e.Current = string.Join("\n", found.Select(x => $"{x.n.Name}, {x.p.DisplayName}: {x.p.DisplayValue ?? x.p.Value}"));
            e.Status = on.Count == 0 ? CheckStatus.Applied : on.Count == found.Count ? CheckStatus.NotApplied : CheckStatus.Incorrect;
            if (on.Count > 0) e.Detail = "The adapter may still save power on the link.";
        });
        return e;
    }

    private Entry Installed(ScriptCall call)
    {
        var name = call["Name"];
        var e = new Entry { Sub = name, Title = "Install " + name.Replace('_', ' '), Area = CheckArea.Performance, Expected = "Installed", Why = "Many games and programs need it, or you chose it.", Fix = FixKind.Manual,
            FixText = "Install it yourself, or apply the playbook again." };
        Try(e, () =>
        {
            bool there;
            if (call["InstalledFile"] is { Length: > 0 } file) there = pc.PathExists(Environment.ExpandEnvironmentVariables(file));
            else if (Regex.Match(name, "^VCRedist_x(64|86)$", RegexOptions.IgnoreCase) is { Success: true } m)
                there = pc.Value($@"HKLM\SOFTWARE\{(m.Groups[1].Value == "86" ? @"WOW6432Node\" : "")}Microsoft\VisualStudio\14.0\VC\Runtimes\X{m.Groups[1].Value}", "Installed").Data == "1";
            else there = Uninstallers().Any(n => n.Contains(name, StringComparison.OrdinalIgnoreCase));
            e.Current = there ? "Installed" : "Not found";
            e.Status = there ? CheckStatus.Applied : CheckStatus.NotApplied;
            if (!there) e.Detail = "Windows doesn't list it as installed.";
        });
        return e;
    }

    private List<string>? _uninstallers;

    private List<string> Uninstallers() => _uninstallers ??= new[] { @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall" }
        .SelectMany(k => pc.SubKeys(k).Select(s => { try { return pc.Value($@"{k}\{s}", "DisplayName").Data; } catch (UnreadableException) { return null; } })).OfType<string>().ToList();

    private Entry Command(PlaybookAction a)
    {
        var text = $"{a.P("exe")} {a.P("args")}{a.P("command")}";
        if (text.Contains("disablecompression 0", StringComparison.OrdinalIgnoreCase))
        {
            var e = new Entry { Sub = "ntfs", Title = "NTFS compression allowed", Area = CheckArea.Performance };
            Try(e, () => Judge(e, [Look(new(@"HKLM\SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisableCompression", 0L, "dword", false, false, [], true))]));
            e.Passive = true;
            return e;
        }
        if (Regex.Match(text, "xcopy \"([^\"]+)\" \"%windir%\"", RegexOptions.IgnoreCase) is { Success: true } copy)
        {
            var from = Path.Combine(_playbook.Root, "Executables", copy.Groups[1].Value);
            var e = new Entry { Sub = "files", Title = "Copy the playbook's files to Windows", Area = CheckArea.Qol, Expected = "Copied", Why = "The wallpaper the playbook brings." };
            Try(e, () =>
            {
                var files = Directory.Exists(from) ? Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(from, f)).ToList() : [];
                if (files.Count == 0) throw new UnreadableException("The playbook's files aren't there to compare with");
                var missing = files.Count(f => !pc.PathExists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), f)));
                e.Current = missing == 0 ? "Copied" : $"{missing} of {files.Count} missing";
                e.Status = missing == 0 ? CheckStatus.Applied : CheckStatus.NotApplied;
                if (missing > 0) e.Detail = "The files aren't there.";
            });
            return e;
        }
        if (text.Contains("EDGE.bat", StringComparison.OrdinalIgnoreCase)) return Gone("Microsoft Edge", @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe");
        if (text.Contains("ONEDRIVE.bat", StringComparison.OrdinalIgnoreCase)) return Gone("OneDrive", @"%LOCALAPPDATA%\Microsoft\OneDrive\OneDrive.exe", @"%ProgramFiles%\Microsoft OneDrive\OneDrive.exe");
        if (text.Contains("bcdedit", StringComparison.OrdinalIgnoreCase))
            return new Entry { Sub = "boot", Title = "Name of the boot entry", Area = CheckArea.Performance, Status = CheckStatus.Unverifiable, Detail = "Only administrators may read the boot entry", Current = "Unknown", OneTime = true };
        return new Entry { Sub = "command", Title = a.Summary, Status = CheckStatus.Unverifiable, Detail = "Runs a command whose result Amethyst has no way to check", Area = CheckArea.Performance };
    }

    private Entry Gone(string what, params string[] files)
    {
        var e = new Entry { Sub = what, Title = "Remove " + what, Area = CheckArea.Privacy, Passive = true, Expected = "Not installed", Fix = FixKind.Page, FixTarget = "installed", FixText = "Uninstall it yourself, or apply the playbook again." };
        Try(e, () =>
        {
            var there = files.Any(f => pc.PathExists(Environment.ExpandEnvironmentVariables(f)));
            e.Current = there ? "Installed" : "Not installed";
            e.Status = there ? CheckStatus.NotApplied : CheckStatus.Applied;
            if (there) e.Detail = $"{what} is installed. A Windows update can bring it back.";
        });
        return e;
    }

    // ---------- Shared ----------

    /// <summary>Runs a check. What can't be read ends as "Unable to verify" and what isn't there as "Unsupported", with the reason.</summary>
    private static void Try(Entry e, Action check)
    {
        try { check(); return; }
        catch (MissingException ex) { e.Status = CheckStatus.Unsupported; e.Detail = ex.Message; }
        catch (UnreadableException ex) { e.Status = CheckStatus.Unverifiable; e.Detail = ex.Message; }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException or InvalidOperationException) { e.Status = CheckStatus.Unverifiable; e.Detail = "Couldn't be compared: " + ex.Message; }
        e.Repairs.Clear();
        if (e.Current.Length == 0) e.Current = e.Status == CheckStatus.Unsupported ? "Not on this PC" : "Unknown";
    }

    /// <summary>When two selected entries set the same thing, the later one decides: that is how the playbook runs.</summary>
    private static void Replace(List<Entry> entries)
    {
        var last = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries.Where(e => e.Selected && e.Status != CheckStatus.Unsupported)) foreach (var p in e.Places.Keys) last[p] = e;
        foreach (var e in entries.Where(e => e.Selected && e.Places.Count > 0))
        {
            var over = e.Places.Where(p => last.TryGetValue(p.Key, out var l) && l != e && l.Places[p.Key] != p.Value).Select(p => last[p.Key]).FirstOrDefault();
            if (over != null) { e.ReplacedBy = over.Title; continue; }
            // The very same setting twice: count it once.
            if (e.Places.All(p => last.TryGetValue(p.Key, out var l) && l != e && l.Places[p.Key] == p.Value)) e.ReplacedBy = last[e.Places.Keys.First()].Title + " (the same setting)";
        }
    }

    internal static string PlaceOf(string key, string name) => Place(key, name);

    private static string Place(string key, string name) => $"{Normal(key)}|{name}".ToLowerInvariant();

    internal static string Normal(string key) => key.Replace("HKEY_LOCAL_MACHINE", "HKLM", StringComparison.OrdinalIgnoreCase).Replace("HKEY_CURRENT_USER", "HKCU", StringComparison.OrdinalIgnoreCase).TrimEnd('\\');

    /// <summary>The same place and wanted value as a Toolkit tweak or a catalog entry: they explain it better than a value name can.</summary>
    private void Describe(Entry e, string path, string name, string? data)
    {
        var key = Place(path, name) + "=" + data;
        if (_tweakByPlace.TryGetValue(key, out var t))
        {
            e.Title = t.Name;
            e.Why = t.Effect.Length > 0 ? t.Effect : t.Description;
            e.Drawback = t.Impact;
            e.Restart = CheckText.Restart(t.Restart.ToString());
            // Fixing through the tweak keeps its undo with the tweak, as long as it sets nothing beyond this.
            if (t.AllRegistryChanges().Count() == 1) { e.Fix = FixKind.Tweak; e.FixTarget = t.Id; }
        }
        else if (_catalogByPlace.TryGetValue(key, out var c)) { e.Title = c.Name; e.Why = c.Benefit; e.Drawback = c.Drawback; e.Restart = CheckText.Restart(c.Restart); e.Area = AreaOfCategory(c); }
    }

    private void IndexPlaces()
    {
        _tweakByPlace = new(StringComparer.OrdinalIgnoreCase);
        foreach (var t in _definitions.Categories.Where(c => c.App == null).SelectMany(c => c.Tweaks).Where(t => !t.Retired && t.Kind == TweakKind.Toggle))
            foreach (var r in t.AllRegistryChanges().Where(r => !r.Delete)) _tweakByPlace.TryAdd(Place(r.Path, r.Name) + "=" + r.Value, t);
        _catalogByPlace = new(StringComparer.OrdinalIgnoreCase);
        foreach (var t in _catalog.Tweaks.Where(t => !t.Retired))
            foreach (var v in t.Values.Where(v => !v.Delete)) _catalogByPlace.TryAdd(Place(v.Key, v.Name) + "=" + v.Data, t);
    }

    /// <summary>
    /// Places no fix of Amethyst's ever writes to, whatever a playbook asks for: Windows' security components, the system's own
    /// servicing, and anything outside the two hives the backups cover.
    /// </summary>
    internal static bool Repairable(string key, string name)
    {
        var k = Normal(key);
        if (!k.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase) && !k.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase)) return false;
        return !ProtectedPath.IsMatch(k + @"\") && !ProtectedName.IsMatch(name) && !ProtectedService.IsMatch(k);
    }

    internal static bool ProtectedTask(string path) => ProtectedTasks.IsMatch(path);

    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.Compiled;
    private static readonly Regex ProtectedPath = new(@"\\Windows Defender|\\Microsoft Antimalware|\\Windows Security Health|\\SecurityHealthService|SmartScreen|\\WindowsFirewall\\|\\FirewallPolicy|\\DeviceGuard\\|\\CredentialGuard|\\Control\\Lsa\\|\\Control\\CI\\|\\WTDS\\|\\SecureBoot\\|\\MitigationOptions|\\Policies\\Microsoft\\FVE\\", Loose);
    private static readonly Regex ProtectedName = new("SmartScreen|^DisableAntiSpyware$|^DisableAntiVirus$|TamperProtection|^EnableWebContentEvaluation$|^EnableLUA$|^ConsentPromptBehavior|^FeatureSettingsOverride|^MitigationOptions$|^SaveZoneInformation$", Loose);
    private static readonly Regex ProtectedService = new(@"\\Services\\(WinDefend|WdNis\w*|WdFilter|WdBoot|Sense|SecurityHealthService|wscsvc|mpssvc|BFE|SgrmBroker|SgrmAgent|MsSec\w+|AppIDSvc|wuauserv|UsoSvc|WaaSMedicSvc|TrustedInstaller|EventLog|Schedule|CryptSvc|RpcSs|DcomLaunch|LSM|SamSs)$", Loose);
    private static readonly Regex ProtectedTasks = new(@"\\(Windows Defender|UpdateOrchestrator|WindowsUpdate|WaaSMedic|BitLocker|ExploitGuard|TPM|CertificateServicesClient)\\", Loose);

    private static string Leaf(string name) => name.Length == 0 ? "(Default)" : name;
    private static string KeyLabel(string path) { var p = path.TrimEnd('\\').Split('\\'); return p.Length > 2 ? $@"{p[0]}\…\{p[^2]}\{p[^1]}" : path; }
    private static string ValueLabel(string path, string name) => $"{Leaf(name)} ({path.TrimEnd('\\').Split('\\')[^1]})";

    private static string Show(string? data, string? kind)
    {
        if (data == null) return "Not set";
        var t = data.Replace('\0', ',');
        if (t.Length == 0) return "Empty";
        if (kind == "dword" && uint.TryParse(t, out var n) && n > 0xFFFF) t = $"0x{n:X8}";
        return t.Length > 60 ? t[..60] + "…" : t;
    }

    private static CheckArea AreaOfService(string name) => name.ToLowerInvariant() switch
    {
        "remoteregistry" or "webclient" => CheckArea.Security,
        "diagtrack" or "dmwappushservice" or "inventorysvc" or "telemetry" or "nvtelemetrycontainer" or "mapsbroker" or "wsaifabricsvc" => CheckArea.Privacy,
        "lanmanserver" or "ssdpsrv" or "upnphost" or "fdrespub" or "fdphost" or "lltdsvc" or "lmhosts" or "qwave" => CheckArea.Network,
        _ => CheckArea.Performance,
    };

    private static CheckArea AreaOfCategory(CatalogTweak t) => t.Id is "game-hags" or "game-windowed-optimizations" or "game-vrr-windows" or "game-auto-hdr" or "fix-gpu-timeouts" ? CheckArea.Gpu : t.Category switch
    {
        "Privacy & AI" or "Scheduled tasks" or "Apps" => CheckArea.Privacy, "Network" => CheckArea.Network,
        "Start Menu" or "Explorer" or "Interface" or "Customization" or "Devices" => CheckArea.Qol, _ => CheckArea.Performance,
    };

    private static readonly (Regex Where, CheckArea Area)[] Areas =
    [
        (new(@"Defender|SecurityHealth|SmartScreen|WindowsFirewall|DeviceGuard|\\Lsa\\|NTLM|LanmanServer\\Parameters|LanmanWorkstation|DisableMulticast|EnableMulticast", Loose), CheckArea.Security),
        (new(@"GraphicsDrivers|\\DirectX|\\Dwm\\", Loose), CheckArea.Gpu),
        (new(@"\\Tcpip|\\Dnscache|DNSClient|\\NetBT|\\AFD\\|NetworkConnectivity|\\QoS|WcmSvc|Psched", Loose), CheckArea.Network),
        (new(@"DataCollection|CloudContent|ContentDelivery|AdvertisingInfo|\\Privacy|Speech|InputPersonalization|Siuf|AppPrivacy|Telemetry|Edge|OneDrive|WindowsAI|Copilot|\\Dsh\\|Windows Feeds|Windows Chat|SQMClient|AppCompat|ConsentStore|Error Reporting|Messaging|FindMyDevice|Activity|Consumer|Office", Loose), CheckArea.Privacy),
        (new(@"\\Explorer|Control Panel|Themes|\\Shell|Taskband|Notifications|PushNotifications|CLSID|\\Search|GameBar|Personaliz|\\Classes\\|HKCR", Loose), CheckArea.Qol),
    ];

    private static CheckArea AreaOf(string path, string name) => Areas.FirstOrDefault(a => a.Where.IsMatch(path + @"\" + name)) is { Where: not null } a ? a.Area : CheckArea.Performance;
}
