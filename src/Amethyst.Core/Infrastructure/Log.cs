using System.Text;

namespace Amethyst.Core.Infrastructure;

/// <summary>Plain-text daily log files in the data folder. Thread-safe, never throws.</summary>
public static class Log
{
    private static readonly object Gate = new();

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
            lock (Gate) File.AppendAllText(CurrentFile, line, Encoding.UTF8);
        }
        catch
        {
            // Logging must never take the app down.
        }
    }
}
