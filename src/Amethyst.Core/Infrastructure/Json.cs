using System.Text.Json;
using System.Text.Json.Serialization;

namespace Amethyst.Core.Infrastructure;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static readonly JsonSerializerOptions Compact = new(Options) { WriteIndented = false };

    /// <summary>
    /// Reads a JSON file, or null when it doesn't exist or can't be read. To show something only: code that saves the
    /// file again, or decides from it what to put back, uses <see cref="LoadStored{T}"/>. A file that can't be parsed
    /// is first copied aside as "name.corrupt-yyyyMMdd-HHmmss" (once per distinct content), because callers
    /// treat null as "nothing stored yet" and their next save would otherwise replace it, losing the data
    /// for good.
    /// </summary>
    public static T? Load<T>(string path) where T : class
    {
        try
        {
            return LoadStored<T>(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Could not read {path}", ex);
            return null;
        }
    }

    /// <summary>
    /// As <see cref="Load{T}"/>, but a file that is there and can't be read (held by a virus scanner or a backup
    /// program, or closed to this account) is an error instead of "nothing stored". Otherwise saving would replace the
    /// backups in it with an empty list, and undoing would wrongly find no backup.
    /// </summary>
    public static T? LoadStored<T>(string path) where T : class
    {
        if (ReadText(path) is not { } text) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(text, Options);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not parse {path}", ex);
            PreserveCorrupt(path, text);
            return null;
        }
    }

    /// <summary>
    /// Holds a file for a read, change and save, so that the app and its elevated worker, which are separate processes,
    /// can't both start from the same content and lose one another's change. Waits for up to ten seconds.
    /// </summary>
    public static IDisposable Hold(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var started = Environment.TickCount64;
        while (true)
        {
            // Closing it, which Windows also does when the process ends in any way, deletes it and lets the next one in.
            try { return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (Exception ex) when (ex is IOException && Environment.TickCount64 - started < 10_000 || ex is UnauthorizedAccessException && Environment.TickCount64 - started < 1_000) { Thread.Sleep(20); }
        }
    }

    /// <summary>
    /// The file's text, or null when there is no such file. Sharing is as wide as possible and a file someone else holds
    /// for a moment is tried again for about a second.
    /// </summary>
    internal static string? ReadText(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (IOException) when (attempt < 8) { Thread.Sleep(15 + attempt * 30); }
        }
    }

    private static void PreserveCorrupt(string path, string text)
    {
        try
        {
            var dir = Path.GetDirectoryName(path)!;
            var name = Path.GetFileName(path);
            // Don't pile up copies of the same broken file on every read.
            foreach (var existing in Directory.EnumerateFiles(dir, name + ".corrupt-*"))
                if (File.ReadAllText(existing) == text) return;
            var copy = Path.Combine(dir, $"{name}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}");
            File.WriteAllText(copy, text);
            Log.Warn($"Kept a copy of the unreadable file as {copy}");
        }
        catch (Exception ex)
        {
            Log.Error($"Could not keep a copy of {path}", ex);
        }
    }

    /// <summary>
    /// Writes atomically (temp file + replace) so a crash never leaves a half-written file. The temp name is
    /// unique, so the app and its elevated worker can't collide on it.
    /// </summary>
    /// <param name="durable">Also makes sure the data is on the disk before the old file is replaced. Without that, a
    /// power cut right after the replace can leave an empty file. Off only for files nobody would miss.</param>
    public static void Save<T>(string path, T value, bool durable = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, Options);
                stream.Flush(flushToDisk: durable);
            }
            for (var attempt = 0; ; attempt++)
            {
                try { File.Move(tmp, path, overwrite: true); break; }
                // Someone is reading the old file at this moment.
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 8) { Thread.Sleep(15 + attempt * 30); }
            }
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
        }
    }
}
