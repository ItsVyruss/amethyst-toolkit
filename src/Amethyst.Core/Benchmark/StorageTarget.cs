using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;
using Microsoft.Win32.SafeHandles;

namespace Amethyst.Core.Benchmark;

/// <summary>One run of reads or writes.</summary>
/// <param name="MaxBytes">Stops after this much even if there is time left. Always set for writes, to spare the drive.</param>
public sealed record StoragePass(bool Write, bool Random, int BlockBytes, int QueueDepth, double Seconds, long MaxBytes = long.MaxValue, int Seed = 1);

public sealed record StoragePassResult(long Bytes, long Operations, double Seconds, LatencyHistogram Latency)
{
    public double MegabytesPerSecond => Bytes / 1e6 / Seconds;
    public double OperationsPerSecond => Operations / Seconds;
}

/// <summary>Something storage tests run on: a temporary file, or in the tests a made-up drive.</summary>
public interface IStorageTarget : IDisposable
{
    /// <summary>Writes the whole file once with random data, so reads find real data and not holes.</summary>
    /// <param name="progress">Bytes written so far, about once a second.</param>
    StoragePassResult Fill(Action<long, double>? progress, CancellationToken ct);
    StoragePassResult Run(StoragePass pass, CancellationToken ct);
}

/// <summary>Where test files may go, and whether a test may run there. Decides only; touches no file.</summary>
public static class StorageSafety
{
    public const string FolderName = "AmethystBenchmark", FilePrefix = "amethyst-bench-";

    /// <summary>What has to stay free on the drive besides the test file.</summary>
    public static long Reserve(long total) => Math.Max(2L << 30, total / 20);

    /// <summary>Null when it may run, otherwise why not.</summary>
    public static string? Refuse(long fileBytes, long free, long total, bool writable, SystemInfo.DiskHealth? health)
    {
        if (!writable) return "The drive is read-only.";
        if (health == SystemInfo.DiskHealth.Failing) return "The drive reports that it is failing. Testing would put more strain on it. Back up your files first.";
        return free - fileBytes < Reserve(total) ? $"Not enough free space: the test file needs {Size(fileBytes)} and {Size(Reserve(total))} has to stay free, but only {Size(free)} is." : null;
    }

    private static string Size(long b) => $"{b / 1073741824.0:0.#} GB";

    /// <summary>The most a step can write, including the file itself. Shown before it starts.</summary>
    public static long MostWritten(BenchStep step)
    {
        var s = BenchCatalog.Clamp(step);
        if (s.SizeMb is not { } mb) return 0;
        var file = (long)mb << 20;
        return file + s.TestId switch { "storage.sequential" or "storage.random" => 2 * WriteLimit(file) * s.Repeats!.Value, _ => 0 };
    }

    /// <summary>The most one write measurement may write.</summary>
    public static long WriteLimit(long file) => file / 2;

    /// <summary>Only files this test names itself are ever deleted.</summary>
    public static bool IsOurs(string path) =>
        Path.GetFileName(Path.GetDirectoryName(path)) == FolderName && Path.GetFileName(path) is var n && n.StartsWith(FilePrefix, StringComparison.Ordinal) && n.EndsWith(".tmp", StringComparison.Ordinal)
        && Guid.TryParseExact(n[FilePrefix.Length..^4], "N", out _);
}

/// <summary>
/// A temporary file, read and written past Windows' file cache with several operations under way at once (overlapped I/O on a
/// completion port). It's always a new file with a name of its own, never an existing one, and Windows deletes it when the handle closes,
/// even if the program crashes or is ended.
/// </summary>
public sealed unsafe class TestFile : IStorageTarget
{
    private const int Alignment = 4096, FillBlock = 1 << 20;
    private readonly long _size;
    private readonly string _folder;
    private readonly SafeFileHandle _file;
    private readonly IntPtr _port;
    private readonly byte* _data;
    private const int DataBytes = 16 << 20;

    public string Path { get; }

    public TestFile(string folder, long size)
    {
        if (size < FillBlock || size % FillBlock != 0) throw new ArgumentException("The size must be whole megabytes.");
        (_folder, _size) = (folder, size);
        Directory.CreateDirectory(folder);
        // A link here would lead the test file to a different place than the one that was checked.
        var attributes = File.GetAttributes(folder);
        if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException($"{folder} is a link to another place. Remove it to run storage tests.");
        if ((attributes & (FileAttributes.Compressed | FileAttributes.Encrypted)) != 0) throw new IOException($"{folder} is compressed or encrypted by Windows, which would be measured instead of the drive.");
        RemoveLeftovers(folder);
        Path = System.IO.Path.Combine(folder, $"{StorageSafety.FilePrefix}{Guid.NewGuid():N}.tmp");
        const uint read = 0x80000000, write = 0x40000000, delete = 0x10000, createNew = 1, noBuffering = 0x20000000, overlapped = 0x40000000, deleteOnClose = 0x04000000, writeThrough = 0x80000000;
        _file = CreateFileW(Path, read | write | delete, 0, IntPtr.Zero, createNew, noBuffering | overlapped | deleteOnClose | writeThrough, IntPtr.Zero);
        if (_file.IsInvalid) throw new IOException($"The test file couldn't be created in {folder}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
        try
        {
            _port = CreateIoCompletionPort(_file, IntPtr.Zero, 0, 1);
            if (_port == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!SetFileInformationByHandle(_file, 6, ref size, 8) || !SetFileInformationByHandle(_file, 5, ref size, 8)) throw new Win32Exception(Marshal.GetLastWin32Error()); // end of file, allocation
            _data = (byte*)NativeMemory.AlignedAlloc(DataBytes, Alignment);
            new Random(1).NextBytes(new Span<byte>(_data, DataBytes)); // random, so drives that compress gain nothing
        }
        catch { Dispose(); throw; }
    }

    /// <summary>Test files left by a power cut. Nothing else in the folder is touched.</summary>
    internal static void RemoveLeftovers(string folder)
    {
        foreach (var f in Directory.EnumerateFiles(folder))
            if (StorageSafety.IsOurs(f))
                try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Old test file: " + ex.Message); }
    }

    public StoragePassResult Fill(Action<long, double>? progress, CancellationToken ct) => Go(new(true, false, FillBlock, 8, double.MaxValue, _size), progress, ct);
    public StoragePassResult Run(StoragePass pass, CancellationToken ct) => Go(pass, null, ct);

    private StoragePassResult Go(StoragePass pass, Action<long, double>? progress, CancellationToken ct)
    {
        var (block, depth) = (pass.BlockBytes, pass.QueueDepth);
        if (block < Alignment || block % Alignment != 0 || block > FillBlock || depth is < 1 or > 256) throw new ArgumentException("Unsupported block size or queue depth.");
        var blocks = _size / block;
        var random = new Random(pass.Seed);
        var histogram = new LatencyHistogram();
        var requests = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)(depth * sizeof(NativeOverlapped)));
        var memory = (byte*)NativeMemory.AlignedAlloc((nuint)((long)depth * block), Alignment);
        var issued = new long[depth];
        var done = stackalloc Entry[64];
        long next = 0, sent = 0, bytes = 0, operations = 0;
        int active = 0, error = 0;
        var start = Stopwatch.GetTimestamp();
        var lastReport = start;
        var end = start;
        void Issue(int slot)
        {
            var at = (pass.Random ? random.NextInt64(blocks) : next++ % blocks) * block;
            var o = requests + slot;
            *o = default;
            o->OffsetLow = (int)at;
            o->OffsetHigh = (int)(at >> 32);
            // Writes take a different piece of the random data each time, so that drives can't recognise a repeated block.
            var buffer = pass.Write ? _data + (at / Alignment * 31 + sent / Alignment * 7) * Alignment % (DataBytes - block) : memory + (long)slot * block;
            issued[slot] = Stopwatch.GetTimestamp();
            var ok = pass.Write ? WriteFile(_file, buffer, (uint)block, null, o) : ReadFile(_file, buffer, (uint)block, null, o);
            if (!ok && Marshal.GetLastWin32Error() is var e && e != 997) { error = e; return; } // ERROR_IO_PENDING
            active++;
            sent += block;
        }
        try
        {
            var limit = Math.Min(pass.MaxBytes, pass.Write ? Math.Max(_size, block) : long.MaxValue); // a write pass never goes over the file more than once
            bool More() => error == 0 && !ct.IsCancellationRequested && sent < limit && (Stopwatch.GetElapsedTime(start).TotalSeconds < pass.Seconds || sent == 0);
            for (var i = 0; i < depth && More(); i++) Issue(i);
            while (active > 0)
            {
                if (!GetQueuedCompletionStatusEx(_port, done, 64, out var count, 30_000, false))
                {
                    var e = Marshal.GetLastWin32Error();
                    if (error == 0) error = e == 258 ? 121 : e; // a timeout is reported as "the semaphore timeout period has expired"
                    CancelIoEx(_file, null);
                    // The drive still owns the memory until every operation is finished, so there is no leaving before that.
                    continue;
                }
                var now = Stopwatch.GetTimestamp();
                for (var i = 0; i < count; i++)
                {
                    var slot = (int)(done[i].Overlapped - requests);
                    active--;
                    if (done[i].Overlapped->InternalLow != 0 || done[i].Bytes != block) { if (error == 0) error = 1117; } // ERROR_IO_DEVICE
                    else
                    {
                        histogram.Add(Stopwatch.GetElapsedTime(issued[slot], now).TotalMicroseconds);
                        bytes += block;
                        operations++;
                        end = now;
                    }
                    if (More()) Issue(slot);
                }
                if (progress != null && Stopwatch.GetElapsedTime(lastReport, now).TotalSeconds >= 1) { lastReport = now; progress(bytes, Stopwatch.GetElapsedTime(start, now).TotalSeconds); }
            }
        }
        finally
        {
            NativeMemory.Free(requests);
            NativeMemory.AlignedFree(memory);
        }
        ct.ThrowIfCancellationRequested();
        if (error != 0) throw new IOException($"{(pass.Write ? "Writing to" : "Reading")} the test file failed: {new Win32Exception(error).Message}");
        return new(bytes, operations, Stopwatch.GetElapsedTime(start, end).TotalSeconds, histogram);
    }

    public void Dispose()
    {
        _file.Dispose(); // deletes the file
        if (_port != IntPtr.Zero) CloseHandle(_port);
        NativeMemory.AlignedFree(_data);
        try { if (!Directory.EnumerateFileSystemEntries(_folder).Any()) Directory.Delete(_folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Entry { public nuint Key; public NativeOverlapped* Overlapped; public nuint Internal; public uint Bytes; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateIoCompletionPort(SafeFileHandle file, IntPtr port, nuint key, uint threads);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetQueuedCompletionStatusEx(IntPtr port, Entry* entries, uint count, out uint removed, uint ms, [MarshalAs(UnmanagedType.Bool)] bool alertable);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(SafeFileHandle file, byte* buffer, uint bytes, uint* read, NativeOverlapped* overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(SafeFileHandle file, byte* buffer, uint bytes, uint* written, NativeOverlapped* overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(SafeFileHandle file, NativeOverlapped* overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref long value, uint size);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
