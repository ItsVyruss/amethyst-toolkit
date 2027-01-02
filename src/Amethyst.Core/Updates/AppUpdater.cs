using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;

namespace Amethyst.Core.Updates;

public sealed class AppUpdate
{
    public string Version { get; init; } = "";
    public string Notes { get; init; } = "";
    public string ReleaseUrl { get; init; } = "";
    public DateTime? Published { get; init; }
    public GitHubAsset Package { get; init; } = new();
    public GitHubAsset Checksums { get; init; } = new();
    public GitHubAsset? Signature { get; init; }
    public bool IsInstaller { get; init; }
}

public sealed class UpdateVerificationException(string message) : Exception(message);

/// <summary>
/// Self-update from GitHub Releases. Releases ship only the portable zip (older ones also had a setup exe, which
/// installed copies still prefer when it's there). A release must contain a package plus a
/// SHA256SUMS.txt; if a signing key is configured in <see cref="AppInfo"/>, SHA256SUMS.txt.sig too.
/// Nothing downloaded is run or extracted until its SHA-256 matches. Settings, imported profiles and
/// backups live outside the program folder, so updates never touch them.
/// </summary>
public static class AppUpdater
{
    public const string ChecksumsName = "SHA256SUMS.txt";
    public const string SignatureName = "SHA256SUMS.txt.sig";

    public static string PortableAssetName(string version) => $"AmethystToolkit-{version}-portable-win-x64.zip";
    public static string InstallerAssetName(string version) => $"AmethystToolkit-{version}-setup-win-x64.exe";

    /// <summary>Returns the update, or null when this is the latest version.</summary>
    public static async Task<AppUpdate?> CheckAsync(CancellationToken ct = default)
    {
        var (owner, repo) = GitHubClient.ParseRepository(AppInfo.Repository)!.Value;
        var release = await new GitHubClient().LatestReleaseAsync(owner, repo, ct);
        var settings = AppSettings.Current;
        settings.LastUpdateCheck = DateTime.Now;
        settings.Save();
        return Select(release, AppInfo.Version, AppPaths.IsInstalled);
    }

    public static AppUpdate? Select(GitHubRelease release, string currentVersion, bool installed)
    {
        var version = release.Tag.TrimStart('v', 'V');
        if (VersionCompare.Compare(version, currentVersion) <= 0) return null;
        var checksums = release.Assets.FirstOrDefault(a => a.Name == ChecksumsName)
                        ?? throw new UpdateVerificationException($"Release {version} has no {ChecksumsName}, so it cannot be verified.");
        var installer = release.Assets.FirstOrDefault(a => a.Name == InstallerAssetName(version));
        var portable = release.Assets.FirstOrDefault(a => a.Name == PortableAssetName(version));
        var package = installed ? installer ?? portable : portable;
        if (package == null)
            throw new UpdateVerificationException($"Release {version} does not include a {(installed ? "setup or portable" : "portable")} package for this build.");
        return new AppUpdate
        {
            Version = version, Notes = release.Body, ReleaseUrl = release.HtmlUrl, Published = release.Published,
            Package = package, Checksums = checksums, Signature = release.Assets.FirstOrDefault(a => a.Name == SignatureName),
            IsInstaller = package == installer,
        };
    }

    /// <summary>Downloads and verifies the package. Returns the verified file path.</summary>
    public static async Task<string> DownloadAsync(AppUpdate update, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var client = new GitHubClient();
        var dir = Path.Combine(AppPaths.UpdateStaging, update.Version);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);

        var sumsPath = Path.Combine(dir, ChecksumsName);
        await client.DownloadAsync(update.Checksums.Url, sumsPath, null, ct);
        var sumsBytes = await File.ReadAllBytesAsync(sumsPath, ct);

        if (!string.IsNullOrEmpty(AppInfo.ReleaseSigningPublicKey))
        {
            if (update.Signature == null) throw new UpdateVerificationException("This release is not signed, so it was not installed.");
            var sig = (await client.DownloadStringAsync(update.Signature.Url, ct)).Trim();
            if (!VerifySignature(sumsBytes, sig, AppInfo.ReleaseSigningPublicKey))
                throw new UpdateVerificationException("The release signature is not valid. The update was not installed.");
        }

        var expected = ParseChecksums(Encoding.UTF8.GetString(sumsBytes)).GetValueOrDefault(update.Package.Name)
                       ?? throw new UpdateVerificationException($"{ChecksumsName} has no entry for {update.Package.Name}.");
        var packagePath = Path.Combine(dir, update.Package.Name);
        var actual = await client.DownloadAsync(update.Package.Url, packagePath, progress, ct);
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase)
            || update.Package.Digest is { } d && d.StartsWith("sha256:", StringComparison.Ordinal) && !d[7..].Equals(actual, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(packagePath);
            throw new UpdateVerificationException("The download's SHA-256 does not match the published checksum. It was deleted and not installed.");
        }
        Log.Info($"Update {update.Version} downloaded and verified ({actual})");
        return packagePath;
    }

    /// <summary>Parses "hash  filename" lines (sha256sum format; a leading '*' on the name is allowed).</summary>
    public static Dictionary<string, string> ParseChecksums(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split((char[])[' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || parts[0].Length != 64 || !parts[0].All(Uri.IsHexDigit)) continue;
            map[parts[1].Trim().TrimStart('*')] = parts[0].ToLowerInvariant();
        }
        return map;
    }

    public static bool VerifySignature(byte[] data, string signatureBase64, string publicKeyBase64)
    {
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
            return ecdsa.VerifyData(data, Convert.FromBase64String(signatureBase64), HashAlgorithmName.SHA256);
        }
        catch (Exception ex)
        {
            Log.Error("Signature check failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Starts installing a verified package. The caller must exit the app right after this returns.
    /// Installer builds run the setup silently; portable builds hand off to the new exe, which waits for this
    /// process to close, copies itself over the old files and relaunches.
    /// </summary>
    public static void Install(AppUpdate update, string verifiedPackage)
    {
        ReadOnlySession.Guard("install updates");
        if (update.IsInstaller)
        {
            using var setup = Process.Start(new ProcessStartInfo(verifiedPackage, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS") { UseShellExecute = true });
            return;
        }
        var target = AppPaths.ExeDirectory.TrimEnd('\\');
        var probe = Path.Combine(target, ".write-test");
        try { File.WriteAllText(probe, ""); File.Delete(probe); }
        catch { throw new UnauthorizedAccessException($"Amethyst Toolkit cannot write to {target}. Move the portable folder somewhere you own, or download the update manually."); }

        var extractDir = Path.Combine(Path.GetDirectoryName(verifiedPackage)!, "package");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
        ZipFile.ExtractToDirectory(verifiedPackage, extractDir);
        var newExe = Directory.EnumerateFiles(extractDir, "AmethystToolkit.exe", SearchOption.AllDirectories).FirstOrDefault()
                     ?? throw new UpdateVerificationException("The update package does not contain AmethystToolkit.exe.");
        var source = Path.GetDirectoryName(newExe)!;
        using var next = Process.Start(new ProcessStartInfo(newExe, $"--finish-update --pid {Environment.ProcessId} --source \"{source}\" --target \"{target}\"")
        {
            UseShellExecute = false,
            WorkingDirectory = source,
        });
    }

    /// <summary>
    /// Runs inside the new exe: waits for the old process, copies the new files over the old ones, and relaunches.
    /// Every file it replaces is moved aside first; if any copy fails, everything is put back, so the folder is
    /// either fully updated or exactly as it was. The app is relaunched either way.
    /// </summary>
    public static int FinishPortableUpdate(int pid, string source, string target)
    {
        // This exe runs from the staging folder; log into the real portable copy's data, not a Data folder
        // beside this exe that's deleted on the next start.
        if (File.Exists(Path.Combine(target, "portable.txt"))) AppPaths.OverrideDataRoot(Path.Combine(target, "Data"));
        var backupDir = Path.Combine(target, ".update-backup-" + Guid.NewGuid().ToString("N")[..8]);
        var replaced = new List<(string Dest, string Backup)>();
        var created = new List<string>();
        var ok = false;
        var oldStillOpen = false;
        var targetIsPortable = File.Exists(Path.Combine(target, "portable.txt"));
        try
        {
            try
            {
                using var old = Process.GetProcessById(pid);
                if (!old.WaitForExit(60000))
                {
                    oldStillOpen = true;
                    throw new IOException("The previous Amethyst Toolkit window did not close, so nothing was replaced.");
                }
            }
            catch (ArgumentException) { /* already exited */ }
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(source, file);
                if (!Copies(rel, targetIsPortable)) continue;
                var dest = Path.Combine(target, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                Retry(() =>
                {
                    if (File.Exists(dest) && !replaced.Any(r => r.Dest == dest))
                    {
                        var backup = Path.Combine(backupDir, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                        File.Move(dest, backup); // a running exe can be renamed but not overwritten
                        replaced.Add((dest, backup));
                    }
                    else if (!File.Exists(dest) && !created.Contains(dest) && !replaced.Any(r => r.Dest == dest)) created.Add(dest);
                    File.Copy(file, dest, overwrite: true);
                });
            }
            ok = true;
            Log.Info($"Portable update installed into {target}");
        }
        catch (Exception ex)
        {
            Log.Error("Finishing the portable update failed; putting the previous version back", ex);
            foreach (var path in created) { try { File.Delete(path); } catch (Exception rex) { Log.Error("Rollback: could not remove " + path, rex); } }
            foreach (var (dest, backup) in Enumerable.Reverse(replaced))
            {
                try { File.Move(backup, dest, overwrite: true); }
                catch (Exception rex) { Log.Error($"Rollback: could not restore {dest} (the previous file is at {backup})", rex); }
            }
        }
        if (ok || replaced.All(r => File.Exists(r.Dest)))
        {
            try { Directory.Delete(backupDir, true); } catch (Exception ex) { Log.Warn($"Could not remove {backupDir}: {ex.Message}"); }
        }
        if (!oldStillOpen) // it's still running: don't open a second copy
        {
            try
            {
                ReadOnlySession.Guard("start programs");
                Process.Start(new ProcessStartInfo(Path.Combine(target, "AmethystToolkit.exe")) { UseShellExecute = true, WorkingDirectory = target })?.Dispose();
            }
            catch (Exception ex)
            {
                Log.Error("Could not relaunch Amethyst Toolkit after the update", ex);
            }
        }
        return ok ? 0 : 1;

        static void Retry(Action action)
        {
            for (var attempt = 0; ; attempt++)
            {
                try { action(); return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20) { Thread.Sleep(500); }
            }
        }
    }

    /// <summary>
    /// Whether a file from the update package is copied into the program folder. Never a Data folder, and never
    /// portable.txt into a copy that doesn't have one: releases ship only the portable zip, and an installed copy
    /// updating from it must keep its data in %LOCALAPPDATA%, not turn portable and lose sight of its settings.
    /// </summary>
    internal static bool Copies(string relativePath, bool targetIsPortable) =>
        !relativePath.StartsWith("Data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        && (targetIsPortable || !relativePath.Equals("portable.txt", StringComparison.OrdinalIgnoreCase));

    /// <summary>Deletes leftovers from earlier updates (called at startup).</summary>
    public static void CleanStaging()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(AppPaths.UpdateStaging))
            {
                if (Environment.ProcessPath!.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                try { Directory.Delete(dir, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Could not remove {dir}: {ex.Message}"); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Could not clean update staging: " + ex.Message);
        }
    }
}
