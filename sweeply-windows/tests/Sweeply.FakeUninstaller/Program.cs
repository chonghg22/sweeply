using System.Diagnostics;
using Microsoft.Win32;

// 가짜 제거 프로그램: --key <HKCU\Software\SweeplyTests\… 아래 Uninstall 키> --main <설치 폴더의 본체 파일>
//   [--wait <초>]  잠깐 기다린다(제거 진행 화면 캡처용)
//   [--relaunch]   NSIS처럼 자기 자신을 자식으로 다시 띄우고 바로 끝난다(Sweeply가 자식까지 기다리는지 시험)
//   [--cancel]     사용자가 '취소'를 누른 것처럼 아무것도 하지 않고 끝난다
//   [--argv-out <파일>]  받은 명령 줄(원문)과 인자를 이 파일에 적는다(sweeply-tests- 임시 폴더 안만) — 인자 주입 시험용
//   --machine-key <SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\SweeplyTestFixture-…>
//                  --key 대신: CI 관리자 러너에서 시험용으로 "컴퓨터 전체 설치"한 가짜 앱의 HKLM 키(이 접두만)
// 본체 파일 하나와 Uninstall 키만 지우고, 설정 · 캐시 · 플러그인 폴더는 일부러 남긴다(남은 흔적).
static string? Arg(string[] a, string n) { int i = Array.IndexOf(a, n); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

const string MachineFixturePrefix = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\SweeplyTestFixture-";
string? key = Arg(args, "--key");
string? machineKey = Arg(args, "--machine-key");
string? main = Arg(args, "--main");
bool userOk = key is not null && key.StartsWith(@"Software\SweeplyTests\", StringComparison.OrdinalIgnoreCase);
bool machineOk = machineKey is not null && machineKey.StartsWith(MachineFixturePrefix, StringComparison.OrdinalIgnoreCase)
                 && !machineKey.Contains("..", StringComparison.Ordinal) && machineKey.IndexOf('\\', MachineFixturePrefix.Length) < 0;
if ((!userOk && !machineOk) || main is null || !main.Contains("sweeply-", StringComparison.OrdinalIgnoreCase))
    return 2; // 시험 영역 밖은 절대 건드리지 않는다

if (Arg(args, "--argv-out") is { } argvOut)
{
    if (!argvOut.Contains("sweeply-tests-", StringComparison.OrdinalIgnoreCase)) return 2;
    File.WriteAllLines(argvOut, [Environment.CommandLine, .. args]);
}
if (Arg(args, "--env-out") is { } envOut)
{
    if (!envOut.Contains("sweeply-tests-", StringComparison.OrdinalIgnoreCase)) return 2;
    var lines = new List<string> { "CWD=" + Environment.CurrentDirectory };
    foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables()) lines.Add($"{e.Key}={e.Value}");
    File.WriteAllLines(envOut, lines);
}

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
if (userOk) Registry.CurrentUser.DeleteSubKeyTree(key!, throwOnMissingSubKey: false);
else
{
    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
    hklm.DeleteSubKeyTree(machineKey!, throwOnMissingSubKey: false);
}
return 0;
