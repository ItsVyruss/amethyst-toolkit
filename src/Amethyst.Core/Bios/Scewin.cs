using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Bios;

/// <summary>What was found about a SCEWIN_64.exe on disk.</summary>
public sealed class ScewinTool
{
    public string ExePath { get; init; } = "";
    public string Folder => Path.GetDirectoryName(ExePath) ?? "";
    public string? Signer { get; init; }
    public bool SignatureValid { get; init; }
    public List<string> MissingFiles { get; init; } = [];
    /// <summary>Whether it is a 64-bit Intel/AMD program on such a Windows. Its driver can't be loaded anywhere else.</summary>
    public bool RightArchitecture { get; init; } = true;

    /// <summary>Why it can't be used, or null when it can.</summary>
    public string? Problem => !File.Exists(ExePath) ? "SCEWIN_64.exe was not found at the saved location."
        : !SignatureValid ? "SCEWIN_64.exe is not signed by AMI (or its signature is invalid), so Amethyst will not run it."
        : !RightArchitecture ? "SCEWIN_64.exe and its driver only work on 64-bit Windows for Intel and AMD processors."
        : MissingFiles.Count > 0 ? $"{string.Join(" and ", MissingFiles)} must be in the same folder as SCEWIN_64.exe."
        : null;

    public bool Usable => Problem == null;
}

/// <summary>
/// Finds and verifies AMI's SCEWIN (AMISCE for Windows). It is proprietary AMI software that motherboard vendors
/// ship with their own tools (MSI Center, for example) and that Amethyst may not redistribute, so it is never
/// bundled or downloaded: the user points Amethyst at a copy they already have. A copy only runs if its
/// Authenticode signature is valid and was issued to AMI.
/// </summary>
public static class Scewin
{
    public const string ExeName = "SCEWIN_64.exe";
    public static readonly string[] DriverFiles = ["amifldrv64.sys", "amigendrv64.sys"];

    /// <summary>Signer names AMI has used: "AMI US HOLDINGS INC" (current) and "American Megatrends".</summary>
    private static readonly string[] AmiSigners = ["AMI US HOLDINGS INC", "American Megatrends"];

    /// <summary>
    /// A folder in Amethyst's data folder for your own copy of SCEWIN (exe and both drivers). Like everything
    /// there, it survives app updates. Amethyst never puts anything in it; you do.
    /// </summary>
    public static string LocalFolder => AppPaths.Sub("bios", "scewin");

    /// <summary>The saved location, then the local folder, then a quick look where vendor tools install it.</summary>
    public static ScewinTool? Locate()
    {
        var saved = AppSettings.Current.ScewinPath;
        if (!string.IsNullOrWhiteSpace(saved)) return Inspect(saved);
        var local = Path.Combine(LocalFolder, ExeName);
        if (File.Exists(local)) return Inspect(local);
        foreach (var root in CandidateRoots())
        {
            var found = Find(root, depth: 4);
            if (found != null)
            {
                Log.Info($"SCEWIN found at {found}");
                return Inspect(found);
            }
        }
        return null;
    }

    private static IEnumerable<string> CandidateRoots()
    {
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            if (pf.Length > 0) yield return Path.Combine(pf, "MSI");
    }

    private static string? Find(string dir, int depth)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            var direct = Path.Combine(dir, ExeName);
            if (File.Exists(direct)) return direct;
            if (depth == 0) return null;
            foreach (var sub in Directory.EnumerateDirectories(dir))
                if (Find(sub, depth - 1) is { } hit) return hit;
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
        return null;
    }

    public static ScewinTool Inspect(string exePath)
    {
        if (!File.Exists(exePath)) return new ScewinTool { ExePath = exePath };
        var (valid, signer) = VerifySignature(exePath);
        var folder = Path.GetDirectoryName(exePath)!;
        return new ScewinTool
        {
            ExePath = exePath,
            SignatureValid = valid,
            RightArchitecture = RuntimeInformation.OSArchitecture == Architecture.X64 && IsX64(exePath),
            Signer = signer,
            MissingFiles = DriverFiles.Where(f => !File.Exists(Path.Combine(folder, f))).ToList(),
        };
    }

    /// <summary>The machine type in the program's header.</summary>
    internal static bool IsX64(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            using var pe = new System.Reflection.PortableExecutable.PEReader(s);
            return pe.PEHeaders.CoffHeader.Machine == System.Reflection.PortableExecutable.Machine.Amd64;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>What runs SCEWIN. The tests put a pretend BIOS here, so they never start the real one.</summary>
    internal static Func<string, bool, string, string, CancellationToken, Task<ScewinRun>> Runner { get; set; } = RunAsync;

    /// <summary>Checks the file's Authenticode signature with Windows and that the signer is AMI.</summary>
    public static (bool Valid, string? Signer) VerifySignature(string path)
    {
        string? signer = null;
        try
        {
#pragma warning disable SYSLIB0057 // only used to read the signer's name; trust is decided by WinVerifyTrust below
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            signer = cert.GetNameInfo(X509NameType.SimpleName, false);
        }
        catch { return (false, null); }
        var trusted = WinTrust.Verify(path);
        var isAmi = AmiSigners.Any(a => signer?.Contains(a, StringComparison.OrdinalIgnoreCase) == true);
        return (trusted && isAmi, signer);
    }

    /// <summary>
    /// Runs SCEWIN on a private copy in a work folder (exe and drivers copied there, signatures checked again on the
    /// copy that actually runs), with the script named nvram.txt beside it. Output and errors go to a log file.
    /// </summary>
    internal static async Task<ScewinRun> RunAsync(string exePath, bool import, string scriptPath, string logLabel, CancellationToken ct = default)
    {
        var work = Path.Combine(AppPaths.Sub("bios", "work"), Guid.NewGuid().ToString("N")[..8]);
        FileGuard.CreatePrivateFolder(work);
        try
        {
            var folder = Path.GetDirectoryName(exePath)!;
            foreach (var f in DriverFiles.Prepend(ExeName))
            {
                var src = f == ExeName ? exePath : Path.Combine(folder, f);
                if (!File.Exists(src)) throw new FileNotFoundException($"{f} is missing next to SCEWIN_64.exe.");
                File.Copy(src, Path.Combine(work, f));
            }
            // Checked again on the copy that runs, and held from before the check until it ends, so nothing can be
            // swapped in between. Its driver files are not held, in case SCEWIN opens them for writing; only
            // administrators can write in this folder.
            using var guard = new FileGuard([Path.Combine(work, ExeName)]);
            if (!VerifySignature(Path.Combine(work, ExeName)).Valid)
                // Not UnauthorizedAccessException: that is shown to the user as "needs administrator rights".
                throw new InvalidOperationException("SCEWIN_64.exe is not signed by AMI, so it was not run.");
            var script = Path.Combine(work, "nvram.txt");
            if (import) File.Copy(scriptPath, script);
            var args = import ? "/i /s nvram.txt" : "/o /s nvram.txt";
            var psi = new ProcessStartInfo(Path.Combine(work, ExeName), args)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            };
            var started = DateTime.Now;
            var result = await ProcessRunner.RunAsync(psi, TimeSpan.FromMinutes(3), ct);
            var log = WriteLog(logLabel, $"SCEWIN_64.exe {args}", started, result);
            if (!import && File.Exists(script)) File.Copy(script, scriptPath, overwrite: true);
            return new ScewinRun(result, log, !import && File.Exists(script));
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (Exception ex) { Log.Warn("Could not remove SCEWIN work folder: " + ex.Message); }
        }
    }

    private static string WriteLog(string label, string command, DateTime started, ProcessResult r)
    {
        var path = Path.Combine(AppPaths.Sub("bios", "logs"), $"{started:yyyyMMdd-HHmmss}-{label}.log");
        var text = new StringBuilder()
            .AppendLine($"{started:yyyy-MM-dd HH:mm:ss}  {command}")
            .AppendLine($"Exit code: {(r.TimedOut ? "timed out" : r.ExitCode)}")
            .AppendLine().AppendLine(r.Output.TrimEnd())
            .AppendLine(r.Error.Length > 0 ? "\n[stderr]\n" + r.Error.TrimEnd() : "");
        File.WriteAllText(path, text.ToString());
        return path;
    }

    private static class WinTrust
    {
        private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FileInfo
        {
            public uint cbStruct;
            public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Data
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref Data data);

        public static bool Verify(string path)
        {
            var file = new FileInfo { cbStruct = (uint)Marshal.SizeOf<FileInfo>(), pcwszFilePath = path };
            var filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
            try
            {
                Marshal.StructureToPtr(file, filePtr, false);
                var data = new Data
                {
                    cbStruct = (uint)Marshal.SizeOf<Data>(),
                    dwUIChoice = 2,          // WTD_UI_NONE
                    fdwRevocationChecks = 0, // WTD_REVOKE_NONE: works offline
                    dwUnionChoice = 1,       // WTD_CHOICE_FILE
                    pFile = filePtr,
                    dwStateAction = 0,
                    dwProvFlags = 0x1000,    // WTD_CACHE_ONLY_URL_RETRIEVAL: no network
                };
                return WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, ref data) == 0;
            }
            finally
            {
                Marshal.DestroyStructure<FileInfo>(filePtr);
                Marshal.FreeHGlobal(filePtr);
            }
        }
    }
}

internal sealed record ScewinRun(ProcessResult Result, string LogPath, bool Exported)
{
    public string Output => Result.Combined;

    /// <summary>SCEWIN's warning and error lines, e.g. "WARNING : Cannot update protected variable AMD_PBS_SETUP".</summary>
    public List<string> Problems => Output.Split('\n').Select(l => l.Trim())
        .Where(l => l.StartsWith("WARNING", StringComparison.OrdinalIgnoreCase) || l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase)
                    || l.Contains("Unable to load", StringComparison.OrdinalIgnoreCase) || l.Contains("not compatible", StringComparison.OrdinalIgnoreCase) || l.Contains("not supported", StringComparison.OrdinalIgnoreCase)
                    || l.Contains("unmatched question", StringComparison.OrdinalIgnoreCase) || l.Contains("does not match", StringComparison.OrdinalIgnoreCase)
                    || l.Contains("identification failed", StringComparison.OrdinalIgnoreCase))
        .Distinct().ToList();

    public bool NotModified => Output.Contains("System configuration not modified", StringComparison.OrdinalIgnoreCase);
}
