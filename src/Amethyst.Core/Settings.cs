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

    private static AppSettings? _current;
    public static AppSettings Current => _current ??= Json.Load<AppSettings>(AppPaths.SettingsFile) ?? new AppSettings();

    public void Save() => Json.Save(AppPaths.SettingsFile, this);
}
