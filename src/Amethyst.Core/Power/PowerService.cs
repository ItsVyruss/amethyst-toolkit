using System.Globalization;
using System.Text.RegularExpressions;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Power;

public sealed record PowerPlan(Guid Id, string Name, bool Active)
{
    public bool IsBuiltIn => PowerService.BuiltIn.ContainsKey(Id);
}

/// <summary>Power plans through powercfg.exe. Changing plans does not need administrator rights.</summary>
public static partial class PowerService
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    public static readonly Guid UltimatePerformance = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    public static readonly Dictionary<Guid, string> BuiltIn = new()
    {
        [Balanced] = "Balanced",
        [HighPerformance] = "High performance",
        [PowerSaver] = "Power saver",
        [UltimatePerformance] = "Ultimate Performance",
    };

    private const string SubProcessor = "54533251-82be-4824-96c1-47b60b740d00";
    private const string ProcMin = "893dee8e-2bef-41e0-89c6-b55d0929964c";
    private const string ProcMax = "bc5038f7-23e0-4960-96da-33abaf5935ec";

    [GeneratedRegex(@"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\((.+?)\)(\s*\*)?\s*$", RegexOptions.Multiline)]
    private static partial Regex PlanLine();

    public static async Task<List<PowerPlan>> ListAsync()
    {
        var r = await ProcessRunner.RunAsync("powercfg.exe", "/list", TimeSpan.FromSeconds(20));
        if (!r.Ok) throw new InvalidOperationException("powercfg /list failed: " + r.Combined);
        return ParseList(r.Output);
    }

    public static List<PowerPlan> ParseList(string output) =>
        PlanLine().Matches(output)
            .Select(m => new PowerPlan(Guid.Parse(m.Groups[1].Value), m.Groups[2].Value.Trim(), m.Groups[3].Success))
            .ToList();

    public static async Task SetActiveAsync(Guid plan) => Check(await ProcessRunner.RunAsync("powercfg.exe", $"/setactive {plan}", TimeSpan.FromSeconds(20)), "activate the plan");

    public static async Task<Guid> AddUltimateAsync()
    {
        var r = await ProcessRunner.RunAsync("powercfg.exe", $"-duplicatescheme {UltimatePerformance}", TimeSpan.FromSeconds(20));
        Check(r, "add the Ultimate Performance plan");
        var m = Regex.Match(r.Output, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        return m.Success ? Guid.Parse(m.Value) : throw new InvalidOperationException("powercfg did not return the new plan id.");
    }

    public static async Task DeleteAsync(Guid plan)
    {
        if (plan == Balanced || plan == HighPerformance || plan == PowerSaver)
            throw new InvalidOperationException("Windows' own plans are kept so you can always go back to them.");
        Check(await ProcessRunner.RunAsync("powercfg.exe", $"/delete {plan}", TimeSpan.FromSeconds(20)), "delete the plan");
    }

    public sealed record ProcessorState(int MinAc, int MaxAc, int MinDc, int MaxDc);

    public static async Task<ProcessorState?> GetProcessorStateAsync(Guid plan)
    {
        var r = await ProcessRunner.RunAsync("powercfg.exe", $"/query {plan} {SubProcessor}", TimeSpan.FromSeconds(20));
        if (!r.Ok) return null;
        // Labels are localised; the first index is AC, the second DC, in powercfg's fixed order.
        int? Nth(string setting, int n)
        {
            var block = r.Output.IndexOf(setting, StringComparison.OrdinalIgnoreCase);
            if (block < 0) return null;
            var ms = Regex.Matches(r.Output[block..], @":\s*0x([0-9a-fA-F]{8})");
            // Hex values after the setting GUID: range min, range max, increment, then current AC and DC.
            return ms.Count > n ? int.Parse(ms[n].Groups[1].Value, NumberStyles.HexNumber) : null;
        }
        var minAc = Nth(ProcMin, 3); var minDc = Nth(ProcMin, 4);
        var maxAc = Nth(ProcMax, 3); var maxDc = Nth(ProcMax, 4);
        if (minAc == null || maxAc == null) return null;
        return new(minAc.Value, maxAc.Value, minDc ?? minAc.Value, maxDc ?? maxAc.Value);
    }

    /// <summary>
    /// Sets the plugged-in limits, and the on-battery limits when given (only laptops and tablets have a battery).
    /// </summary>
    public static async Task SetProcessorStateAsync(Guid plan, int minPercent, int maxPercent, int? minBattery = null, int? maxBattery = null)
    {
        var (minAc, maxAc) = ClampLimits(minPercent, maxPercent);
        Check(await ProcessRunner.RunAsync("powercfg.exe", $"/setacvalueindex {plan} {SubProcessor} {ProcMin} {minAc}", TimeSpan.FromSeconds(20)), "set minimum processor state");
        Check(await ProcessRunner.RunAsync("powercfg.exe", $"/setacvalueindex {plan} {SubProcessor} {ProcMax} {maxAc}", TimeSpan.FromSeconds(20)), "set maximum processor state");
        if (minBattery != null && maxBattery != null)
        {
            var (minDc, maxDc) = ClampLimits(minBattery.Value, maxBattery.Value);
            Check(await ProcessRunner.RunAsync("powercfg.exe", $"/setdcvalueindex {plan} {SubProcessor} {ProcMin} {minDc}", TimeSpan.FromSeconds(20)), "set minimum processor state on battery");
            Check(await ProcessRunner.RunAsync("powercfg.exe", $"/setdcvalueindex {plan} {SubProcessor} {ProcMax} {maxDc}", TimeSpan.FromSeconds(20)), "set maximum processor state on battery");
        }
        // Re-activating applies the change to the running plan.
        var active = (await ListAsync()).FirstOrDefault(p => p.Active);
        if (active?.Id == plan) await SetActiveAsync(plan);
    }

    /// <summary>Both 0-100, and the maximum at least the minimum and never below 5% (which would make Windows crawl).</summary>
    public static (int Min, int Max) ClampLimits(int minPercent, int maxPercent)
    {
        var min = Math.Clamp(minPercent, 0, 100);
        return (min, Math.Clamp(maxPercent, Math.Max(min, 5), 100));
    }

    /// <summary>Whether this PC has a battery, so on-battery limits mean something.</summary>
    public static bool HasBattery => GetSystemPowerStatus(out var s) && s.BatteryFlag != 128 && s.BatteryFlag != 255;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;          // 128: no system battery, 255: unknown
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    private static void Check(ProcessResult r, string what)
    {
        if (!r.Ok) throw new InvalidOperationException($"Could not {what}: {r.Combined}");
    }
}
