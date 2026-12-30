// Windows' DLLs come from System32 only. Without this, a DLL of the same name next to the exe would be loaded instead,
// also into the elevated worker.
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
