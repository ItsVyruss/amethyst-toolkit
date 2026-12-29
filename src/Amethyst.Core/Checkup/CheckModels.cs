using System.Text.Json.Serialization;

namespace Amethyst.Core.Checkup;

/// <summary>
/// The result of comparing one setting with what it should be. Only <see cref="Applied"/> means it was read back and
/// found in place. <see cref="Unverifiable"/> is neither a success nor a failure, and never counted as one.
/// </summary>
public enum CheckStatus { Applied, NotApplied, Incorrect, Conflicting, Unsupported, Unverifiable }

public enum CheckArea { Performance, Privacy, Qol, Hardware, Gpu, Network, Bios, Security }

/// <summary>How a problem can be put right. <see cref="Page"/>: Amethyst has a page for it; <see cref="Manual"/>: only you can.</summary>
public enum FixKind { None, Tweak, Playbook, Page, Manual }

public sealed record CheckItem
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public CheckArea Area { get; init; }
    public CheckStatus Status { get; init; }
    /// <summary>What it should be, and what the PC says now.</summary>
    public string Expected { get; init; } = "";
    public string Current { get; init; } = "";
    /// <summary>What is wrong, or why it can't be told.</summary>
    public string Detail { get; init; } = "";
    public string Why { get; init; } = "";
    public string Drawback { get; init; } = "";
    /// <summary>Where the expectation comes from.</summary>
    public string Source { get; init; } = "";
    public FixKind Fix { get; init; }
    /// <summary>A tweak id, or a page key.</summary>
    public string FixTarget { get; init; } = "";
    public string FixText { get; init; } = "";
    /// <summary>"Restart", "Sign out", "Restart Explorer" or empty.</summary>
    public string Restart { get; init; } = "";
    /// <summary>A matter of taste: shown with its current value, never counted and never changed without you picking it.</summary>
    public bool UserChoice { get; init; }
    /// <summary>
    /// The check is that something is gone, or left at the Windows default. A clean PC passes it without anybody having done
    /// anything, so passing is not counted; a leftover is.
    /// </summary>
    public bool Passive { get; init; }
    /// <summary>A step that ran once and leaves nothing on the PC to read. Listed, but no gap in what was verified.</summary>
    public bool OneTime { get; init; }

    /// <summary>
    /// The value it has now had to be chosen by somebody (or a program): it isn't what Windows starts with. Amethyst offers the
    /// change but never ticks it for you.
    /// </summary>
    public bool Deliberate { get; init; }

    /// <summary>
    /// Offered already ticked in the results: something is simply missing, Amethyst can set and undo it, and nobody's choice would be
    /// overwritten. Comfort settings, differing values and conflicts always start unticked.
    /// </summary>
    [JsonIgnore] public bool Suggested => CanFix && Status == CheckStatus.NotApplied && !UserChoice && !Deliberate && Area != CheckArea.Qol
        && (Fix != FixKind.Tweak || Tweaks.DefinitionCatalog.Default.Find(FixTarget) is { Risk: Tweaks.Risk.Safe });

    [JsonIgnore] public bool IsProblem => Status is CheckStatus.NotApplied or CheckStatus.Incorrect or CheckStatus.Conflicting;
    /// <summary>Whether it takes part in the score. See <see cref="CheckScore"/>.</summary>
    [JsonIgnore] public bool Counts => !UserChoice && (IsProblem || (Status == CheckStatus.Applied && !Passive));
    /// <summary>Amethyst can make this change itself, with a backup.</summary>
    [JsonIgnore] public bool CanFix => IsProblem && Fix is (FixKind.Tweak or FixKind.Playbook);
}

/// <summary>
/// A score with its working shown. It is the share of checks that were read back and found right, out of the ones that apply
/// here and could be read. Unsupported and unverifiable checks don't lower it; when enough of them are missing from the
/// picture it says so instead of claiming a perfect result.
/// </summary>
public sealed record CheckScore(int Applied, int Missing, int Incorrect, int Conflicting, int Unsupported, int Unverified, int UserChoices, int Skipped)
{
    public int Counted => Applied + Missing + Incorrect + Conflicting;

    /// <summary>Checks that apply to this PC but couldn't be read, as a share of everything that should have been.</summary>
    [JsonIgnore] public double Blind => Counted + Unverified == 0 ? 0 : (double)Unverified / (Counted + Unverified);
    [JsonIgnore] public bool Complete => Skipped == 0 && Unverified == 0;

    /// <summary>Null when nothing could be counted. Rounded down, and 100 only when nothing is wrong and nothing was left unread.</summary>
    [JsonIgnore]
    public int? Percent => Counted == 0 ? null : Math.Min(100 * Applied / Counted, Complete ? 100 : 99);

    public static CheckScore Of(IEnumerable<CheckItem> items, int skippedAreas = 0)
    {
        var all = items as IReadOnlyCollection<CheckItem> ?? items.ToList();
        int Count(CheckStatus s) => all.Count(i => i.Counts && i.Status == s);
        return new(Count(CheckStatus.Applied), Count(CheckStatus.NotApplied), Count(CheckStatus.Incorrect), Count(CheckStatus.Conflicting),
            all.Count(i => !i.UserChoice && i.Status == CheckStatus.Unsupported), all.Count(i => !i.UserChoice && !i.OneTime && i.Status == CheckStatus.Unverifiable),
            all.Count(i => i.UserChoice), skippedAreas);
    }

    /// <summary>The numbers behind the percentage, in words.</summary>
    [JsonIgnore]
    public string Working => Counted == 0 ? "Nothing could be counted."
        : $"{Applied} of {Counted} checks that apply here are in place. {Missing} missing, {Incorrect} set differently, {Conflicting} in conflict."
          + (Unverified > 0 ? $" {Unverified} couldn't be verified and are not part of the score." : "")
          + (Skipped > 0 ? $" {Skipped} {(Skipped == 1 ? "area was" : "areas were")} not read." : "");
}

public static class CheckText
{
    public static string Label(CheckStatus s) => s switch
    {
        CheckStatus.Applied => "Applied", CheckStatus.NotApplied => "Not applied", CheckStatus.Incorrect => "Incorrect configuration",
        CheckStatus.Conflicting => "Conflicting configuration", CheckStatus.Unsupported => "Unsupported", _ => "Unable to verify",
    };

    public static string Title(CheckArea a) => a switch
    {
        CheckArea.Performance => "Performance and system", CheckArea.Privacy => "Privacy and debloat", CheckArea.Qol => "Windows quality of life", CheckArea.Hardware => "Hardware",
        CheckArea.Gpu => "Graphics", CheckArea.Network => "Network", CheckArea.Bios => "BIOS", _ => "Security",
    };

    public static string About(CheckArea a) => a switch
    {
        CheckArea.Performance => "Services, power, startup, gaming, updates and maintenance.",
        CheckArea.Privacy => "Diagnostic data, advertising, suggestions, and apps and tasks the playbook removes.",
        CheckArea.Qol => "Explorer, taskbar, Start, notifications, input and visual effects. Comfort, not speed.",
        CheckArea.Hardware => "Processor, memory and drives.",
        CheckArea.Gpu => "Driver, screens, driver profile and graphics settings.",
        CheckArea.Network => "TCP/IP, adapters and DNS.",
        CheckArea.Bios => "Firmware settings, compared with a list of documented values.",
        _ => "Windows' own protections. Amethyst only reads these and never suggests weakening one.",
    };

    public static string Restart(string kind) => kind.ToLowerInvariant() switch { "reboot" => "Restart", "signout" => "Sign out", "explorer" => "Restart Explorer", _ => "" };
}
