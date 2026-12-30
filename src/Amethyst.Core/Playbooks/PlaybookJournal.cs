using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Playbooks;

/// <summary>
/// What a playbook run has done so far, on disk while it runs: one line per original value and per finished action. A run
/// makes hundreds of changes and is saved as a whole at its end, so without this a crash or power cut halfway would lose
/// every original value. When the run finishes, the journal is deleted; one that is left behind becomes a run marked
/// as interrupted, which can be rolled back like any other.
/// </summary>
internal sealed class PlaybookJournal : IDisposable
{
    private sealed class Line
    {
        public PlaybookRun? Run { get; set; }
        public RollbackItem? Undo { get; set; }
        public ActionRunResult? Action { get; set; }
    }

    private readonly string _path;
    private FileStream? _stream;

    private PlaybookJournal(string path)
    {
        _path = path;
        // Others may read it, but only this process can hold it for writing: that is how an unfinished run is told
        // from one that is still going.
        _stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    }

    private static string PathFor(string playbookId, string runId) => Path.Combine(PlaybookLibrary.RunsDir(playbookId), runId + ".journal");

    /// <summary>Throws when it can't be written: a run whose originals can't be kept must not start.</summary>
    public static PlaybookJournal Begin(PlaybookRun run)
    {
        var j = new PlaybookJournal(PathFor(run.PlaybookId, run.RunId));
        j.Write(new Line { Run = run });
        return j;
    }

    public void Add(RollbackItem undo) => Write(new Line { Undo = undo }, toDisk: true);
    public void Add(ActionRunResult action) => Write(new Line { Action = action });

    /// <param name="toDisk">Survives a power cut, not only a crash. About 1 ms on an SSD, so just for what must be there before a change is made.</param>
    private void Write(Line line, bool toDisk = false)
    {
        if (_stream == null) return;
        JsonSerializer.Serialize(_stream, line, Json.Compact);
        _stream.WriteByte((byte)'\n');
        _stream.Flush(flushToDisk: toDisk);
    }

    /// <summary>The run itself is saved, so this isn't needed any more.</summary>
    public void Complete()
    {
        Dispose();
        try { File.Delete(_path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Journal {_path}: {ex.Message}"); }
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }

    /// <summary>Turns journals of runs that never finished into runs. Those still being written are left alone.</summary>
    public static void Recover(string playbookId)
    {
        foreach (var path in Directory.EnumerateFiles(PlaybookLibrary.RunsDir(playbookId), "*.journal"))
        {
            try
            {
                var saved = Path.ChangeExtension(path, ".json");
                if (!File.Exists(saved))
                {
                    string text;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    using (var reader = new StreamReader(stream)) text = reader.ReadToEnd();
                    if (Parse(text) is { } run)
                    {
                        run.Finished = File.GetLastWriteTime(path);
                        run.Interrupted = true;
                        run.Error = "Interrupted: Amethyst or Windows stopped before this run finished. Everything it had changed until then is recorded and can be rolled back.";
                        Json.Save(saved, run);
                        Log.Warn($"Playbook run {run.RunId} was interrupted after {run.Actions.Count} actions; recovered {run.Rollback.Count} original value(s)");
                    }
                }
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* still running, in this process or another */ }
        }
    }

    /// <summary>Null when not even the first line is complete, in which case nothing had been changed yet.</summary>
    internal static PlaybookRun? Parse(string text)
    {
        PlaybookRun? run = null;
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            Line? l;
            try { l = JsonSerializer.Deserialize<Line>(line, Json.Options); }
            catch (JsonException) { break; } // cut off in the middle of writing it
            if (l?.Run != null) run = l.Run;
            if (run == null) return null;
            if (l?.Undo != null) run.Rollback.Add(l.Undo);
            if (l?.Action != null) run.Actions.Add(l.Action);
        }
        return run;
    }
}

/// <summary>A run's original values. Each goes to the journal as it is added, which is before the change it belongs to.</summary>
internal sealed class RollbackLog(List<RollbackItem> items, PlaybookJournal? journal)
{
    /// <summary>
    /// Records what a change is about to replace and then makes it. When the change is refused and so nothing happened,
    /// the record is dropped again. (It stays in the journal; putting back a value that never changed does no harm.)
    /// </summary>
    public T Around<T>(RollbackItem undo, Func<T> change)
    {
        Add(undo);
        try { return change(); }
        catch { items.Remove(undo); throw; }
    }

    public async Task<T> AroundAsync<T>(RollbackItem undo, Func<Task<T>> change)
    {
        Add(undo);
        try { return await change(); }
        // Stopped from outside, so nobody knows whether it happened: the record stays.
        catch (Exception ex) when (ex is not (OperationCanceledException or TimeoutException)) { items.Remove(undo); throw; }
    }

    public void Add(RollbackItem undo)
    {
        try { journal?.Add(undo); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new JournalException(ex); }
        items.Add(undo);
    }
}

/// <summary>The original values can't be recorded any more (a full disk, say), so the run must not go on.</summary>
internal sealed class JournalException(Exception inner) : Exception("Stopped: the original values couldn't be recorded, so nothing more was changed. " + inner.Message, inner);
