using Amethyst.Core.Diagnostics;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Tests;

/// <summary>Read-only looks at the PC the tests run on.</summary>
public class InspectionTests
{
    [Fact]
    public async Task Resources_are_read_and_nothing_is_read_after_disposing()
    {
        var s = new ResourceSampler();
        await Task.Delay(600);
        var r = s.Read()!;
        Assert.InRange(r.Cpu!.Value, 0, 100);
        Assert.InRange(r.MemoryUsed!.Value, 1, r.MemoryTotal);
        Assert.True(r.DiskActive is null or (>= 0 and <= 100));
        Assert.True(r.Gpu is null or (>= 0 and <= 100));
        s.Dispose();
        Assert.Null(s.Read());
        s.Dispose();
    }

    [Fact]
    public void Gpu_use_is_the_busiest_engine_across_processes()
    {
        Assert.Equal(50, ResourceSampler.GpuUse([("pid_1_luid_0_phys_0_eng_0_engtype_3D", 30), ("pid_2_luid_0_phys_0_eng_0_engtype_3D", 20), ("pid_1_luid_0_phys_0_eng_1_engtype_Copy", 40)]));
        Assert.Null(ResourceSampler.GpuUse([]));
    }

    [Fact]
    public async Task Processes_are_grouped_by_name()
    {
        var p = new ProcessSampler();
        Assert.All(p.Read(), g => Assert.Null(g.Cpu));
        await Task.Delay(300);
        var groups = p.Read();
        Assert.Equal(groups.Count, groups.Select(g => g.Name.ToLowerInvariant()).Distinct().Count());
        Assert.Contains(groups, g => g.Cpu != null && g.Memory > 0);
        Assert.All(groups, g => Assert.True(g.Cpu is null or (>= 0 and <= 100)));
    }

    [Fact]
    public void Devices_are_listed()
    {
        var devices = DeviceInventory.List();
        Assert.NotEmpty(devices);
        Assert.All(devices, d => Assert.NotEmpty(d.Name));
        Assert.Contains(devices, d => d.DriverVersion.Length > 0);
        Assert.Equal(new DateTime(2024, 6, 21), DeviceInventory.ParseDate("6-21-2024"));
        Assert.Null(DeviceInventory.ParseDate("soon"));
        Assert.Equal(DeviceKind.Usb, DeviceInventory.KindOf("Ports", @"USB\VID_1"));
        Assert.Contains("code 43", DeviceInventory.Problem(43));
    }

    [Fact]
    public void Features_are_parsed_with_the_well_known_ones_first()
    {
        var f = WindowsFeatures.Parse("""[{"Name":"AAA","Caption":"Some part","InstallState":2},{"Name":"NetFx3","Caption":"x","InstallState":1},{"Name":"SMB1Protocol","Caption":null,"InstallState":3}]""");
        Assert.Equal(["NetFx3", "SMB1Protocol", "AAA"], f.Select(x => x.Name));
        Assert.Equal([FeatureState.On, FeatureState.Removed, FeatureState.Off], f.Select(x => x.State));
        Assert.Single(WindowsFeatures.Parse("""{"Name":"NetFx3","Caption":"x","InstallState":1}"""));
        _ = WindowsFeatures.Virtualization();
    }
}
