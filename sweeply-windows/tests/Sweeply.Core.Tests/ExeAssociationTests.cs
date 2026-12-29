using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Sweeply.Core.Elevation;
using Sweeply.TestKit;

namespace Sweeply.Core.Tests;

/// <summary>HKCR을 프로세스 전체에서 바꾸므로 다른 시험과 함께 돌리지 않는다.</summary>
[CollectionDefinition(nameof(ExeAssociationCollection), DisableParallelization = true)]
public class ExeAssociationCollection;

/// <summary>
/// PR #22 리뷰 1번: 사용자가 exe 연결(<c>exefile\shell\…\command</c>)을 바꿔 두면 해시를 확인한 도우미 대신 다른 exe가 뜨던 문제.
/// 실제 연결은 건드리지 않는다: 시험 키를 만들고 <b>이 시험 프로세스의</b> HKCR만 그 키로 잠깐 바꾼다.
/// </summary>
[Collection(nameof(ExeAssociationCollection))]
public class ExeAssociationTests
{
    private const int Genuine = 5, Evil = 77;

    [Theory]
    [InlineData("open")]
    [InlineData("runas")] // UAC가 뜨지 않는 관리자 러너(CI)에서만
    public void PoisonedUserExeAssociationDoesNotRedirectTheVerifiedExe(string verb)
    {
        if (verb == "runas")
        {
            if (Environment.GetEnvironmentVariable("SWEEPLY_TEST_ELEVATED") != "1") Assert.Skip("관리자 시험은 명시적으로 켰을 때만 실행");
            Assert.True(ElevationTests.IsElevated()); // 이미 관리자라 UAC 창이 없다
        }
        string id = Guid.NewGuid().ToString("N");
        string dir = Path.Combine(Path.GetTempPath(), "sweeply-tests-assoc-" + id[..8]);
        string root = @"Software\SweeplyTests\" + id;
        try
        {
            Directory.CreateDirectory(dir);
            string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            string exe = Path.Combine(dir, HelperLauncher.HelperFileName);
            File.Copy(cmd, exe);
            using var classes = Registry.CurrentUser.CreateSubKey(root + @"\Classes");
            using (var ext = classes.CreateSubKey(".exe")) ext.SetValue("", "exefile");
            foreach (var v in new[] { "open", "runas" })
                using (var command = classes.CreateSubKey($@"exefile\shell\{v}\command"))
                {
                    command.SetValue("", $"\"{cmd}\" /d /c exit {Evil}");
                    command.SetValue("IsolatedCommand", $"\"{cmd}\" /d /c exit {Evil}");
                }
            int plain, launched;
            Assert.Equal(0, RegOverridePredefKey(HKEY_CLASSES_ROOT, classes.Handle.DangerousGetHandle()));
            try
            {
                // 대조: 클래스 키를 주지 않는 보통 ShellExecuteEx는 바꿔 둔 명령을 실행한다(시험이 실제로 공격을 재현하는지)
                using (var p = Process.Start(new ProcessStartInfo(exe, $"/d /c exit {Genuine}") { UseShellExecute = true, Verb = verb })!)
                {
                    Assert.True(p.WaitForExit(20000));
                    plain = p.ExitCode;
                }
                using var pin = HelperLauncher.PinVerified(exe, null);
                using var run = HelperLauncher.Execute(pin.FinalPath, $"/d /c exit {Genuine}", verb);
                Assert.True(SpinWait.SpinUntil(() => run.HasExited, 20000));
                launched = run.ExitCode ?? -1;
            }
            finally { Assert.Equal(0, RegOverridePredefKey(HKEY_CLASSES_ROOT, 0)); }
            Assert.Equal(Evil, plain);
            Assert.Equal(Genuine, launched);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
            using (var parent = Registry.CurrentUser.OpenSubKey(@"Software\SweeplyTests"))
                if (parent is { SubKeyCount: 0, ValueCount: 0 }) Registry.CurrentUser.DeleteSubKey(@"Software\SweeplyTests", throwOnMissingSubKey: false);
            FakeApp.SafeDeleteTree(dir);
        }
    }

    private static readonly nint HKEY_CLASSES_ROOT = unchecked((int)0x80000000);

    [DllImport("advapi32.dll")]
    private static extern int RegOverridePredefKey(nint key, nint replacement);
}
