using Sweeply.Core;
using Sweeply.Core.Elevation;

namespace Sweeply.Elevate;

/// <summary>
/// sweeply-elevate.exe — 다음 버전용 관리자 도우미. 1차 미리보기에서 빌드 또는 배포하지 않는다.
/// 인자는 정확히 <c>--pipe sweeply-elevate-&lt;32자리 16진수&gt; --parent &lt;앱 PID&gt;</c>뿐이다(경로 · 항목을 명령 줄로 받지 않는다).
/// 파이프로 요청 하나를 받아 <see cref="ElevatedService"/>로 처리하고 끝난다. 남은 흔적 위치는 이 PC의 실제 위치(<see cref="LeftoverEnvironment.Current"/>)만 쓴다.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var service = new ElevatedService(LeftoverEnvironment.Current);
        return ElevatedHost.RunAsync(args, service).GetAwaiter().GetResult();
    }
}
