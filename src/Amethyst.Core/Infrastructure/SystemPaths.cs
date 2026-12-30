using System.ComponentModel;

namespace Amethyst.Core.Infrastructure;

/// <summary>
/// Turns a bare program name into a full path before it is started. Windows looks for a bare name in the starting
/// program's own folder first, then in the current folder. For a portable copy in Downloads that means a "schtasks.exe"
/// dropped next to Amethyst would run instead of Windows' own, and with administrator rights when the elevated worker
/// starts it. Here Windows' folders always win and those two places are never searched.
/// </summary>
public static class SystemPaths
{
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>The Explorer shell.</summary>
    public static string Explorer => Path.Combine(Windows, "explorer.exe");

    private static IEnumerable<string> WindowsFolders() =>
        [Environment.SystemDirectory, Windows, Path.Combine(Environment.SystemDirectory, "wbem"), Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0")];

    /// <summary>
    /// The full path of a program given by name only. A path is returned as it is. A name that isn't Windows' own is
    /// looked up in PATH. Throws the same error Windows gives when there is no such program.
    /// </summary>
    public static string Resolve(string program) => Resolve(program, Environment.GetEnvironmentVariable("PATH") ?? "");

    internal static string Resolve(string program, string path)
    {
        if (program.IndexOfAny(['\\', '/', ':']) >= 0) return program;
        var name = Path.HasExtension(program) ? program : program + ".exe";
        // Relative PATH entries depend on the current folder, so they are skipped as well.
        var folders = WindowsFolders().Concat(path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Trim('"')).Where(Path.IsPathFullyQualified));
        return folders.Select(f => Path.Combine(f, name)).FirstOrDefault(File.Exists)
               ?? throw new Win32Exception(2, $"{program} was not found on this PC.");
    }
}
