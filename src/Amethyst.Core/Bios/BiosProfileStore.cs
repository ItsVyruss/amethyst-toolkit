using System.Security.Cryptography;
using System.Text;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Updates;

namespace Amethyst.Core.Bios;

/// <summary>
/// Profiles that came after the app: the official package, which has to carry Amethyst's signature every time it is read, and
/// single community files the user imported, which are never more than suggestions.
/// </summary>
public static class BiosProfileStore
{
    public const string PackageName = "bios-profiles.json";
    public const int MaxCommunity = 100;

    private static string Dir => AppPaths.Sub("bios", "profiles");
    private static string CommunityDir => AppPaths.Sub("bios", "profiles", "community");
    private static string PackagePath => Path.Combine(Dir, PackageName);

    /// <summary>The key packages must be signed with. Tests use their own.</summary>
    internal static string PublicKey { get; set; } = AppInfo.BiosProfileSigningPublicKey;

    /// <summary>False until the owner has set up a signing key: nothing is downloaded then, because nothing could be trusted.</summary>
    public static bool CanUpdate => PublicKey.Length > 0;

    public static bool Verify(byte[] data, string signature, string publicKey)
    {
        if (publicKey.Length == 0) return false;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return ecdsa.VerifyData(data, Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return false; }
    }

    /// <summary>Checks the signature first, and only then reads what was signed.</summary>
    internal static BiosProfilePackage Open(byte[] data, string signature)
    {
        if (data.Length > BiosProfiles.MaxBytes) throw new InvalidDataException("The profile package is too large.");
        if (!Verify(data, signature, PublicKey)) throw new InvalidDataException("The profile package isn't signed by Amethyst, so it was not used.");
        return Check(data);
    }

    /// <summary>Everything about a package except who signed it. Also used by the release tool, before signing.</summary>
    public static BiosProfilePackage Check(byte[] data)
    {
        var p = BiosProfiles.Read<BiosProfilePackage>(data, "profile package");
        if (p.Schema != 1) throw new InvalidDataException("This profile package needs a newer version of Amethyst.");
        if (p.Sequence < 1) throw new InvalidDataException("The profile package has no sequence number.");
        if (p.Profiles == null || p.Revoked == null || p.Changes == null || p.Profiles.Count > BiosProfiles.MaxProfiles || p.Profiles.Any(x => x == null) || p.Revoked.Any(x => x == null)) throw new InvalidDataException("The profile package is incomplete or too large.");
        var errors = p.Profiles.SelectMany(x => BiosProfiles.Validate(x).Select(e => $"{x.Id}: {e}")).ToList();
        errors.AddRange(p.Profiles.GroupBy(x => x.Id).Where(g => g.Count() > 1).Select(g => $"{g.Key} is in the package {g.Count()} times."));
        if (errors.Count > 0) throw new InvalidDataException(string.Join("\n", errors.Take(20)));
        return p;
    }

    /// <summary>The installed package, or null. Its signature is checked again: anything running as this user can write to the data folder.</summary>
    public static BiosProfilePackage? Official()
    {
        if (!File.Exists(PackagePath)) return null;
        try { return Open(File.ReadAllBytes(PackagePath), File.ReadAllText(PackagePath + ".sig")); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Log.Warn("BIOS profile package not used: " + ex.Message);
            return null;
        }
    }

    /// <summary>Installs a package if it is signed, valid and newer. Returns it, or null when the installed one is as new.</summary>
    internal static BiosProfilePackage? Install(byte[] data, string signature)
    {
        var package = Open(data, signature);
        var old = Official();
        if (old != null && package.Sequence < old.Sequence) throw new InvalidDataException($"The offered package ({package.Sequence}) is older than the installed one ({old.Sequence}), so it was not used.");
        if (old != null && package.Sequence == old.Sequence) return null;
        // The signature goes first: with the two out of step, the package counts as unsigned and the built-in profiles are used.
        Write(PackagePath + ".sig", Encoding.ASCII.GetBytes(signature.Trim()));
        Write(PackagePath, data);
        OperationHistory.Add("BIOS", $"Updated the BIOS profiles to package {package.Sequence}", OperationOutcome.Success, string.Join(" ", package.Changes.Take(5)));
        return package;
    }

    private static void Write(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }

    private static readonly SemaphoreSlim Updating = new(1, 1);

    /// <summary>Asks GitHub for a newer package. Does nothing at all without a signing key.</summary>
    public static async Task<BiosProfilePackage?> UpdateAsync(CancellationToken ct = default)
    {
        if (!CanUpdate) return null;
        await Updating.WaitAsync(ct);
        var tmp = Path.Combine(AppPaths.UpdateStaging, "bios-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var client = new GitHubClient();
            var signature = await client.DownloadStringAsync(Source + ".sig", ct);
            // Small and cheap: when it is the signature of what is installed, there is nothing new.
            if (File.Exists(PackagePath + ".sig") && Official() != null && File.ReadAllText(PackagePath + ".sig").Trim() == signature.Trim()) return null;
            await client.DownloadAsync(Source, tmp, null, ct);
            return Install(await File.ReadAllBytesAsync(tmp, ct), signature);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
            Updating.Release();
        }
    }

    internal static string Source { get; set; } = $"https://raw.githubusercontent.com/{AppInfo.Repository}/main/bios-profile-package/{PackageName}";

    // ---------- Community ----------

    public static List<BiosProfile> Community()
    {
        var list = new List<BiosProfile>();
        foreach (var f in Directory.EnumerateFiles(CommunityDir, "*.json").Order(StringComparer.Ordinal).Take(MaxCommunity))
        {
            try { list.Add(AsCommunity(BiosProfiles.Parse(File.ReadAllBytes(f)))); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { Log.Warn($"BIOS profile {Path.GetFileName(f)} not used: {ex.Message}"); }
        }
        return list;
    }

    /// <summary>What a file says about itself doesn't count: only Amethyst's signature makes a profile verified.</summary>
    private static BiosProfile AsCommunity(BiosProfile p)
    {
        p.Origin = BiosProfileOrigin.Community;
        p.Verification = BiosVerification.Unverified;
        return p;
    }

    /// <summary>Checks and keeps a community profile. Its settings are shown as unverified and are never ticked.</summary>
    public static BiosProfile Import(string path)
    {
        if (new FileInfo(path).Length > BiosProfiles.MaxBytes) throw new InvalidDataException("The file is too large to be a BIOS profile.");
        var data = File.ReadAllBytes(path);
        var p = BiosProfiles.Parse(data);
        if (BiosProfiles.BuiltIn.Any(b => b.Id == p.Id) || Official()?.Profiles.Any(b => b.Id == p.Id) == true) throw new InvalidDataException($"Amethyst already has a checked profile with the id {p.Id}.");
        if (Official() is { } official && official.Revoked.FirstOrDefault(r => BiosProfiles.IsRevoked(p, [r])) is { } revoked) throw new InvalidDataException("This profile was withdrawn: " + (revoked.Reason.Length > 0 ? revoked.Reason : "no reason given") + ".");
        if (Community().Count >= MaxCommunity && !File.Exists(CommunityPath(p.Id))) throw new InvalidDataException($"There are already {MaxCommunity} imported profiles. Remove one first.");
        Write(CommunityPath(p.Id), data);
        return AsCommunity(p);
    }

    public static void Remove(string id)
    {
        if (Community().Any(p => p.Id == id)) File.Delete(CommunityPath(id));
    }

    /// <summary>Ids are small letters, digits, dots and dashes. "con" and the like aren't usable as file names, hence the prefix.</summary>
    private static string CommunityPath(string id) => Path.Combine(CommunityDir, "p-" + id + ".json");
}
