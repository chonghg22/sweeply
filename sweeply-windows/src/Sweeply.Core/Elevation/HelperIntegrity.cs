using System.Runtime.InteropServices;

namespace Sweeply.Core.Elevation;

/// <summary>
/// 관리자 도우미가 <b>관리자로 올라온 직후</b>, 요청을 받기 전에 하는 자기 점검.
/// 도우미는 사용자가 쓸 수 있는 설치 폴더(<c>%LOCALAPPDATA%\Programs\Sweeply</c>)에 있으므로:
/// <list type="bullet">
/// <item>DLL을 자기 폴더에서 찾지 않는다: 링커 <c>/DEPENDENTLOADFLAG:0x800</c>(정적 가져오기도 System32만), 시작하자마자
///   <c>SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32)</c>, P/Invoke는 <c>DefaultDllImportSearchPaths(System32)</c>. 지연 로드 없음.</item>
/// <item>NativeAOT 단일 파일일 때 폴더에 DLL · <c>.local</c>(DotLocal 리디렉션) · 매니페스트 · 설정 파일이 있으면 거부(심어 둔 것으로 본다).</item>
/// <item>자기 exe와 경로의 폴더가 정션 · 링크가 아닌지 핸들로 확인한다.</item>
/// </list>
/// 바꿔치기한 exe는 스스로를 점검하지 않으므로, 도우미 exe 자체의 확인은 앱이 UAC 전에 한다(<see cref="HelperLauncher"/>의 해시).
/// 남는 위험: 앱 본체까지 바꾸거나 악성 프로그램이 자기 UAC 창을 직접 띄우는 경우(README 안전 절).
/// </summary>
public static partial class HelperIntegrity
{
    public const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x800;

    /// <summary>프로세스의 DLL 검색을 System32로 제한한다(도우미 Main의 첫 줄).</summary>
    public static bool RestrictDllSearch() => SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);

    /// <summary>폴더에 있으면 안 되는 것(단일 파일 도우미 옆)</summary>
    private static readonly string[] Planted = [".dll", ".local", ".manifest", ".config", ".deps.json", ".runtimeconfig.json"];

    /// <summary>문제가 없으면 null, 있으면 이유. <paramref name="singleFile"/>: NativeAOT 단일 파일(배포본)일 때만 폴더 위생을 본다.</summary>
    public static string? Check(string? exePath, bool singleFile)
    {
        if (exePath is null) return "도우미 경로를 알 수 없음";
        var (pin, error) = PinnedExecutable.Open(exePath, checkAcl: false, what: "관리자 도우미");
        if (pin is null) return "도우미 위치 확인 실패: " + error;
        using (pin)
        {
            if (!string.Equals(Path.GetFileName(pin.FinalPath), HelperLauncher.HelperFileName, StringComparison.OrdinalIgnoreCase))
                return "도우미 파일 이름이 다름";
            if (!singleFile) return null;
            foreach (var entry in Directory.EnumerateFileSystemEntries(pin.Directory))
            {
                string name = Path.GetFileName(entry);
                if (Planted.Any(ext => name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                    return $"도우미 폴더에 있으면 안 되는 파일이 있음({name})";
            }
        }
        return null;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetDefaultDllDirectories(uint flags);
}
