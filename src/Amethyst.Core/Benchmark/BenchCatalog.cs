namespace Amethyst.Core.Benchmark;

/// <param name="Method">What exactly is done and measured, shown to the user next to the result.</param>
/// <param name="Version">Raised whenever the workload changes, which makes older results incomparable.</param>
/// <param name="Seconds">Default length of one measurement.</param>
/// <param name="NoisePercent">The smallest difference treated as real, however steady the repeats were.</param>
public sealed record BenchTest(string Id, BenchCategory Category, string Title, string Description, string Method, int Version, double Seconds, int Repeats, double NoisePercent, bool Runnable = true)
{
    /// <summary>A long steady run, which isn't repeated by default and may be made much longer.</summary>
    public bool Sustained { get; init; }
    public bool Writes { get; init; }
}

/// <summary>Every test and the built-in profiles.</summary>
public static class BenchCatalog
{
    /// <summary>Version of the suite as a whole, stored with each session. Each test also has its own.</summary>
    public const string SuiteVersion = "1.0";

    public static IReadOnlyList<BenchTest> Tests { get; } =
    [
        new("cpu.single", BenchCategory.Cpu, "Single thread", "Integer and floating-point work on one thread. What most games and programs are limited by.",
            "Integer: sorts 4,096 numbers, sieves primes up to 65,536 and mixes 64-bit values. Floating point: an orbit simulation in double precision and a 64×64 matrix product. Each piece of work has one correct answer, which is checked every time.", 1, 2, 5, 1),
        new("cpu.multi", BenchCategory.Cpu, "All threads", "The same work on every hardware thread at once.",
            "Identical to Single thread, run on all hardware threads started together. Scaling is this rate divided by the single-thread rate measured in the same test.", 1, 2, 5, 1),
        new("cpu.compression", BenchCategory.Cpu, "Compression", "Packs and unpacks generated text, on one thread and on all of them.",
            "4 MB of generated text per thread through the zlib library built into .NET, at its Optimal level, in memory only. What comes out is compared with what went in. Speeds count uncompressed megabytes (1,000,000 bytes).", 1, 2, 5, 1.5),
        new("cpu.memory", BenchCategory.Cpu, "Random memory updates", "Work that waits for caches and memory instead of arithmetic.",
            "Each thread changes random 8-byte values in a 16 MB table of its own. Afterwards the same updates are applied again, which must bring the table back to where it started.", 1, 2, 5, 2),
        new("cpu.sustained", BenchCategory.Cpu, "Sustained load", "All threads for a long time, to see whether the processor slows down as it heats up.",
            "The mixed workload of All threads without a pause, with the rate written down every second. Compares the last fifth of the run with the first tenth. It observes this run only and doesn't prove that a PC is stable.", 1, 60, 1, 2) { Sustained = true },

        new("memory.bandwidth", BenchCategory.Memory, "Bandwidth", "How much data the processor can read, write and copy per second.",
            "One thread per core (16 at most), each on its own part of a buffer at least four times the size of the last-level cache. Reads with 256-bit loads; writes and copies with non-temporal stores, which go past the caches. Copy counts the bytes copied once, although each is read and written. 1 GB is 1,000,000,000 bytes.", 1, 1.5, 5, 1.5),
        new("memory.latency", BenchCategory.Memory, "Latency", "How long one access takes, from the caches out to memory.",
            "Follows a random chain of addresses, one per 64-byte cache line, so no access can start before the last has finished and prefetching can't help. Uses ordinary 4 KB pages, so the figure for memory includes address translation and is higher than tools that use large pages report.", 1, 1, 5, 2),

        new("storage.sequential", BenchCategory.Storage, "Sequential", "Large files: reading and writing 1 MB blocks in order.",
            "1 MB blocks from a temporary file, past Windows' file cache and with write-through, at queue depths 8 and 1. The file holds random data, so drives that compress gain nothing. 1 MB/s is 1,000,000 bytes per second.", 1, 2, 3, 5) { Writes = true },
        new("storage.random", BenchCategory.Storage, "Random 4 KB", "Small scattered reads and writes, what loading programs and Windows mostly does.",
            "4 KB blocks at random places in the temporary file at queue depths 1 and 32, from one thread, past Windows' file cache and with write-through. The latency is the time from asking to being told it's done.", 1, 2, 3, 5) { Writes = true },
        new("storage.blocks", BenchCategory.Storage, "Block sizes and queue depths", "Random reads from 4 KB to 1 MB at queue depths 1, 4 and 16. Writes only the test file itself.",
            "Each combination once per repeat, reading at random places in the temporary file, past Windows' file cache.", 1, 1, 3, 5) { Writes = true },
        new("storage.sustained", BenchCategory.Storage, "Sustained write", "Writes the whole test file in one go, to show where a drive's fast cache runs out. Wears the drive more than the other tests.",
            "Writes random data in order, 1 MB blocks at queue depth 8, until the file has the size you chose. The rate is written down every second. Runs once.", 1, 1, 1, 5) { Writes = true },

        new("gpu.render", BenchCategory.Gpu, "Rendering", "Shading pixels and drawing small triangles.",
            "Direct3D 11, drawn off screen at 1920×1080. Pixels: full-screen passes with 32 rounds of arithmetic and four texture reads per pixel. Triangles: batches of tiny ones. Timed by the graphics card's own clock. It isn't a game and says nothing about frame rates in one.", 1, 2, 5, 1),
        new("gpu.compute", BenchCategory.Gpu, "Compute", "Arithmetic in a compute shader.",
            "Direct3D 11 compute shader with chained single-precision multiply-adds, counted as two operations each. The results are read back and have to be the same every time. A chain can't use every unit of every design, so this is below the peak on the box.", 1, 2, 5, 1),
        new("gpu.memory", BenchCategory.Gpu, "Video memory", "Copying between two places in video memory.",
            "Copies a 128 MB buffer to another with Direct3D 11, timed by the graphics card's own clock. Copy counts the bytes once. Large on-chip caches can raise the figure.", 1, 2, 5, 1.5),
        new("gpu.frames", BenchCategory.Gpu, "Frame pacing", "The same frame over and over, to see how evenly the PC turns them out.",
            "Each frame is a fixed piece of processor work followed by 24 full-screen passes drawn off screen, and is waited for before the next. Gives frame times of this loop, not of a game.", 1, 5, 3, 2),
        new("gpu.sustained", BenchCategory.Gpu, "Sustained load", "Compute work for a long time, to see whether the graphics card slows down as it heats up.",
            "The Compute workload without a pause, with the rate written down every second. Compares the last fifth of the run with the first tenth. It observes this run only and doesn't prove that a PC is stable.", 1, 60, 1, 2) { Sustained = true },

        new("system.tasks", BenchCategory.Responsiveness, "Everyday operations", "Starting a program, handling small files and getting memory.",
            "Starts Windows' command prompt and waits for it to end, 20 times. Creates, writes and deletes 200 files of 4 KB in the temporary folder. Requests and fills 64 MB of memory. Security software is part of what is measured.", 1, 1, 5, 5),
        new("latency.scheduling", BenchCategory.Latency, "Wake-ups and interruptions", "How punctually Windows wakes a thread, and how long a busy one is held up.",
            "Timer: waits 1 ms on a high-resolution timer and notes how late it is. Hand-over: two threads wake each other in turn. Interruptions: one thread reads the clock without pause and notes every gap over 10 µs, which is when Windows, a driver or another program had the core. Drivers' own DPC times aren't visible without administrator rights, so they aren't reported.", 1, 2, 5, 10),
        new("latency.cores", BenchCategory.Latency, "Core to core", "How long a value takes from one core to another.",
            "Two threads, each tied to one hardware thread, pass a number back and forth. Measured from the first hardware thread to each of the others in its group; half a round trip counts.", 1, 0.02, 3, 5),

        new(GameCapture, BenchCategory.Gaming, "Game capture", "Frame times of a real game, recorded while you play.",
            "Time between presented frames. Average FPS is frames divided by time. 1% and 0.1% lows are the average of the slowest 1% and 0.1% of frames, as FPS.", 1, 60, 1, 2, Runnable: false),
    ];

    public const string GameCapture = "gaming.capture";

    public static BenchTest? Find(string id) => Tests.FirstOrDefault(t => t.Id == id);

    private static BenchProfile Built(string id, string name, string description, params BenchStep[] steps) => new() { Id = id, Name = name, Description = description, BuiltIn = true, Steps = [.. steps] };
    private static BenchStep S(string id, int? repeats = null, double? seconds = null, int? mb = null) => new() { TestId = id, Repeats = repeats, Seconds = seconds, SizeMb = mb };

    public static IReadOnlyList<BenchProfile> BuiltIn { get; } =
    [
        Built("quick", "Quick Test", "A short look at the processor, graphics card, memory and system drive.",
            S("cpu.single", 3, 1), S("cpu.multi", 3, 1), S("memory.bandwidth", 3, 1), S("memory.latency", 3, 0.5), S("gpu.render", 3, 1), S("gpu.compute", 3, 1), S("storage.sequential", 3, 1, 512), S("storage.random", 3, 1, 512)),
        Built("gaming", "Gaming Test", "Graphics, the processor work games depend on, and how even frames are. For a real game, record it on the Gaming page.",
            S("gpu.render"), S("gpu.compute"), S("gpu.memory"), S("gpu.frames"), S("cpu.single"), S("cpu.multi"), S("cpu.memory"), S("memory.latency"), S("latency.scheduling")),
        Built("full", "Full System Test", "Every test except the sustained write.",
            [.. Tests.Where(t => t.Runnable && t.Id != "storage.sustained").Select(t => S(t.Id))]),
        Built("observe", "Stability Observation", "Ten minutes of steady load on the processor, then on the graphics card, while temperatures and clocks are recorded. Shows throttling. It can't prove that a PC is stable in the long run.",
            S("cpu.sustained", 1, 600), S("gpu.sustained", 1, 600)),
    ];

    /// <summary>A step with every setting filled in and within sane limits.</summary>
    public static BenchStep Clamp(BenchStep step)
    {
        var t = Find(step.TestId) ?? throw new ArgumentException($"Unknown test '{step.TestId}'.");
        var s = step.Copy();
        s.Repeats = t.Sustained || t.Id == "storage.sustained" ? 1 : Math.Clamp(step.Repeats ?? t.Repeats, 1, 20);
        var seconds = step.Seconds is { } x && double.IsFinite(x) ? x : t.Seconds;
        s.Seconds = t.Sustained ? Math.Clamp(seconds, 20, 3600) : Math.Clamp(seconds, Math.Min(t.Seconds, 0.5), 30);
        if (t.Category == BenchCategory.Storage) s.SizeMb = Math.Clamp(step.SizeMb ?? (t.Id == "storage.sustained" ? 8192 : 1024), 256, 65536);
        return s;
    }

    /// <summary>Roughly how long a step takes, including warming up and the pause after it.</summary>
    public static double EstimateSeconds(BenchStep step)
    {
        var s = Clamp(step);
        double repeats = s.Repeats!.Value, seconds = s.Seconds!.Value;
        return BenchRunner.PauseSeconds + 2 + s.TestId switch
        {
            "cpu.single" => repeats * seconds * 2,
            "cpu.multi" => repeats * seconds * 2 + seconds * 2,
            "cpu.compression" => repeats * seconds * 4,
            "cpu.memory" => repeats * seconds * 2,
            "memory.bandwidth" => repeats * seconds * 3,
            "memory.latency" => repeats * seconds * 4,
            "storage.sequential" or "storage.random" => repeats * seconds * 4 + s.SizeMb!.Value / 1000.0,
            "storage.blocks" => repeats * seconds * 15 + s.SizeMb!.Value / 1000.0,
            "storage.sustained" => s.SizeMb!.Value / 1000.0,
            "gpu.render" or "latency.scheduling" => repeats * seconds * 2,
            "system.tasks" => repeats * 2,
            "latency.cores" => repeats * seconds * Environment.ProcessorCount,
            _ => repeats * seconds,
        };
    }

    public static string CategoryTitle(BenchCategory c) => c switch { BenchCategory.Cpu => "Processor", BenchCategory.Gpu => "Graphics", BenchCategory.Responsiveness => "Responsiveness", _ => c.ToString() };
}
