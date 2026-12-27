namespace Amethyst.Core.Library;

/// <summary>
/// The tag vocabulary. Tags cut across categories, so a setting is found by any of them while it is defined once.
/// A tag says what a setting is about, not what it achieves: "Gaming" marks settings that concern games, not ones that make them faster.
/// </summary>
public static class Tags
{
    public const string Beginner = "Beginner", Advanced = "Advanced", Experimental = "Experimental", Reversible = "Reversible", Windows10 = "Windows 10", Windows11 = "Windows 11",
        Admin = "Administrator", Restart = "Needs restart";

    /// <summary>What a setting is about. Shown first.</summary>
    public static IReadOnlyList<string> Topics { get; } =
        ["Gaming", "Latency", "Privacy", "Appearance", "Notifications", "Background", "Startup", "Security", "Disk space", "Power saving", "Browser", "Updates", "Search", "Repair", "Diagnostics", "Virtualization", "Service"];

    public static IReadOnlyList<string> Hardware { get; } =
        ["CPU", "GPU", "RAM", "SSD", "HDD", "Ethernet", "Wi-Fi", "Bluetooth", "USB", "Audio", "Mouse", "Keyboard", "Controller", "Printer", "NVIDIA", "AMD", "Laptop", "Motherboard"];

    /// <summary>Worked out from the definition itself, never written by hand.</summary>
    public static IReadOnlyList<string> Derived { get; } = [Beginner, Advanced, Experimental, Reversible, Windows11, Windows10, Admin, Restart];

    private static readonly List<string> Order = [.. Topics, .. Hardware, .. Derived];

    public static bool IsKnown(string tag) => Order.Contains(tag);

    /// <summary>Distinct, in vocabulary order: topics, then hardware, then the derived ones.</summary>
    public static List<string> Sort(IEnumerable<string> tags) => tags.Distinct().OrderBy(t => Order.IndexOf(t) is >= 0 and var i ? i : int.MaxValue).ThenBy(t => t).ToList();
}
