using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace Amethyst.Core.Playbooks;

/// <summary>
/// An .apbx file is a 7-Zip archive. AME Wizard's documentation tells authors to encrypt it with the
/// password "malte"; unencrypted archives are accepted too.
/// </summary>
public static class ApbxArchive
{
    public const string Password = "malte";

    /// <summary>
    /// Limits far above any real playbook (Amethyst OS has about 1,500 files), so a damaged or hostile archive can't
    /// fill the drive.
    /// </summary>
    internal const int MaxEntries = 50_000;
    internal const long MaxUnpackedBytes = 4L << 30;

    /// <summary>
    /// Unpacks into a temporary folder next to <paramref name="destination"/> and moves it into place only once
    /// everything checked out, so a bad file never damages a playbook that is already there.
    /// </summary>
    public static void Extract(string apbxPath, string destination) => Extract(apbxPath, destination, MaxEntries, MaxUnpackedBytes);

    internal static void Extract(string apbxPath, string destination, int maxEntries, long maxBytes)
    {
        if (!File.Exists(apbxPath)) throw new FileNotFoundException("The playbook file no longer exists.", apbxPath);
        var staging = destination.TrimEnd('\\', '/') + ".unpacking-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Unpack(apbxPath, staging, maxEntries, maxBytes);
            if (Directory.Exists(destination)) Directory.Delete(destination, true);
            Directory.Move(staging, destination);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Infrastructure.Log.Warn("Temporary playbook files: " + ex.Message); }
        }
    }

    private static void Unpack(string apbxPath, string destination, int maxEntries, long maxBytes)
    {
        Exception? last = null;
        foreach (var password in new string?[] { Password, null })
        {
            try
            {
                if (Directory.Exists(destination)) Directory.Delete(destination, true);
                Directory.CreateDirectory(destination);
                var fullDest = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
                using var archive = SevenZipArchive.OpenArchive(apbxPath, new ReaderOptions { Password = password });
                // Read the archive front to back. Playbooks are solid 7z archives: opening each entry on its own
                // decompresses its solid block from the start again, which made a 1,500-file playbook take
                // about 100 s to import instead of under 1 s (measured Dec 2026).
                using var reader = archive.ExtractAllEntries();
                var buffer = new byte[81920];
                var entries = 0;
                long bytes = 0;
                while (reader.MoveToNextEntry())
                {
                    var entry = reader.Entry;
                    if (++entries > maxEntries) throw new InvalidDataException("The archive holds far more files than a playbook should. It was not imported.");
                    if (entry.IsDirectory) continue;
                    // The size in the header is checked before writing, and what is really written while writing, in case the header lies.
                    if (bytes + Math.Max(0, entry.Size) > maxBytes) throw TooLarge();
                    var target = Path.GetFullPath(Path.Combine(destination, entry.Key ?? ""));
                    // Zip-slip guard: never write outside the destination folder.
                    if (!target.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"The archive contains an unsafe path: {entry.Key}");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var from = reader.OpenEntryStream();
                    using var to = File.Create(target);
                    for (int n; (n = from.Read(buffer)) > 0; to.Write(buffer, 0, n))
                        if ((bytes += n) > maxBytes) throw TooLarge();
                }
                if (!Directory.EnumerateFiles(destination, "playbook.conf", SearchOption.AllDirectories).Any())
                    throw new InvalidDataException("The archive does not contain playbook.conf.");
                return;
            }
            catch (InvalidDataException) { throw; }
            catch (Exception ex)
            {
                last = ex;
            }
        }
        throw new InvalidDataException("Could not open the .apbx archive. It may be damaged or use a different password. (" + last?.Message + ")");
    }

    private static InvalidDataException TooLarge() => new("The archive unpacks to far more data than a playbook should. It was not imported.");
}
