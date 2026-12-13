using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

public class ActionStepTests
{
    private static Tweak Action(string args, params int[] codes) => new()
    {
        Id = "test.action", Name = "Test", Kind = TweakKind.Action,
        Steps = [new ActionStep { Exe = "cmd.exe", Args = args, SuccessCodes = codes.Length > 0 ? codes.ToList() : [0] }],
    };

    [Fact]
    public async Task Restart_required_exit_code_counts_as_success_when_listed()
    {
        var r = await new TweakEngine().RunActionAsync(Action("/c exit 3010", 0, 3010));
        Assert.True(r.Success);
        Assert.Contains("Restart Windows to finish", r.Message);
    }

    [Fact]
    public async Task Unlisted_exit_code_is_a_failure()
    {
        var r = await new TweakEngine().RunActionAsync(Action("/c exit 5"));
        Assert.False(r.Success);
        Assert.Contains("code 5", r.Message);
    }

    [Fact]
    public void Output_read_from_utf16_has_no_nul_characters()
    {
        var garbled = string.Concat("Windows Resource Protection did not find any integrity violations.".Select(c => c + "\0"));
        Assert.Equal("Windows Resource Protection did not find any integrity violations.", TweakEngine.Tail(garbled));
    }

    [Fact]
    public void Dism_steps_accept_restart_required()
    {
        var dism = DefinitionCatalog.Default.Categories.SelectMany(c => c.Tweaks).SelectMany(t => t.Steps)
            .Where(s => s.Exe?.Equals("dism.exe", StringComparison.OrdinalIgnoreCase) == true).ToList();
        Assert.NotEmpty(dism);
        Assert.All(dism, s => Assert.Contains(3010, s.SuccessCodes));
    }
}
