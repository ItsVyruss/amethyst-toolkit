using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Amethyst.Core.Gpu;

/// <summary>
/// Checks a file's Authenticode signature with Windows' own WinVerifyTrust (chain to a trusted root, not revoked,
/// file unchanged since signing) and who signed it.
/// </summary>
public static class Authenticode
{
    public sealed record Result(bool Valid, string? Signer, string Message);

    public static Result Verify(string file, string expectedOrganisation)
    {
        if (!File.Exists(file)) return new Result(false, null, "The file is missing.");
        var any = VerifyAny(file);
        if (!any.Valid) return any;
        if (!string.Equals(any.Signer, expectedOrganisation, StringComparison.OrdinalIgnoreCase))
            return new Result(false, any.Signer, $"It's signed by \"{any.Signer ?? "someone without a name"}\", not {expectedOrganisation}. It was not used.");
        return any;
    }

    /// <summary>Checks the signature without expecting a particular signer. Also reads driver catalogs (.cat).</summary>
    public static Result VerifyAny(string file)
    {
        if (!File.Exists(file)) return new Result(false, null, "The file is missing.");
        var status = WinVerifyTrust(file);
        if (status != 0) return new Result(false, null, $"Windows says the signature isn't valid (0x{status:X8}). The file may be damaged or changed; it was not used.");
        string? subject;
        try
        {
#pragma warning disable SYSLIB0057 // reading the signer of a signed PE file has no non-obsolete replacement
            using var cert = X509Certificate.CreateFromSignedFile(file);
#pragma warning restore SYSLIB0057
            subject = cert.Subject;
        }
        catch (Exception ex) { return new Result(false, null, "The signer couldn't be read: " + ex.Message); }
        var org = Organisation(subject);
        return new Result(true, org ?? subject, $"Signed by {org ?? subject}.");
    }

    public static string ExpectedSigner(GpuVendor v) => v == GpuVendor.Nvidia ? "NVIDIA Corporation" : "Advanced Micro Devices, Inc.";

    /// <summary>The O= part of a certificate subject.</summary>
    public static string? Organisation(string subject)
    {
        foreach (var part in SplitDn(subject))
        {
            var p = part.Trim();
            if (p.StartsWith("O=", StringComparison.OrdinalIgnoreCase)) return p[2..].Trim().Trim('"');
        }
        return null;
    }

    private static IEnumerable<string> SplitDn(string dn)
    {
        var quoted = false;
        var start = 0;
        for (var i = 0; i < dn.Length; i++)
        {
            if (dn[i] == '"') quoted = !quoted;
            else if (dn[i] == ',' && !quoted) { yield return dn[start..i]; start = i + 1; }
        }
        yield return dn[start..];
    }

    // ---- WinVerifyTrust ----

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustData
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
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref TrustData data);

    private static int WinVerifyTrust(string path)
    {
        var info = new FileInfo { cbStruct = (uint)Marshal.SizeOf<FileInfo>(), pcwszFilePath = path };
        var pInfo = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
        try
        {
            Marshal.StructureToPtr(info, pInfo, false);
            var data = new TrustData
            {
                cbStruct = (uint)Marshal.SizeOf<TrustData>(),
                dwUIChoice = 2,            // WTD_UI_NONE
                fdwRevocationChecks = 1,   // WTD_REVOKE_WHOLECHAIN
                dwUnionChoice = 1,         // WTD_CHOICE_FILE
                pFile = pInfo,
                dwProvFlags = 0x80,        // WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
            };
            var action = GenericVerifyV2;
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data);
        }
        finally
        {
            Marshal.DestroyStructure<FileInfo>(pInfo);
            Marshal.FreeHGlobal(pInfo);
        }
    }
}
