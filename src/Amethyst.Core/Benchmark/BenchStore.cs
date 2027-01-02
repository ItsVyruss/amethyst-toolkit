using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Benchmark;

/// <summary>Saved sessions, frame captures and the user's own profiles, in the data folder. Nothing leaves this PC.</summary>
public static class BenchStore
{
    private const long MaxImportBytes = 64L << 20;

    private static string Sessions => AppPaths.Sub("benchmarks", "sessions");
    private static string Frames => AppPaths.Sub("benchmarks", "frames");
    public static string Captures => AppPaths.Sub("benchmarks", "captures");
    private static string ProfilesFile => Path.Combine(AppPaths.Sub("benchmarks"), "profiles.json");
    private static string ExperimentsFile => Path.Combine(AppPaths.Sub("benchmarks"), "comparisons.json");

    public static string NewId() => $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";

    /// <summary>Ids end up in file names, so only what <see cref="NewId"/> makes is accepted.</summary>
    private static string FileFor(string folder, string id) =>
        id.Length is > 0 and < 80 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? Path.Combine(folder, id + ".json") : throw new ArgumentException("Invalid benchmark id.");

    /// <param name="running">The session being measured now. Any other one that says it's running was cut off.</param>
    public static List<BenchSession> All(string? running = null)
    {
        var list = new List<BenchSession>();
        foreach (var f in Directory.EnumerateFiles(Sessions, "*.json"))
        {
            // The file's name is what deleting goes by, so a session that claims another id isn't shown under it.
            if (Json.Load<BenchSession>(f) is not { } s || s.Id != Path.GetFileNameWithoutExtension(f)) continue;
            if (s.Status == SessionStatus.Running && s.Id != running) s.Status = SessionStatus.Interrupted;
            list.Add(s);
        }
        return list.OrderByDescending(s => s.Started).ToList();
    }

    public static void Save(BenchSession s) => Json.Save(FileFor(Sessions, s.Id), s);

    public static void Delete(string id)
    {
        var file = FileFor(Sessions, id);
        var frames = Json.Load<BenchSession>(file)?.Results.Select(r => r.FramesFile).OfType<string>().ToList() ?? [];
        File.Delete(file);
        foreach (var f in frames)
            try { File.Delete(FileFor(Frames, f)); } catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { Log.Warn("Frame times: " + ex.Message); }
    }

    public static void SetNotes(string id, string name, string notes)
    {
        var file = FileFor(Sessions, id);
        using var _ = Json.Hold(file);
        if (Json.LoadStored<BenchSession>(file) is not { } s) return;
        (s.Name, s.Notes) = (name, notes);
        Json.Save(file, s);
    }

    private sealed record FrameFile(float[] Ms);

    public static string SaveFrames(IReadOnlyList<double> ms)
    {
        var id = NewId();
        Json.Save(FileFor(Frames, id), new FrameFile(ms.Select(x => (float)Math.Round(x, 4)).ToArray()));
        return id;
    }

    public static double[]? LoadFrames(string id)
    {
        try { return Json.Load<FrameFile>(FileFor(Frames, id))?.Ms.Select(x => (double)x).ToArray(); }
        catch (ArgumentException) { return null; }
    }

    // ---------- Profiles ----------

    public static List<BenchProfile> CustomProfiles() => (Json.Load<List<BenchProfile>>(ProfilesFile) ?? []).Select(Clean).Where(p => p.Id.Length > 0 && p.Steps.Count > 0).ToList();

    public static void SaveProfile(BenchProfile p) => EditProfiles(list => { list.RemoveAll(x => x.Id == p.Id); list.Add(Clean(p)); });
    public static void DeleteProfile(string id) => EditProfiles(list => list.RemoveAll(x => x.Id == id));

    private static void EditProfiles(Action<List<BenchProfile>> edit)
    {
        using var _ = Json.Hold(ProfilesFile);
        var list = Json.LoadStored<List<BenchProfile>>(ProfilesFile) ?? [];
        edit(list);
        Json.Save(ProfilesFile, list);
    }

    /// <summary>Drops tests this version doesn't know and brings settings into range, so an edited file can't ask for an absurd run.</summary>
    internal static BenchProfile Clean(BenchProfile p)
    {
        p.BuiltIn = false;
        p.Steps = p.Steps.Where(s => BenchCatalog.Find(s.TestId) is { Runnable: true }).Take(40).Select(BenchCatalog.Clamp).ToList();
        return p;
    }

    // ---------- Before and after ----------

    public static List<BenchExperiment> Experiments() => (Json.Load<List<BenchExperiment>>(ExperimentsFile) ?? []).OrderByDescending(e => e.Created).ToList();

    public static void SaveExperiment(BenchExperiment e) => EditExperiments(list => { list.RemoveAll(x => x.Id == e.Id); list.Add(e); });
    public static void DeleteExperiment(string id) => EditExperiments(list => list.RemoveAll(x => x.Id == id));

    /// <summary>Adds a finished session to one side. Read again first, as the comparison may have been edited while it ran.</summary>
    public static void AddToExperiment(string id, string session, bool after) => EditExperiments(list =>
    {
        if (list.FirstOrDefault(e => e.Id == id) is { } e) (after ? e.After : e.Before).Add(session);
    });

    private static void EditExperiments(Action<List<BenchExperiment>> edit)
    {
        using var _ = Json.Hold(ExperimentsFile);
        var list = Json.LoadStored<List<BenchExperiment>>(ExperimentsFile) ?? [];
        edit(list);
        Json.Save(ExperimentsFile, list);
    }

    // ---------- Import ----------

    /// <summary>
    /// Reads a session exported by Amethyst, from this PC or another. It gets a new id, so it can't replace one that is there,
    /// and is marked as imported. Throws <see cref="InvalidDataException"/> for anything else.
    /// </summary>
    public static BenchSession Import(string path)
    {
        if (new FileInfo(path).Length > MaxImportBytes) throw new InvalidDataException("The file is too large to be a benchmark session.");
        BenchSession? s;
        try { s = JsonSerializer.Deserialize<BenchSession>(File.ReadAllText(path), Json.Options); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { throw new InvalidDataException("This isn't a benchmark session exported by Amethyst."); }
        // "x": null in a file would otherwise surface much later, as a crash on a page.
        if (s is not { Schema: 1, Results: not null, Hardware: { Gpus: not null, Storage: not null }, Environment: { GpuDrivers: not null, Displays: not null }, Preflight: not null, Optimizations: not null, Readings: not null }
            || s.BenchVersion is not { Length: > 0 } || s.Results.Count == 0
            || s.Results.Any(r => r is not { TestId.Length: > 0, Title: not null, Message: not null, Config: not null, Details: not null, Metrics: not null, Series: not null, Sensors: not null }
                                  || r.Metrics.Any(m => m is not { Key: not null, Label: not null, Unit: not null, Samples.Count: > 0 }) || r.Series.Any(x => x?.X == null || x.Y == null || x.X.Count != x.Y.Count || x.Labels != null && x.Labels.Count != x.X.Count)))
            throw new InvalidDataException("This isn't a complete benchmark session exported by Amethyst.");
        s.Id = NewId();
        s.Origin = "imported";
        s.Name ??= ""; s.Notes ??= ""; s.ProfileName ??= ""; s.ProfileId ??= ""; s.AppVersion ??= "";
        if (s.Status == SessionStatus.Running) s.Status = SessionStatus.Interrupted;
        foreach (var r in s.Results) r.FramesFile = null; // names a file on the other PC
        Save(s);
        return s;
    }
}

/// <summary>A before-and-after comparison in progress. Saved, so it carries on after a restart of the PC.</summary>
public sealed class BenchExperiment
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime Created { get; set; }
    /// <summary>The same steps for every run on both sides. A copy, so editing a profile later can't change them.</summary>
    public string ProfileName { get; set; } = "";
    public List<BenchStep> Steps { get; set; } = [];
    /// <summary>Sessions to take on each side.</summary>
    public int RunsPerSide { get; set; } = 3;
    public List<string> Before { get; set; } = [];
    public List<string> After { get; set; } = [];
}
