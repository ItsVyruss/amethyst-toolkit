using Amethyst.Core.Infrastructure;

namespace Amethyst.Core;

/// <summary>User preferences, stored as settings.json in the data folder.</summary>
public sealed class AppSettings
{
    public bool CheckForUpdatesOnLaunch { get; set; } = true;
    public bool CheckPlaybookUpdatesOnLaunch { get; set; } = true;
    public bool CreateRestorePoints { get; set; } = true;
    public string? SkippedVersion { get; set; }
    public DateTime? LastUpdateCheck { get; set; }
    public string? LastUpdateError { get; set; }
    /// <summary>Full path of the user's own SCEWIN_64.exe (never bundled).</summary>
    public string? ScewinPath { get; set; }
<<<<<<< HEAD
    /// <summary>The chipset picked by hand, when the board's own data contradicts itself.</summary>
    public string? BiosChipsetChoice { get; set; }
    public DateTime LastBiosProfileCheck { get; set; }
=======
    /// <summary>Full path of the user's own PresentMon (never bundled), for recording games in Benchmark Lab.</summary>
    public string PresentMonPath { get; set; } = "";
>>>>>>> claude/amethyst-benchmark-lab-0cfaf9
    /// <summary>Sidebar shows icons only.</summary>
    public bool SidebarCollapsed { get; set; }
    /// <summary>Keys of the sidebar categories that are open.</summary>
    public List<string> OpenGroups { get; set; } = ["home", "optimization", "hardware"];
    /// <summary>Key of the page Amethyst opens on.</summary>
    public string StartPage { get; set; } = "dashboard";
    /// <summary>Amethyst's own animations. Windows' "Animation effects" setting also turns them off.</summary>
    public bool Animations { get; set; } = true;
    /// <summary>"amethyst" or "black". Read when the app starts.</summary>
    public string Theme { get; set; } = "amethyst";
    /// <summary>The dot on the bell when something needs attention.</summary>
    public bool ShowNotificationDot { get; set; } = true;
    /// <summary>Write routine information to the log, not just warnings and errors.</summary>
    public bool DetailedLog { get; set; } = true;
    /// <summary>Days log files are kept; 0 keeps them all.</summary>
    public int LogDays { get; set; } = 0;
    /// <summary>"auto" (while a full-screen game runs), "on" or "off". See <see cref="Diagnostics.QuietMode"/>.</summary>
    public string GamingMode { get; set; } = "auto";
    /// <summary>GPU Driver Debloater choices, shared by both of its sections.</summary>
    public GpuDebloatPreferences GpuDebloat { get; set; } = new();

    private static AppSettings? _current;
    public static AppSettings Current => _current ??= Read();

    /// <summary>The file is there but couldn't be read: these are defaults, which must not replace the real settings.</summary>
    private bool _standIn;

    internal static AppSettings Read()
    {
        try { return (Json.LoadStored<AppSettings>(AppPaths.SettingsFile) ?? new AppSettings()).Normalise(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Settings couldn't be read, so this session uses the defaults and doesn't save any", ex);
            return new AppSettings { _standIn = true };
        }
    }

    /// <summary>A file edited by hand can hold null, or a value from nowhere, where a choice is expected.</summary>
    private AppSettings Normalise()
    {
        static string OneOf(string? value, params string[] allowed) => allowed.Contains(value) ? value! : allowed[0];
        StartPage ??= "dashboard";
<<<<<<< HEAD
        OpenGroups = OpenGroups?.Where(g => g != null).Distinct().ToList() ?? [];
=======
        PresentMonPath ??= "";
>>>>>>> claude/amethyst-benchmark-lab-0cfaf9
        Theme = OneOf(Theme, "amethyst", "black");
        GamingMode = OneOf(GamingMode, "auto", "on", "off");
        if (LogDays < 0) LogDays = 0;
        GpuDebloat ??= new();
        GpuDebloat.Preset = OneOf(GpuDebloat.Preset, "recommended", "minimal", "custom");
        GpuDebloat.Custom = GpuDebloat.Custom?.Where(c => c != null).ToList() ?? [];
        return this;
    }

    /// <summary>Saves the preferences. A failure is logged, not thrown: losing one is no reason to stop what the user was doing.</summary>
    public void Save()
    {
        if (_standIn) return;
        try { Json.Save(AppPaths.SettingsFile, this); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Settings couldn't be saved", ex); }
    }
}

public sealed class GpuDebloatPreferences
{
    /// <summary>"recommended", "minimal" or "custom".</summary>
    public string Preset { get; set; } = "recommended";
    /// <summary>Component ids chosen in Custom.</summary>
    public List<string> Custom { get; set; } = [];
    public bool CleanInstall { get; set; }
    public bool DriverOnly { get; set; }
    public bool DisableBackgroundAfterInstall { get; set; } = true;
    public bool OfferRestart { get; set; }
}
