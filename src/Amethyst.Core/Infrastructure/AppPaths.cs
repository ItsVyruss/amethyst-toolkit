namespace Amethyst.Core.Infrastructure;

/// <summary>
/// Resolves where the app keeps its data. Portable builds (a "portable.txt" file next to the exe)
/// keep everything in a "Data" folder beside the exe; installed builds use %LOCALAPPDATA%\AmethystToolkit.
/// Nothing is ever written to the install folder except by the updater.
/// </summary>
public static class AppPaths
{
    private static string? _dataRoot;

    public static string ExeDirectory => AppContext.BaseDirectory;

    public static string? ExePath => Environment.ProcessPath;

    public static bool IsPortable => File.Exists(Path.Combine(ExeDirectory, "portable.txt"));

    /// <summary>Installed builds sit next to the Inno Setup uninstaller.</summary>
    public static bool IsInstalled => !IsPortable && File.Exists(Path.Combine(ExeDirectory, "unins000.exe"));

    public static string DataRoot
    {
        get
        {
            if (_dataRoot != null) return _dataRoot;
            var overrideDir = Environment.GetEnvironmentVariable("AMETHYST_DATA_DIR");
            _dataRoot = !string.IsNullOrWhiteSpace(overrideDir)
                ? overrideDir
                : IsPortable
                    ? Path.Combine(ExeDirectory, "Data")
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmethystToolkit");
            Directory.CreateDirectory(_dataRoot);
            return _dataRoot;
        }
    }

    /// <summary>Used by tests and the elevated worker to point at a specific data folder.</summary>
    public static void OverrideDataRoot(string path)
    {
        Directory.CreateDirectory(path);
        _dataRoot = path;
    }

    public static string Sub(params string[] parts)
    {
        var path = Path.Combine([DataRoot, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    public static string Logs => Sub("logs");
    public static string Backups => Sub("backups");
    public static string NvidiaImported => Sub("nvidia", "imported");
    public static string NvidiaBackups => Sub("nvidia", "backups");
    public static string Playbooks => Sub("playbooks");
    public static string UpdateStaging => Sub("updates");
    public static string Jobs => Sub("jobs");
    public static string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public static string HistoryFile => Path.Combine(DataRoot, "history.jsonl");
}
