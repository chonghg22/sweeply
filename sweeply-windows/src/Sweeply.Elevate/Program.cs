using System.Runtime.InteropServices;
using Sweeply.Core;
using Sweeply.Core.Elevation;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Sweeply.Elevate;

/// <summary>
/// sweeply-elevate.exe — 관리자 도우미(Sweeply.exe 옆에 설치). 앱이 UAC로 한 번 띄우고, 요청 하나(남은 흔적 정리 · 모든 사용자 앱 제거)를 처리한 뒤 끝난다.
/// 인자는 정확히 <c>--pipe sweeply-elevate-&lt;32자리 16진수&gt; --parent &lt;앱 PID&gt;</c>뿐이다(경로 · 항목을 명령 줄로 받지 않는다).
/// <list type="number">
/// <item>DLL 검색을 System32로 제한하고(<see cref="HelperIntegrity"/>), 자기 위치를 점검한다(실패하면 5).</item>
/// <item>자기 환경 변수를 최소 · 고정 값으로 바꾼다(사용자 환경 변수 제거, <see cref="ChildEnvironment"/>).</item>
/// <item>관리자 영역 .reg 백업은 <c>%ProgramData%\Sweeply</c>의 보호된 폴더에만 쓴다(못 만들면 6).</item>
/// <item>파이프로 요청 하나를 받아 <see cref="ElevatedService"/>로 처리한다. 부모 PID의 실행 파일이 이 도우미와 같은 폴더가 아니면 끊는다.</item>
/// </list>
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        HelperIntegrity.RestrictDllSearch();
        // 게시본(dotnet publish = NativeAOT 단일 파일)에서만 폴더 위생을 본다. 개발 빌드(시험이 쓰는 프레임워크 의존 exe)는 옆에 DLL이 있다.
#if SWEEPLY_SINGLE_FILE
        const bool singleFile = true;
#else
        const bool singleFile = false;
#endif
        if (HelperIntegrity.Check(Environment.ProcessPath, singleFile) is not null) return 5;
        string? temp = AdminFolders.UninstallTemp();
        string? backup = AdminFolders.RegistryBackup();
        if (temp is null || backup is null) return 6;
        ChildEnvironment.ApplyToCurrentProcess(temp);
        var env = LeftoverEnvironment.Current with { BackupFolder = backup };
        var service = new ElevatedService(env);
        return ElevatedHost.RunAsync(args, service, trustedParent: ElevatedHost.SameFolderParent).GetAwaiter().GetResult();
    }
}
