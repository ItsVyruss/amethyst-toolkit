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

    public static void Extract(string apbxPath, string destination)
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
                while (reader.MoveToNextEntry())
                {
                    var entry = reader.Entry;
                    if (entry.IsDirectory) continue;
                    var target = Path.GetFullPath(Path.Combine(destination, entry.Key ?? ""));
                    // Zip-slip guard: never write outside the destination folder.
                    if (!target.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"The archive contains an unsafe path: {entry.Key}");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    reader.WriteEntryToFile(target, new ExtractionOptions { Overwrite = true });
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
}
