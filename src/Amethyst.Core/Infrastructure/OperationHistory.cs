using System.Text.Json;

namespace Amethyst.Core.Infrastructure;

public enum OperationOutcome { Success, Partial, Failed, Cancelled }

public sealed record OperationRecord(DateTime Time, string Area, string Title, OperationOutcome Outcome, string? Detail = null);

/// <summary>Append-only record of what the app changed, shown on the dashboard.</summary>
public static class OperationHistory
{
    private static readonly object Gate = new();

    public static void Add(string area, string title, OperationOutcome outcome, string? detail = null)
    {
        var record = new OperationRecord(DateTime.Now, area, title, outcome, detail);
        Log.Info($"[{area}] {title}: {outcome}{(detail == null ? "" : " - " + detail)}");
        try
        {
            var line = JsonSerializer.Serialize(record, Json.Compact);
            lock (Gate) Log.AppendShared(AppPaths.HistoryFile, line + Environment.NewLine);
        }
        catch (Exception ex)
        {
            Log.Error("Could not write history", ex);
        }
    }

    public static IReadOnlyList<OperationRecord> Recent(int count = 20)
    {
        try
        {
            string? text;
            lock (Gate) text = Json.ReadText(AppPaths.HistoryFile); // the elevated worker may be adding to it
            if (text == null) return [];
            return text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).AsEnumerable().Reverse()
                .Select(l => { try { return JsonSerializer.Deserialize<OperationRecord>(l, Json.Options); } catch { return null; } })
                .Where(r => r != null)
                .Take(count)
                .ToList()!;
        }
        catch (Exception ex)
        {
            Log.Error("Could not read history", ex);
            return [];
        }
    }
}
