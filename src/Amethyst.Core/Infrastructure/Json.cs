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
    /// Reads a JSON file, or null when it doesn't exist or can't be read. A file that exists but can't be parsed
    /// is first copied aside as "name.corrupt-yyyyMMdd-HHmmss" (once per distinct content), because callers
    /// treat null as "nothing stored yet" and their next save would otherwise replace it, losing the data
    /// for good.
    /// </summary>
    public static T? Load<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not read {path}", ex);
            return null;
        }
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
    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
        }
    }
}
