using Sweeply.Core;
using Sweeply.Core.Elevation;

namespace Sweeply.Elevate;

/// <summary>
/// sweeply-elevate.exe — 관리자 도우미(Sweeply.exe 옆에 설치). 앱이 UAC로 한 번 띄우고, 요청 하나(남은 흔적 정리 · 모든 사용자 앱 제거)를 처리한 뒤 끝난다.
/// 인자는 정확히 <c>--pipe sweeply-elevate-&lt;32자리 16진수&gt; --parent &lt;앱 PID&gt;</c>뿐이다(경로 · 항목을 명령 줄로 받지 않는다).
/// 파이프로 요청 하나를 받아 <see cref="ElevatedService"/>로 처리하고 끝난다. 남은 흔적 위치 · 레지스트리는 이 PC의 실제 위치(<see cref="LeftoverEnvironment.Current"/>)만 쓴다.
/// 부모 PID의 실행 파일이 이 도우미와 같은 폴더가 아니면 연결을 끊는다.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var service = new ElevatedService(LeftoverEnvironment.Current);
        return ElevatedHost.RunAsync(args, service, trustedParent: ElevatedHost.SameFolderParent).GetAwaiter().GetResult();
    }
}
