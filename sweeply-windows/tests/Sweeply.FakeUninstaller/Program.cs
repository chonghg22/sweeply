using System.Diagnostics;
using Microsoft.Win32;

// 가짜 제거 프로그램: --key <HKCU\Software\SweeplyTests\… 아래 Uninstall 키> --main <설치 폴더의 본체 파일>
//   [--wait <초>]  잠깐 기다린다(제거 진행 화면 캡처용)
//   [--relaunch]   NSIS처럼 자기 자신을 자식으로 다시 띄우고 바로 끝난다(Sweeply가 자식까지 기다리는지 시험)
//   [--cancel]     사용자가 '취소'를 누른 것처럼 아무것도 하지 않고 끝난다
// 본체 파일 하나와 Uninstall 키만 지우고, 설정 · 캐시 · 플러그인 폴더는 일부러 남긴다(남은 흔적).
static string? Arg(string[] a, string n) { int i = Array.IndexOf(a, n); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

string? key = Arg(args, "--key");
string? main = Arg(args, "--main");
if (key is null || main is null || !key.StartsWith(@"Software\SweeplyTests\", StringComparison.OrdinalIgnoreCase)
    || !main.Contains("sweeply-", StringComparison.OrdinalIgnoreCase))
    return 2; // 시험 영역 밖은 절대 건드리지 않는다

if (args.Contains("--relaunch"))
{
    var rest = args.Where(x => x != "--relaunch").ToList();
    var psi = new ProcessStartInfo(Environment.ProcessPath!, rest) { UseShellExecute = false };
    Process.Start(psi);
    return 0;
}
if (Arg(args, "--wait") is { } w) Thread.Sleep(TimeSpan.FromSeconds(double.Parse(w, System.Globalization.CultureInfo.InvariantCulture)));
else Thread.Sleep(800);
if (args.Contains("--cancel")) return 1602;

if (File.Exists(main)) File.Delete(main);
Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
return 0;
