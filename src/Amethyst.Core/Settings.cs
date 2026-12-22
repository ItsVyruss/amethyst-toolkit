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
    /// <summary>Sidebar shows icons only.</summary>
    public bool SidebarCollapsed { get; set; }
    /// <summary>The Playbook's categories are listed in the sidebar.</summary>
    public bool PlaybookExpanded { get; set; } = true;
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
    public static AppSettings Current => _current ??= Json.Load<AppSettings>(AppPaths.SettingsFile) ?? new AppSettings();

    public void Save() => Json.Save(AppPaths.SettingsFile, this);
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
