using System.Runtime.InteropServices;

// P/Invoke DLL은 System32에서만 찾는다(앱 · 도우미 폴더에 심어 둔 같은 이름의 DLL을 읽지 않게)
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
