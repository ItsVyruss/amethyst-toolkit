using System.Security.AccessControl;
using System.Security.Principal;

namespace Amethyst.Core.Infrastructure;

/// <summary>
/// Keeps files exactly as they were checked until they have been used. A program whose signature was just verified could
/// otherwise be swapped by something else running as this user before the elevated worker starts it.
/// </summary>
public sealed class FileGuard : IDisposable
{
    private readonly List<FileStream> _held = [];

    /// <summary>Opens the files so that others can read and run them, but not change, rename or delete them.</summary>
    public FileGuard(IEnumerable<string> files)
    {
        try { foreach (var f in files) _held.Add(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read, 1)); }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        foreach (var f in _held) f.Dispose();
        _held.Clear();
    }

    /// <summary>
    /// Creates a new folder. For the elevated worker, only administrators may write in it, so nothing can be put next to
    /// a program that is about to run there with administrator rights.
    /// </summary>
    public static void CreatePrivateFolder(string path)
    {
        if (Directory.Exists(path)) throw new IOException($"{path} already exists.");
        if (!Admin.IsElevated) { Directory.CreateDirectory(path); return; }
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        void Allow(WellKnownSidType who, FileSystemRights what) => security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who, null), what,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        Allow(WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl);
        Allow(WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl);
        Allow(WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute);
        new DirectoryInfo(path).Create(security);
    }
}
