using System.Runtime.InteropServices;

// Every native import in this assembly is a Windows system DLL. Without this, Windows looks beside
// ddcmux.exe first, so a planted dxva2.dll in a Downloads folder would be loaded and run. The linker
// setting in DdcMux.Cli.csproj does the same for the DLLs Windows loads before ddcmux starts.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
