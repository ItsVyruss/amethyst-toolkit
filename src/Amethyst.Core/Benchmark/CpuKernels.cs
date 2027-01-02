using System.Numerics;
using System.Runtime.CompilerServices;

namespace Amethyst.Core.Benchmark;

/// <summary>
/// The processor workloads. Each unit does the same work every time and returns a checksum, so a wrong answer is noticed and the
/// compiler can't leave the work out. Compiled fully optimised from the start: otherwise .NET would first run a slow version and
/// swap it in the middle of a measurement.
/// </summary>
internal sealed class CpuKernels
{
    private const int SortCount = 4096, SieveSize = 65536, MatrixSize = 64, OrbitSteps = 400;
    private readonly uint[] _numbers = new uint[SortCount];
    private readonly bool[] _composite = new bool[SieveSize + 1];
    private readonly double[] _a = new double[MatrixSize * MatrixSize], _b = new double[MatrixSize * MatrixSize], _c = new double[MatrixSize * MatrixSize];
    private readonly double[] _bodies = new double[5 * 7];

    public CpuKernels()
    {
        for (var i = 0; i < _a.Length; i++) { _a[i] = i % 7 - 3; _b[i] = i % 5 - 2; }
    }

    public int Primes { get; private set; }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public ulong Integer()
    {
        // 1. Heap sort: compares and swaps that are hard to predict.
        var n = _numbers;
        uint x = 2463534242;
        for (var i = 0; i < n.Length; i++) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; n[i] = x; }
        for (var i = n.Length / 2 - 1; i >= 0; i--) Sift(n, i, n.Length);
        for (var end = n.Length - 1; end > 0; end--) { (n[0], n[end]) = (n[end], n[0]); Sift(n, 0, end); }
        ulong sum = 0;
        for (var i = 1; i < n.Length; i++) { if (n[i - 1] > n[i]) return 0; sum = sum * 31 + n[i]; }
        // 2. Sieve of Eratosthenes: many small strided writes.
        var c = _composite;
        Array.Clear(c);
        var primes = 0;
        for (var i = 2; i <= SieveSize; i++)
        {
            if (c[i]) continue;
            primes++;
            for (var j = (long)i * i; j <= SieveSize; j += i) c[j] = true;
        }
        Primes = primes;
        // 3. Chained 64-bit multiplies, shifts and rotates.
        var h = sum ^ (ulong)primes;
        for (var i = 0; i < 60_000; i++) { h ^= h >> 31; h *= 0x9E3779B97F4A7C15; h = BitOperations.RotateLeft(h, 27) + (ulong)i; }
        return h;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Sift(uint[] n, int root, int end)
    {
        while (true)
        {
            var child = 2 * root + 1;
            if (child >= end) return;
            if (child + 1 < end && n[child] < n[child + 1]) child++;
            if (n[root] >= n[child]) return;
            (n[root], n[child]) = (n[child], n[root]);
            root = child;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public ulong FloatingPoint()
    {
        // 1. Five bodies under gravity (x y z vx vy vz mass each), scalar double precision with divisions and roots.
        var b = _bodies;
        for (var i = 0; i < 5; i++)
        {
            var o = i * 7;
            b[o] = i * 1.5 - 3; b[o + 1] = i * i * 0.5 - 2; b[o + 2] = (i % 3) * 0.75;
            b[o + 3] = 0.1 * i; b[o + 4] = -0.05 * i; b[o + 5] = 0.02 * i; b[o + 6] = 1 + i * 0.25;
        }
        const double dt = 0.001;
        for (var step = 0; step < OrbitSteps; step++)
        {
            for (var i = 0; i < 35; i += 7)
                for (var j = i + 7; j < 35; j += 7)
                {
                    double dx = b[i] - b[j], dy = b[i + 1] - b[j + 1], dz = b[i + 2] - b[j + 2];
                    var d2 = dx * dx + dy * dy + dz * dz + 0.01;
                    var mag = dt / (d2 * Math.Sqrt(d2));
                    double mj = b[j + 6] * mag, mi = b[i + 6] * mag;
                    b[i + 3] -= dx * mj; b[i + 4] -= dy * mj; b[i + 5] -= dz * mj;
                    b[j + 3] += dx * mi; b[j + 4] += dy * mi; b[j + 5] += dz * mi;
                }
            for (var i = 0; i < 35; i += 7) { b[i] += dt * b[i + 3]; b[i + 1] += dt * b[i + 4]; b[i + 2] += dt * b[i + 5]; }
        }
        // 2. Matrix product with the widest vectors .NET uses here. Small whole numbers, so the result is exact at every width.
        Array.Clear(_c);
        for (var round = 0; round < 4; round++)
            for (var i = 0; i < MatrixSize; i++)
                for (var k = 0; k < MatrixSize; k++)
                {
                    var f = new Vector<double>(_a[i * MatrixSize + k]);
                    for (var j = 0; j < MatrixSize; j += Vector<double>.Count)
                        (new Vector<double>(_c, i * MatrixSize + j) + f * new Vector<double>(_b, k * MatrixSize + j)).CopyTo(_c, i * MatrixSize + j);
                }
        double trace = 0;
        for (var i = 0; i < _c.Length; i++) trace += _c[i] * (i % 11);
        return BitConverter.DoubleToUInt64Bits(b[0] + b[8] + b[16]) ^ BitConverter.DoubleToUInt64Bits(trace);
    }

    /// <summary>Random updates in a table. Done twice with the same start it undoes itself.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static ulong Update(ulong[] table, ulong seed, int count)
    {
        var mask = (ulong)table.Length - 1;
        var x = seed;
        for (var i = 0; i < count; i++)
        {
            x ^= x << 13; x ^= x >> 7; x ^= x << 17;
            table[x >> 20 & mask] ^= x;
        }
        return x;
    }
}
