using System.Reflection;

namespace Amethyst.Core;

public static class AppInfo
{
    /// <summary>The public repository the app updates from. Releases must be published here.</summary>
    public const string Repository = "ItsVyruss/amethyst-toolkit";

    public const string Website = "https://amethystoc.net";

    /// <summary>
    /// Base64 SubjectPublicKeyInfo of the ECDSA P-256 key that signs SHA256SUMS.txt. When set, updates without
    /// a valid signature are refused. Generate with: dotnet run --project tools/ReleaseTool -- keygen
    /// </summary>
    public const string ReleaseSigningPublicKey = "";

    /// <summary>
    /// Base64 SubjectPublicKeyInfo of the ECDSA P-256 key that signs BIOS profile packages. While it is empty no package is
    /// downloaded or accepted, and only the profiles built into the app are used. See docs/BIOS_PROFILES.md.
    /// </summary>
    public const string BiosProfileSigningPublicKey = "";

    public static string Version
    {
        get
        {
            var v = typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
            var plus = v.IndexOf('+');
            return plus >= 0 ? v[..plus] : v;
        }
    }
}
