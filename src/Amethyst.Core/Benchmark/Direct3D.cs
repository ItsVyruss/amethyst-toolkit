using System.Runtime.InteropServices;
using System.Text;

namespace Amethyst.Core.Benchmark;

/// <summary>A graphics card as Direct3D sees it.</summary>
/// <param name="Problem">Why the GPU tests can't run on it, or null when they can.</param>
public sealed record GpuAdapter(int Index, string Name, long DedicatedBytes, long SharedBytes, bool Software, int FeatureLevel, string? Problem)
{
    public bool Compatible => Problem == null;
    public string FeatureLevelText => FeatureLevel == 0 ? "none" : $"{FeatureLevel >> 12}_{FeatureLevel >> 8 & 0xF}";
}

/// <summary>The graphics card stopped responding or its driver was restarted.</summary>
public sealed class GpuLostException(string message) : Exception(message);

/// <summary>
/// The few Direct3D 11 calls the GPU tests need, made through the interfaces' function tables (the order is that of d3d11.h and dxgi.h
/// in the Windows SDK). Off screen only. Everything created is released with the device.
/// </summary>
internal sealed unsafe class Direct3D : IDisposable
{
    private const int FeatureLevel11 = 0xB000;
    public const int FormatRgba8 = 28, FormatUnknown = 0;
    public const uint BindShader = 0x8, BindTarget = 0x20, BindUnordered = 0x80, BindConstant = 0x4;

    private readonly Stack<IntPtr> _owned = new();
    private IntPtr _adapter3;
    public IntPtr Device { get; private set; }
    public IntPtr Context { get; private set; }

    private static void*** V(IntPtr p) => (void***)p;
    private static uint Release(IntPtr p) => p == IntPtr.Zero ? 0 : ((delegate* unmanaged<IntPtr, uint>)(*V(p))[2])(p);

    private void Check(int hr, string what)
    {
        if (hr >= 0) return;
        if (hr is unchecked((int)0x887A0005) or unchecked((int)0x887A0006) or unchecked((int)0x887A0007) or unchecked((int)0x887A0020)) throw Lost();
        throw new InvalidOperationException(hr == unchecked((int)0x8007000E) ? $"There isn't enough video memory for {what}." : $"Direct3D couldn't create {what} (0x{hr:X8}).");
    }

    private GpuLostException Lost()
    {
        var reason = Device == IntPtr.Zero ? 0 : ((delegate* unmanaged<IntPtr, int>)(*V(Device))[39])(Device);
        return new($"The graphics card stopped responding or its driver was restarted (0x{reason:X8}). If this happens again, check overclocks and the driver.");
    }

    // ---------- Adapters ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDesc { public fixed char Name[128]; public uint Vendor, DeviceId, Subsystem, Revision; public nuint DedicatedVideo, DedicatedSystem, Shared; public long Luid; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInfo { public ulong Budget, Usage, Available, Reserved; }

    /// <summary>Every adapter with what it supports. Creates a device on each for a moment; draws nothing.</summary>
    public static List<GpuAdapter> Adapters()
    {
        var list = new List<GpuAdapter>();
        ForEach((i, adapter) => { list.Add(Describe(i, adapter)); return false; });
        return list;
    }

    private static void ForEach(Func<int, IntPtr, bool> visit)
    {
        var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(ref id, out var factory) < 0) throw new BenchUnsupportedException("DirectX isn't available on this PC.");
        try
        {
            for (var i = 0; i < 16; i++)
            {
                IntPtr adapter;
                if (((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)(*V(factory))[12])(factory, (uint)i, &adapter) < 0) break;
                try { if (visit(i, adapter)) break; }
                finally { Release(adapter); }
            }
        }
        finally { Release(factory); }
    }

    private static GpuAdapter Describe(int index, IntPtr adapter)
    {
        AdapterDesc d = default;
        ((delegate* unmanaged<IntPtr, AdapterDesc*, int>)(*V(adapter))[10])(adapter, &d);
        var software = (d.Flags & 2) != 0;
        var level = 0;
        if (!software && D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, null, 0, 7, null, &level, null) < 0) level = 0;
        return new(index, new string(d.Name), (long)d.DedicatedVideo, (long)d.Shared, software, level, Judge(software, level));
    }

    internal static string? Judge(bool software, int featureLevel) =>
        software ? "It's a software renderer, not a graphics card."
        : featureLevel == 0 ? "Direct3D 11 couldn't be started on it. Check its driver."
        : featureLevel < FeatureLevel11 ? "It doesn't support Direct3D feature level 11_0, which the tests need." : null;

    /// <param name="adapter">Its index, or null for Windows' software renderer, which the unit tests use so that no graphics card is touched.</param>
    public Direct3D(int? adapter)
    {
        try
        {
            if (adapter == null) Create(IntPtr.Zero, 5); // WARP
            else ForEach((i, a) =>
            {
                if (i != adapter) return false;
                Create(a, 0);
                var id = new Guid("645967a4-1392-4310-a798-8053ce3e93fd");
                IntPtr a3;
                if (((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)(*V(a))[0])(a, &id, &a3) >= 0) _adapter3 = a3;
                return true;
            });
            if (Device == IntPtr.Zero) throw new BenchUnsupportedException("The graphics card isn't there any more.");
        }
        catch { Dispose(); throw; }
    }

    private void Create(IntPtr adapter, int type)
    {
        IntPtr device, context;
        int level = FeatureLevel11, got;
        var hr = D3D11CreateDevice(adapter, type, IntPtr.Zero, 0, &level, 1, 7, &device, &got, &context);
        if (hr < 0) throw new BenchUnsupportedException($"Direct3D 11 couldn't be started on this graphics card (0x{hr:X8}).");
        (Device, Context) = (device, context);
    }

    /// <summary>Video memory this process may use, and uses. Null where Windows doesn't report it.</summary>
    public (long Budget, long Usage)? VideoMemory()
    {
        if (_adapter3 == IntPtr.Zero) return null;
        MemoryInfo m = default;
        return ((delegate* unmanaged<IntPtr, uint, int, MemoryInfo*, int>)(*V(_adapter3))[14])(_adapter3, 0, 0, &m) >= 0 ? ((long)m.Budget, (long)m.Usage) : null;
    }

    // ---------- Resources ----------

    [StructLayout(LayoutKind.Sequential)] private struct BufferDesc { public uint Bytes, Usage, Bind, Cpu, Misc, Stride; }
    [StructLayout(LayoutKind.Sequential)] private struct TextureDesc { public uint Width, Height, Mips, Array; public int Format; public uint Samples, Quality, Usage, Bind, Cpu, Misc; }
    [StructLayout(LayoutKind.Sequential)] private struct Initial { public void* Data; public uint Pitch, Slice; }
    [StructLayout(LayoutKind.Sequential)] private struct Mapped { public void* Data; public uint RowPitch, DepthPitch; }
    [StructLayout(LayoutKind.Sequential)] private struct SamplerDesc { public int Filter, U, V, W; public float Bias; public uint Anisotropy; public int Compare; public float B0, B1, B2, B3, Min, Max; }
    [StructLayout(LayoutKind.Sequential)] private struct Viewport { public float X, Y, Width, Height, Near, Far; }

    private IntPtr Own(IntPtr p) { _owned.Push(p); return p; }

    /// <param name="staging">Readable by the processor, to fetch results.</param>
    public IntPtr Buffer(int bytes, uint bind, uint stride = 0, bool staging = false, void* data = null)
    {
        var d = new BufferDesc { Bytes = (uint)bytes, Usage = staging ? 3u : 0, Bind = bind, Cpu = staging ? 0x20000u : 0, Misc = stride > 0 ? 0x40u : 0, Stride = stride };
        var init = new Initial { Data = data };
        IntPtr p;
        Check(((delegate* unmanaged<IntPtr, BufferDesc*, Initial*, IntPtr*, int>)(*V(Device))[3])(Device, &d, data == null ? null : &init, &p), "a buffer");
        return Own(p);
    }

    public IntPtr Texture(int width, int height, uint bind, byte[]? pixels = null)
    {
        var d = new TextureDesc { Width = (uint)width, Height = (uint)height, Mips = 1, Array = 1, Format = FormatRgba8, Samples = 1, Bind = bind };
        IntPtr p;
        fixed (byte* data = pixels)
        {
            var init = new Initial { Data = data, Pitch = (uint)width * 4 };
            Check(((delegate* unmanaged<IntPtr, TextureDesc*, Initial*, IntPtr*, int>)(*V(Device))[5])(Device, &d, pixels == null ? null : &init, &p), "a texture");
        }
        return Own(p);
    }

    /// <summary>A view of a whole resource: 7 for reading in shaders, 8 for unordered access, 9 for drawing to.</summary>
    private IntPtr View(int slot, IntPtr resource)
    {
        IntPtr p;
        Check(((delegate* unmanaged<IntPtr, IntPtr, void*, IntPtr*, int>)(*V(Device))[slot])(Device, resource, null, &p), "a view");
        return Own(p);
    }

    public IntPtr ShaderView(IntPtr r) => View(7, r);
    public IntPtr UnorderedView(IntPtr r) => View(8, r);
    public IntPtr TargetView(IntPtr r) => View(9, r);

    public IntPtr Sampler()
    {
        var d = new SamplerDesc { Filter = 0x15, U = 1, V = 1, W = 1, Anisotropy = 1, Compare = 1, Max = float.MaxValue }; // trilinear, wrapping
        IntPtr p;
        Check(((delegate* unmanaged<IntPtr, SamplerDesc*, IntPtr*, int>)(*V(Device))[23])(Device, &d, &p), "a sampler");
        return Own(p);
    }

    /// <summary>Compiles with the compiler that is part of Windows. Runs on the processor only.</summary>
    public static byte[] Compile(string source, string entry, string target)
    {
        var bytes = Encoding.ASCII.GetBytes(source);
        IntPtr code, errors;
        fixed (byte* s = bytes)
        {
            var hr = D3DCompile(s, (nuint)bytes.Length, null, null, IntPtr.Zero, entry, target, 1 << 15, 0, &code, &errors); // highest optimisation
            try
            {
                if (hr < 0) throw new InvalidOperationException($"The shader {entry} didn't compile: {(errors == IntPtr.Zero ? $"0x{hr:X8}" : Encoding.ASCII.GetString(Bytes(errors)).TrimEnd('\0', '\n'))}");
                return Bytes(code).ToArray();
            }
            finally { Release(code); Release(errors); }
        }
        static ReadOnlySpan<byte> Bytes(IntPtr blob) => new(((delegate* unmanaged<IntPtr, void*>)(*V(blob))[3])(blob), (int)((delegate* unmanaged<IntPtr, nuint>)(*V(blob))[4])(blob));
    }

    public enum Stage { Vertex = 12, Pixel = 15, Compute = 18 }

    public IntPtr Shader(Stage stage, string source, string entry)
    {
        var code = Compile(source, entry, stage switch { Stage.Vertex => "vs_5_0", Stage.Pixel => "ps_5_0", _ => "cs_5_0" });
        IntPtr p;
        fixed (byte* c = code) Check(((delegate* unmanaged<IntPtr, void*, nuint, IntPtr, IntPtr*, int>)(*V(Device))[(int)stage])(Device, c, (nuint)code.Length, IntPtr.Zero, &p), "a shader");
        return Own(p);
    }

    // ---------- Work ----------

    public void UseCompute(IntPtr shader, IntPtr unordered, IntPtr constants)
    {
        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, uint, void>)(*V(Context))[69])(Context, shader, null, 0);
        var keep = uint.MaxValue;
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, uint*, void>)(*V(Context))[68])(Context, 0, 1, &unordered, &keep);
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)(*V(Context))[71])(Context, 0, 1, &constants);
    }

    public void UseGraphics(IntPtr vertex, IntPtr pixel, IntPtr target, int width, int height, IntPtr texture = 0, IntPtr sampler = 0)
    {
        ((delegate* unmanaged<IntPtr, int, void>)(*V(Context))[24])(Context, 4); // triangle list
        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, uint, void>)(*V(Context))[11])(Context, vertex, null, 0);
        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, uint, void>)(*V(Context))[9])(Context, pixel, null, 0);
        ((delegate* unmanaged<IntPtr, uint, IntPtr*, IntPtr, void>)(*V(Context))[33])(Context, 1, &target, IntPtr.Zero);
        var view = new Viewport { Width = width, Height = height, Far = 1 };
        ((delegate* unmanaged<IntPtr, uint, Viewport*, void>)(*V(Context))[44])(Context, 1, &view);
        if (texture != 0) ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)(*V(Context))[8])(Context, 0, 1, &texture);
        if (sampler != 0) ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)(*V(Context))[10])(Context, 0, 1, &sampler);
    }

    public void Dispatch(int groups) => ((delegate* unmanaged<IntPtr, uint, uint, uint, void>)(*V(Context))[41])(Context, (uint)groups, 1, 1);
    public void Draw(int vertices) => ((delegate* unmanaged<IntPtr, uint, uint, void>)(*V(Context))[13])(Context, (uint)vertices, 0);
    public void Copy(IntPtr to, IntPtr from) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)(*V(Context))[47])(Context, to, from);
    public void Flush() => ((delegate* unmanaged<IntPtr, void>)(*V(Context))[111])(Context);

    public T[] Fetch<T>(IntPtr staging, int count) where T : unmanaged
    {
        Mapped m;
        Check(((delegate* unmanaged<IntPtr, IntPtr, uint, int, uint, Mapped*, int>)(*V(Context))[14])(Context, staging, 0, 1, 0, &m), "a view of the results");
        var copy = new ReadOnlySpan<T>(m.Data, count).ToArray();
        ((delegate* unmanaged<IntPtr, IntPtr, uint, void>)(*V(Context))[15])(Context, staging, 0);
        return copy;
    }

    // ---------- Timing ----------

    [StructLayout(LayoutKind.Sequential)] private struct Disjoint { public ulong Frequency; public int Broken; }

    /// <summary>The three queries that time one batch on the graphics card's own clock.</summary>
    public sealed record Timer(IntPtr Frequency, IntPtr Start, IntPtr End);

    private IntPtr Query(int kind)
    {
        var d = (ulong)(uint)kind; // kind, no flags
        IntPtr p;
        Check(((delegate* unmanaged<IntPtr, ulong*, IntPtr*, int>)(*V(Device))[24])(Device, &d, &p), "a query");
        return Own(p);
    }

    public Timer NewTimer() => new(Query(3), Query(2), Query(2));

    private void Begin(IntPtr q) => ((delegate* unmanaged<IntPtr, IntPtr, void>)(*V(Context))[27])(Context, q);
    private void End(IntPtr q) => ((delegate* unmanaged<IntPtr, IntPtr, void>)(*V(Context))[28])(Context, q);

    public void Submit(Timer t, Action work)
    {
        Begin(t.Frequency);
        End(t.Start);
        work();
        End(t.End);
        End(t.Frequency);
        Flush();
    }

    /// <summary>Waits for a batch and returns its seconds on the graphics card. Null when its clock changed meanwhile and the time can't be trusted.</summary>
    public double? Wait(Timer t, CancellationToken ct)
    {
        var d = Data<Disjoint>(t.Frequency, ct);
        ulong start = Data<ulong>(t.Start, ct), end = Data<ulong>(t.End, ct);
        return d.Broken != 0 || d.Frequency == 0 || end <= start ? null : (end - start) / (double)d.Frequency;
    }

    private T Data<T>(IntPtr query, CancellationToken ct) where T : unmanaged
    {
        T value;
        var since = Environment.TickCount64;
        for (var spins = 0; ; spins++)
        {
            var hr = ((delegate* unmanaged<IntPtr, IntPtr, void*, uint, uint, int>)(*V(Context))[29])(Context, query, &value, (uint)sizeof(T), 0);
            if (hr == 0) return value;
            if (hr < 0) throw Lost();
            if (Environment.TickCount64 - since > 20_000) throw new GpuLostException("The graphics card didn't finish its work within 20 seconds.");
            ct.ThrowIfCancellationRequested();
            if (spins < 200) Thread.SpinWait(50); else Thread.Sleep(0);
        }
    }

    public void Dispose()
    {
        while (_owned.TryPop(out var p)) Release(p);
        Release(_adapter3);
        Release(Context);
        Release(Device);
        _adapter3 = Context = Device = IntPtr.Zero;
    }

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int* levels, uint count, uint sdk, IntPtr* device, int* level, IntPtr* context);
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)] private static extern int D3DCompile(byte* source, nuint size, string? name, void* defines, IntPtr include, string entry, string target, uint flags1, uint flags2, IntPtr* code, IntPtr* errors);
}
