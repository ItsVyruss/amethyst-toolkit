using System.Text;

namespace Amethyst.Core.Infrastructure;

/// <summary>Plain-text daily log files in the data folder. Thread-safe, never throws.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static readonly Encoding NoBom = new UTF8Encoding(false);

    public static string CurrentFile => Path.Combine(AppPaths.Logs, $"amethyst-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex == null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");

    private static void Write(string level, string message)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [{Environment.ProcessId}] {message}{Environment.NewLine}";
            lock (Gate) AppendShared(CurrentFile, line);
        }
        catch
        {
            // Logging must never take the app down.
        }
    }

    /// <summary>
    /// Appends a line to a file that another Amethyst process (the elevated worker) may be writing at the same
    /// moment: a sharing violation is retried briefly instead of the line being lost.
    /// </summary>
    internal static void AppendShared(string path, string text)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.AppendAllText(path, text, NoBom);
                return;
            }
            catch (IOException ex) when (attempt < 10 && ex is not DirectoryNotFoundException)
            {
                Thread.Sleep(15 + attempt * 10);
            }
        }
    }
}
