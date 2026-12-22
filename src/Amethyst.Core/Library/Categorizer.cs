using System.Text.RegularExpressions;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Library;

/// <summary>Where a tweak belongs, how sure that is (0 to 1), and why.</summary>
public sealed record Placement(string Path, IReadOnlyList<string> Also, IReadOnlyList<string> Tags, double Confidence, IReadOnlyList<string> Evidence, bool Declared)
{
    public bool NeedsReview => Path == Taxonomy.Unsorted;
}

/// <summary>
/// Gives every tweak its category, subcategory and tags. A definition can name its place; when it doesn't, the place is
/// worked out from what the tweak changes (registry keys, services, built-in tasks) and, with less weight, from its
/// words. A guess that isn't clear goes to Unsorted and is reported as a definition problem, which fails the tests, so
/// nothing is filed wrongly without anyone noticing.
/// </summary>
public static class Categorizer
{
    /// <summary>Below this the tweak is Unsorted.</summary>
    public const double Threshold = 0.6;

    private enum In { Registry, Service, Step, Text }

    private sealed record Rule(string Path, In Where, string Pattern)
    {
        public readonly Regex Regex = new(Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        /// <summary>What a tweak changes says more than how it is described.</summary>
        public int Weight => Where == In.Text ? 2 : 6;
    }

    private static readonly Rule[] Rules =
    [
        new("privacy/diagnostic-data", In.Registry, @"DataCollection|\\Siuf\\|TailoredExperiences"),
        new("privacy/diagnostic-data", In.Service, "^(DiagTrack|dmwappushservice)$"),
        new("privacy/diagnostic-data", In.Text, "diagnostic data|telemetry|feedback"),
        new("privacy/advertising", In.Registry, "AdvertisingInfo|ContentDeliveryManager"),
        new("privacy/advertising", In.Text, "advertis|suggested (apps|content)|personali[sz]ed ads"),
        new("privacy/activity", In.Registry, @"PublishUserActivities|UploadUserActivities|WindowsAI|Start_TrackProgs"),
        new("privacy/activity", In.Text, "activity history|recall|snapshots of your screen"),
        new("privacy/input", In.Registry, "InputPersonalization|OnlineSpeechPrivacy|RestrictImplicit"),
        new("privacy/input", In.Text, "inking|typing data|speech recognition"),
        new("privacy/permissions", In.Registry, @"AppPrivacy|CapabilityAccessManager|HttpAcceptLanguageOptOut"),
        new("privacy/permissions", In.Text, "app permission|websites? .*(access|language)"),
        new("system/explorer", In.Registry, @"Explorer\\Advanced\|(HideFileExt|Hidden|LaunchTo)|ShowRecent|ShowFrequent|\{86ca1aa0"),
        new("system/explorer", In.Text, "file explorer|file extension|context menu|quick access"),
        new("system/taskbar", In.Registry, @"\|(TaskbarAl|ShowTaskViewButton|TaskbarDa|AppsUseLightTheme|SystemUsesLightTheme)|\\Dsh"),
        new("system/taskbar", In.Text, "taskbar (icon|button|align)|widgets|dark mode"),
        new("system/notifications", In.Registry, @"RotatingLockScreen|PushNotifications|\\Notifications\\"),
        new("system/notifications", In.Text, "notification|lock screen"),
        new("system/search", In.Registry, @"Windows Search|\|(BingSearchEnabled|DisableSearchBoxSuggestions)|\\SearchSettings"),
        new("system/search", In.Service, "^WSearch$"),
        new("system/search", In.Text, "search index|web results|start (menu )?search"),
        new("system/updates", In.Registry, @"WindowsUpdate|DeliveryOptimization"),
        new("system/updates", In.Text, "windows update|feature update|active hours"),
        new("system/startup", In.Registry, @"Explorer\\Serialize|CurrentVersion\\Run\b"),
        new("performance/interface", In.Registry, @"\|(MenuShowDelay|MinAnimate|TaskbarAnimations|EnableTransparency|VisualFXSetting)"),
        new("performance/interface", In.Text, "animation|transparen|menu delay"),
        new("performance/memory/virtual", In.Registry, "Memory Management"),
        new("performance/cpu/scheduling", In.Registry, "PriorityControl"),
        new("performance/gpu/graphics", In.Text, "graphics (setting|card)"),
        new("gaming/windows", In.Registry, @"GameBar(\||\\)"),
        new("gaming/windows", In.Text, "game mode|game bar|xbox"),
        new("gaming/capture", In.Registry, @"GameDVR|GameDVR_Enabled"),
        new("gaming/capture", In.Text, "background recording|captures"),
        new("gaming/fullscreen", In.Registry, "GameDVR_(FSE|HonorUserFSE|DXGIHonor)"),
        new("gaming/fullscreen", In.Text, "fullscreen optimi[sz]ation"),
        new("gaming/graphics", In.Registry, "HwSchMode|DirectXUserGlobalSettings"),
        new("gaming/graphics", In.Text, "hardware-accelerated gpu|variable refresh"),
        new("gaming/input", In.Registry, @"Control Panel\\(Mouse|Accessibility)"),
        new("gaming/input", In.Text, "mouse|sticky keys|pointer"),
        new("gaming/scheduling", In.Registry, @"Multimedia\\SystemProfile(\\Tasks|\|SystemResponsiveness)"),
        new("network/dns", In.Registry, "DNSClient"),
        new("network/dns", In.Text, "name resolution|llmnr"),
        new("network/latency", In.Registry, "NetworkThrottlingIndex|TcpAckFrequency|TCPNoDelay"),
        new("network/tcpip", In.Registry, @"Tcpip6?\\Parameters"),
        new("network/wifi", In.Registry, "WcmSvc|WlanSvc"),
        new("network/repair", In.Step, "ipconfig .*flushdns|netsh .*reset"),
        new("cleanup/temp", In.Step, "clean(User|Windows)Temp"),
        new("cleanup/cache", In.Step, "clearUpdateDownloads|DeliveryOptimizationCache"),
        new("cleanup/storage", In.Step, "emptyRecycleBin|StartComponentCleanup"),
        new("cleanup/storage", In.Registry, "StorageSense"),
        new("cleanup/storage", In.Text, "disk space|storage sense"),
        new("repair/system-files", In.Step, @"\bsfc\b|RestoreHealth"),
        new("services/windows", In.Service, "."),
        new("services/windows", In.Text, @"\bservice\b"),
        new("power/usb", In.Registry, "SelectiveSuspend"),
        new("power/sleep", In.Registry, "HiberbootEnabled|HibernateEnabled"),
        new("devices/usb", In.Registry, "AutoplayHandlers|NoDriveTypeAutoRun|USBSTOR"),
        new("devices/usb", In.Text, "removable|usb drive|autorun|autoplay"),
        new("devices/bluetooth", In.Text, "bluetooth"),
        new("devices/printers", In.Service, "^Spooler$"),
        new("apps/brave/features", In.Registry, "BraveSoftware"),
        new("apps/brave/privacy", In.Registry, @"BraveSoftware.*\|(BraveP3AEnabled|BraveStatsPingEnabled|BraveWebDiscoveryEnabled|MetricsReportingEnabled|SearchSuggestEnabled)"),
        new("apps/brave/background", In.Registry, @"BraveSoftware.*\|BackgroundModeEnabled"),
    ];

    private static readonly (string Tag, Regex Pattern)[] TagRules = new (string, string)[]
    {
        ("Gaming", @"\bgam(e|es|ing)\b"), ("Latency", @"\blatency|\blag\b|responsiveness"), ("Privacy", "privacy|telemetry|diagnostic data|advertis|tracking"),
        ("Appearance", "taskbar|animation|transparen|dark mode|theme|menu"), ("Notifications", "notification|lock screen tips|suggested content"), ("Background", "background"),
        ("Startup", "startup|sign-in"), ("Security", @"autorun|spoof|llmnr"), ("Disk space", "disk space|temporary files|recycle bin|storage sense|component store|download cache"),
        ("Browser", @"\bbrave\b|browser"), ("Updates", "windows update|feature update|delivery optimization"), ("Search", @"\bsearch"), ("Repair", @"\brepair|corrupt"),
        ("CPU", @"\bcpu\b|processor"), ("GPU", @"\bgpu\b|graphics card"), ("RAM", @"\bram\b|working set"), ("USB", @"\busb\b"), ("Wi-Fi", @"wi-?fi"), ("Bluetooth", "bluetooth"),
        ("Mouse", @"\bmouse\b|pointer"), ("Keyboard", "keyboard|sticky keys"), ("Controller", "controller|gamepad"),
    }.Select(t => (t.Item1, new Regex(t.Item2, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))).ToArray();

    private static readonly Dictionary<string, string> PlaceTags = new() { ["privacy"] = "Privacy", ["gaming"] = "Gaming", ["cleanup"] = "Disk space", ["repair"] = "Repair" };

    /// <summary>The place a tweak's definition names, or the best guess when it names none.</summary>
    public static Placement Place(Tweak t)
    {
        if (!string.IsNullOrEmpty(t.Place)) return new(t.Place, t.Also, TagsFor(t, t.Place), 1, ["Named in the definition"], true);
        var (path, confidence, evidence) = Suggest(t);
        if (confidence < Threshold) path = Taxonomy.Unsorted;
        return new(path, t.Also, TagsFor(t, path), confidence, evidence, false);
    }

    /// <summary>The best guess from what the tweak does, ignoring any place it names.</summary>
    public static (string Path, double Confidence, List<string> Evidence) Suggest(Tweak t)
    {
        var registry = t.Registry.Select(r => $@"{r.Path}|{r.Name}").ToList();
        var services = t.Services.Select(s => s.Name).ToList();
        var steps = t.Steps.Select(s => s.Describe()).ToList();
        var text = $"{t.Name}. {t.Description}";
        var scores = new Dictionary<string, int>();
        var evidence = new Dictionary<string, List<string>>();
        foreach (var rule in Rules)
        {
            var hit = rule.Where switch
            {
                In.Registry => registry.FirstOrDefault(rule.Regex.IsMatch),
                In.Service => services.FirstOrDefault(rule.Regex.IsMatch),
                In.Step => steps.FirstOrDefault(rule.Regex.IsMatch),
                _ => rule.Regex.Match(text) is { Success: true } m ? m.Value : null,
            };
            if (hit == null) continue;
            // A rule for "any service" must not outweigh one that knows the service.
            scores[rule.Path] = scores.GetValueOrDefault(rule.Path) + (rule.Pattern == "." ? 3 : rule.Weight);
            if (!evidence.TryGetValue(rule.Path, out var list)) evidence[rule.Path] = list = [];
            list.Add($"{rule.Where}: {hit}");
        }
        // A subcategory's rule is more specific than its sibling's general one ("apps/brave/privacy" beats "…/features").
        if (scores.ContainsKey("apps/brave/privacy") || scores.ContainsKey("apps/brave/background")) scores.Remove("apps/brave/features");
        if (scores.Count == 0) return (Taxonomy.Unsorted, 0, []);
        var ranked = scores.OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal).ToList();
        var best = ranked[0];
        // Sure when the evidence is strong and nothing else comes close.
        var strength = Math.Min(1, best.Value / 6.0);
        var second = ranked.Count > 1 ? ranked[1].Value : 0;
        var margin = (double)(best.Value - second) / best.Value;
        return (best.Key, Math.Round(strength * (0.5 + 0.5 * Math.Min(1, margin * 2)), 2), evidence[best.Key]);
    }

    /// <summary>Tags a definition adds, plus those that follow from what it says and does.</summary>
    public static List<string> TagsFor(Tweak t, string? place = null)
    {
        var tags = new List<string>(t.Tags);
        // Filed under Privacy means it is about privacy, whatever its words are.
        if (place != null && PlaceTags.TryGetValue(Taxonomy.Root(place), out var implied)) tags.Add(implied);
        var text = $"{t.Name}. {t.Description}";
        tags.AddRange(TagRules.Where(r => r.Pattern.IsMatch(text)).Select(r => r.Tag));
        if (t.Services.Count > 0) tags.Add("Service");
        if (t.Kind == TweakKind.Toggle) tags.Add(Tags.Reversible);
        if (t.Risk == Risk.Advanced) tags.Add(Tags.Advanced);
        else if (t.Risk == Risk.Safe && t.Audit == AuditClass.Verified) tags.Add(Tags.Beginner);
        if (t.Audit == AuditClass.Unverified) tags.Add(Tags.Experimental);
        if (t.MinBuild < 22000) tags.Add(Tags.Windows10);
        if (t.MaxBuild is 0 or >= 22000) tags.Add(Tags.Windows11);
        if (t.RequiresAdmin) tags.Add(Tags.Admin);
        if (t.Restart == RestartRequirement.Reboot) tags.Add(Tags.Restart);
        return Tags.Sort(tags);
    }
}
