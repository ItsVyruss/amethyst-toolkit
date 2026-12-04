using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

[Collection("registry")]
public class RegistryAndEngineTests
{
    [Fact]
    public void Write_and_restore_removes_created_keys()
    {
        using var env = new TestEnv();
        var reg = new RegistryAccess();
        var path = env.RegKey + @"\Deep\Er";
        var snap = reg.Write(path, "Value", "dword", "5");
        Assert.False(snap.Existed);
        Assert.NotNull(snap.CreatedKey);
        Assert.StartsWith(snap.CreatedKey!, env.RegKey);
        Assert.Equal("5", reg.Read(path, "Value").Data);
        reg.Restore(snap);
        Assert.False(reg.KeyExists(env.RegKey));
    }

    [Fact]
    public void Restore_puts_back_the_original_type_and_data()
    {
        using var env = new TestEnv();
        var reg = new RegistryAccess();
        reg.Write(env.RegKey, "S", "string", "original");
        var snap = reg.Write(env.RegKey, "S", "dword", "1");
        reg.Restore(snap);
        var now = reg.Read(env.RegKey, "S");
        Assert.Equal("string", now.Kind);
        Assert.Equal("original", now.Data);
    }

    [Fact]
    public void Same_data_handles_hex_and_decimal()
    {
        Assert.True(RegistryAccess.SameData("dword", "0xffffffff", "4294967295"));
        Assert.True(RegistryAccess.SameData("binary", "0A0b", "0a0B"));
        Assert.False(RegistryAccess.SameData("string", "a", "A"));
    }

    [Fact]
    public void Engine_applies_verifies_and_undoes_from_backup()
    {
        using var env = new TestEnv();
        var reg = new RegistryAccess();
        reg.Write(env.RegKey, "Existing", "dword", "7");
        var tweak = new Tweak
        {
            Id = "test.tweak", Name = "Test",
            Registry =
            [
                new RegistryChange { Path = env.RegKey, Name = "Existing", Type = "dword", Value = "1", Default = "9" },
                new RegistryChange { Path = env.RegKey + @"\New", Name = "Fresh", Type = "string", Value = "on" },
            ],
        };
        var engine = new TweakEngine(reg);
        Assert.Equal(TweakStatus.NotApplied, engine.Evaluate(tweak).Status);

        var result = engine.Apply(tweak);
        Assert.True(result.Success, result.Message);
        Assert.Equal(TweakStatus.Applied, engine.Evaluate(tweak).Status);
        Assert.NotNull(BackupStore.Get("test.tweak"));

        // Applying again must not replace the true original in the backup.
        engine.Apply(tweak);
        var undo = engine.Undo(tweak);
        Assert.True(undo.Success, undo.Message);
        Assert.Equal("7", reg.Read(env.RegKey, "Existing").Data); // original, not the default (9)
        Assert.False(reg.KeyExists(env.RegKey + @"\New"));
        Assert.Null(BackupStore.Get("test.tweak"));
    }

    [Fact]
    public void Undo_without_backup_uses_windows_defaults()
    {
        using var env = new TestEnv();
        var reg = new RegistryAccess();
        reg.Write(env.RegKey, "A", "dword", "1");
        reg.Write(env.RegKey, "B", "dword", "1");
        var tweak = new Tweak
        {
            Id = "test.defaults", Name = "Defaults",
            Registry =
            [
                new RegistryChange { Path = env.RegKey, Name = "A", Type = "dword", Value = "1", Default = "3" },
                new RegistryChange { Path = env.RegKey, Name = "B", Type = "dword", Value = "1", Default = null },
            ],
        };
        var engine = new TweakEngine(reg);
        Assert.Equal(TweakStatus.Applied, engine.Evaluate(tweak).Status);
        Assert.True(engine.Undo(tweak).Success);
        Assert.Equal("3", reg.Read(env.RegKey, "A").Data);
        Assert.False(reg.Read(env.RegKey, "B").Existed);
    }

    [Fact]
    public void Partial_and_unavailable_states_are_reported()
    {
        using var env = new TestEnv();
        var reg = new RegistryAccess();
        reg.Write(env.RegKey, "A", "dword", "1");
        var engine = new TweakEngine(reg);
        var partial = new Tweak
        {
            Id = "p", Name = "p",
            Registry = [new() { Path = env.RegKey, Name = "A", Value = "1" }, new() { Path = env.RegKey, Name = "B", Value = "1" }],
        };
        Assert.Equal(TweakStatus.Partial, engine.Evaluate(partial).Status);
        var missingService = new Tweak { Id = "s", Name = "s", Services = [new ServiceChange { Name = "AmethystNoSuchService", Startup = "disabled", Default = "manual" }] };
        Assert.Equal(TweakStatus.Unavailable, engine.Evaluate(missingService).Status);
        Assert.False(engine.Apply(missingService).Success);
    }

    [Fact]
    public void Real_definitions_evaluate_without_errors()
    {
        var engine = new TweakEngine();
        foreach (var t in DefinitionCatalog.LoadEmbedded().Categories.SelectMany(c => c.Tweaks).Where(t => t.Kind == TweakKind.Toggle))
            Assert.NotEqual(TweakStatus.Error, engine.Evaluate(t).Status);
    }
}
