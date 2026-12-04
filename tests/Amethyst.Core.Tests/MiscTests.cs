using Amethyst.Core.Power;
using Amethyst.Core.Startup;

namespace Amethyst.Core.Tests;

public class MiscTests
{
    [Fact]
    public void Parses_powercfg_list()
    {
        var output = """
            Existing Power Schemes (* Active)
            -----------------------------------
            Power Scheme GUID: 381b4222-f694-41f0-9685-ff5bb260df2e  (Balanced)
            Power Scheme GUID: 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c  (High performance) *
            """;
        var plans = PowerService.ParseList(output);
        Assert.Equal(2, plans.Count);
        Assert.True(plans[1].Active);
        Assert.Equal("High performance", plans[1].Name);
        Assert.True(plans[0].IsBuiltIn);
    }

    [Fact]
    public void Startup_approved_values()
    {
        Assert.Equal(0x02, StartupManager.BuildApprovedValue(true)[0]);
        var disabled = StartupManager.BuildApprovedValue(false, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(0x03, disabled[0]);
        Assert.NotEqual(0, BitConverter.ToInt64(disabled, 4));
        Assert.True(StartupManager.IsEnabledFlag(0x06));
        Assert.False(StartupManager.IsEnabledFlag(0x07));
    }

    [Fact]
    public void Lists_startup_entries_without_throwing() => Assert.NotNull(StartupManager.List());

    [Fact]
    public async Task Lists_power_plans_on_this_pc() => Assert.NotEmpty(await PowerService.ListAsync());
}
