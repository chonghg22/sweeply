using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sweeply.Core;
using Sweeply.Core.Tests;

namespace Sweeply.Mcp.Tests;

/// <summary>
/// AI 요청 확인 창의 안전 약속을 고정한다:
/// 승인은 사람이 "지우기"를 눌렀을 때뿐 · 비대화형 세션은 무조건 거부 · 자동 승인 경로 없음 · 비대화형 세션의 휴지통 경고 정책.
/// </summary>
public class ConfirmationSafetyTests
{
    private static ConfirmationRequest Sample() => new()
    {
        ClientName = "시험", ActionTitle = "정크 정리", ConfirmLabel = "지우기", Permanent = true,
        Lines = [("x", "1 KB")], ItemCount = 1, TotalBytes = 1000, Timeout = TimeSpan.FromSeconds(40),
    };

    // ---- 대화 상자 결과 해석 ----

    [Fact]
    public void OnlyAnInTimeClickOnTheConfirmButtonIsApproval()
    {
        int[] hrs = [0, 1, unchecked((int)0x80004005), unchecked((int)0x80070057)];
        int[] buttons = [0, 1 /* IDOK */, TaskDialogConfirmer.IDCANCEL, 6 /* IDYES */, 7, 100, TaskDialogConfirmer.ConfirmButtonId, -1];
        foreach (int hr in hrs)
            foreach (int button in buttons)
                foreach (bool timedOut in new[] { false, true })
                    foreach (bool finished in new[] { false, true })
                    {
                        var r = TaskDialogConfirmer.Interpret(hr, button, timedOut, finished);
                        bool expected = hr == 0 && button == TaskDialogConfirmer.ConfirmButtonId && !timedOut && finished;
                        Assert.True((r.Outcome == ConfirmationOutcome.Approved) == expected, $"hr={hr:X} button={button} timedOut={timedOut} finished={finished} → {r.Outcome}");
                        if (!finished || timedOut) Assert.Equal(ConfirmationOutcome.TimedOut, r.Outcome);
                    }
        Assert.Equal(TaskDialogConfirmer.IDCANCEL, 2);
        Assert.NotEqual(1, TaskDialogConfirmer.ConfirmButtonId); // IDOK(Enter 기본값)와 겹치지 않는다
    }

    // ---- 비대화형 세션 ----

    private static readonly InteractiveSession.Facts Interactive = new()
    {
        SessionId = 1, SessionActive = true, WindowStation = "WinSta0", WindowStationVisible = true, InputDesktop = "Default", ThreadDesktop = "Default",
    };

    public static TheoryData<string, InteractiveSession.Facts> NonInteractive => new()
    {
        { "서비스(세션 0)", Interactive with { SessionId = 0 } },
        { "세션 모름", Interactive with { SessionId = null } },
        { "SSH", Interactive with { SshEnvironment = true } },
        { "끊긴 원격 세션", Interactive with { SessionActive = false } },
        { "연결 상태 모름", Interactive with { SessionActive = null } },
        { "서비스 창 스테이션", Interactive with { WindowStation = "Service-0x0-3e7$", WindowStationVisible = false } },
        { "보이지 않는 창 스테이션", Interactive with { WindowStationVisible = false } },
        { "잠금 화면(입력 데스크톱 못 엶)", Interactive with { InputDesktop = null } },
        { "보안 데스크톱(UAC)", Interactive with { InputDesktop = "Winlogon" } },
        { "다른 데스크톱", Interactive with { ThreadDesktop = "Sandbox" } },
    };

    [Fact]
    public void InteractiveFactsAllowTheDialog() => Assert.Null(InteractiveSession.Evaluate(Interactive));

    [Theory]
    [MemberData(nameof(NonInteractive))]
    public void NonInteractiveSessionsAreRefusedWithoutShowingAnything(string label, InteractiveSession.Facts facts)
    {
        string? reason = InteractiveSession.Evaluate(facts);
        Assert.False(reason is null, label);
        bool shown = false;
        var confirmer = new TaskDialogConfirmer(() => InteractiveSession.Evaluate(facts), _ => { shown = true; return new(ConfirmationOutcome.Approved); });
        var r = confirmer.Confirm(Sample());
        Assert.Equal(ConfirmationOutcome.Unavailable, r.Outcome);
        Assert.False(shown, label);
    }

    [Fact]
    public void FailuresWhileCheckingOrShowingAreRefusals()
    {
        var throwsCheck = new TaskDialogConfirmer(() => throw new InvalidOperationException(), _ => new(ConfirmationOutcome.Approved));
        Assert.Equal(ConfirmationOutcome.Unavailable, throwsCheck.Confirm(Sample()).Outcome);
        var throwsShow = new TaskDialogConfirmer(() => null, _ => throw new EntryPointNotFoundException("TaskDialogIndirect"));
        Assert.Equal(ConfirmationOutcome.Unavailable, throwsShow.Confirm(Sample()).Outcome);
    }

    /// <summary>실제 세션 판정을 쓰되 SSH 흔적이 있으면 창을 띄우지 않는다(이 PC · CI 어디서든).</summary>
    [Fact]
    public void RealSessionFactsWithSshAreRefused()
    {
        var facts = InteractiveSession.Read() with { SshEnvironment = true };
        bool shown = false;
        var r = new TaskDialogConfirmer(() => InteractiveSession.Evaluate(facts), _ => { shown = true; return new(ConfirmationOutcome.Approved); }).Confirm(Sample());
        Assert.Equal(ConfirmationOutcome.Unavailable, r.Outcome);
        Assert.False(shown);
    }

    // ---- 자동 승인 경로가 없다 ----

    [Fact]
    public void TheServerExecutableHasNoAutoApprovingConfirmer()
    {
        var asm = typeof(McpServer).Assembly;
        var confirmers = asm.GetTypes().Where(t => typeof(IConfirmer).IsAssignableFrom(t) && !t.IsInterface).ToList();
        Assert.Equal([typeof(TaskDialogConfirmer)], confirmers);
        Assert.IsType<TaskDialogConfirmer>(McpEnvironment.Real().Confirmer);

        // 승인을 만드는 곳은 대화 상자 결과 해석(Interpret) 한 곳뿐
        string src = SourceDir("Sweeply.Mcp");
        var makers = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadAllLines(f).Select((l, i) => (File: Path.GetFileName(f), Line: i + 1, Text: l)))
            .Where(x => Regex.IsMatch(x.Text, @"new\s*\(\s*ConfirmationOutcome\.Approved|ConfirmationResult\s*\(\s*ConfirmationOutcome\.Approved"))
            .ToList();
        var maker = Assert.Single(makers);
        Assert.Equal("TaskDialogConfirmer.cs", maker.File);
        // 확인 창을 건너뛰는 옵션 · 환경변수가 없다
        foreach (var f in Directory.EnumerateFiles(src, "*.cs"))
        {
            string text = File.ReadAllText(f);
            Assert.DoesNotMatch(@"(?i)(auto[-_ ]?approve|skip[-_ ]?confirm|no[-_ ]?confirm|--yes|SWEEPLY_.*CONFIRM)", text);
        }
    }

    internal static string SourceDir(string project)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Sweeply.slnx"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src", project);
    }

    /// <summary>
    /// 실제 sweeply-mcp.exe를 SSH 세션처럼(SSH_CONNECTION) 띄워 지우는 흐름 끝까지 간다: 확인 창 없이 거부되어야 한다.
    /// 실제 프로필을 읽기 전용으로 스캔하고, 거부되므로 Cleaner까지 가지 않는다.
    /// </summary>
    [Fact]
    public void RealServerProcessRefusesRemovalInAnSshSession()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "sweeply-mcp.exe");
        Assert.True(File.Exists(exe), exe);
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
        };
        psi.Environment["SSH_CONNECTION"] = "10.0.0.2 50000 10.0.0.1 22";
        using var p = Process.Start(psi)!;
        int id = 0;
        JsonObject Send(string method, JsonObject? prms)
        {
            var msg = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = method };
            if (prms is not null) msg["params"] = prms;
            p.StandardInput.WriteLine(msg.ToJsonString());
            p.StandardInput.Flush();
            return (JsonObject)JsonNode.Parse(p.StandardOutput.ReadLine()!)!;
        }
        try
        {
            Send("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["clientInfo"] = new JsonObject { ["name"] = "ssh-test" } });
            var scan = (JsonObject)Send("tools/call", new JsonObject { ["name"] = "scan_junk", ["arguments"] = new JsonObject { ["limit"] = 1000 } })["result"]!["structuredContent"]!;
            var safe = scan["items"]!.AsArray().FirstOrDefault(i => i!["grade"]!.GetValue<string>() == "safe" && i["removable"]!.GetValue<bool>());
            if (safe is null) Assert.Skip("이 PC 프로필에 지울 수 있는 안전 항목이 없어 끝까지 가 볼 수 없음");
            var args = new JsonObject { ["scan_id"] = scan["scan_id"]!.GetValue<string>(), ["item_ids"] = new JsonArray(safe["id"]!.GetValue<string>()) };
            var preview = (JsonObject)Send("tools/call", new JsonObject { ["name"] = "clean_junk", ["arguments"] = args.DeepClone() })["result"]!["structuredContent"]!;
            args["confirm_token"] = preview["confirm_token"]!.GetValue<string>();
            var sw = Stopwatch.StartNew();
            var result = (JsonObject)Send("tools/call", new JsonObject { ["name"] = "clean_junk", ["arguments"] = args })["result"]!;
            Assert.True(result["isError"]!.GetValue<bool>());
            Assert.Equal("refused", result["structuredContent"]!["status"]!.GetValue<string>());
            Assert.Contains("SSH", result["structuredContent"]!["summary"]!.GetValue<string>());
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "창을 띄우고 기다리지 않고 바로 거부");
        }
        finally
        {
            p.StandardInput.Close();
            if (!p.WaitForExit(30_000)) p.Kill();
        }
    }

    // ---- 비대화형 세션의 휴지통 정책: 휴지통으로 옮기지 않고 건너뛴다 ----

    /// <summary>
    /// 비대화형 세션(또는 판정 실패)에서는 셸의 <c>PreDeleteItem</c> 동작에 기대지 않고, 휴지통 이동 자체를 하지 않는다.
    /// 실제 <see cref="ShellTrasher"/>(DryRun 아님)를 쓴다 — 셸 작업 전에 멈추므로 파일은 그대로다.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(null)] // 판정 실패 → 비대화형으로
    public void NonInteractiveSessionSkipsTheRecycleBinEntirely(bool? interactive)
    {
        using var fp = new FakeProfile();
        string file = fp.Write(fp.P(@"Downloads\a.bin"), new string('a', 2000));
        var trasher = new ShellTrasher { IsInteractiveSession = () => interactive ?? throw new InvalidOperationException("판정 실패") };
        Assert.Equal(ShellTrasher.NonInteractiveSkipReason, trasher.CanRecycle(file, 2000));
        var cleaner = new Cleaner(fp.Locations, trasher);
        var scan = new LargeFileScanner(fp.Locations, minimumSize: 1000).Scan();
        var report = cleaner.MoveToRecycleBin(scan.Files.Select(f => f.Id).ToHashSet(), scan);
        Assert.True(File.Exists(file));
        Assert.Equal(0, report.ProcessedCount);
        Assert.Empty(report.PermanentlyDeleted);
        Assert.Contains(report.SkippedItems, s => s.Reason == ShellTrasher.NonInteractiveSkipReason);
        Assert.Equal(0u, trasher.LastFlags); // 셸 작업을 만들지도 않았다
    }

    /// <summary>사전 판정 뒤(셸 작업 직전)에 화면이 잠기거나 연결이 끊겨도 옮기지 않는다.</summary>
    [Theory]
    [InlineData(1)] // 셸 작업을 만들기 전
    [InlineData(2)] // PerformOperations 바로 앞
    public void SessionLostAfterThePreCheckStillSkips(int interactiveChecksBeforeLoss)
    {
        using var fp = new FakeProfile();
        string file = fp.Write(fp.P(@"Downloads\a.bin"), new string('a', 2000));
        int calls = 0;
        // 1번째 호출 = CanRecycle(사전 판정). 그 뒤 interactiveChecksBeforeLoss번까지는 대화형, 그다음부터 비대화형.
        var trasher = new ShellTrasher { IsInteractiveSession = () => ++calls <= interactiveChecksBeforeLoss };
        var cleaner = new Cleaner(fp.Locations, trasher);
        var scan = new LargeFileScanner(fp.Locations, minimumSize: 1000).Scan();
        var report = cleaner.MoveToRecycleBin(scan.Files.Select(f => f.Id).ToHashSet(), scan);
        Assert.True(File.Exists(file));
        Assert.Equal(0, report.ProcessedCount);
        Assert.Contains(report.SkippedItems, s => s.Reason == ShellTrasher.NonInteractiveSkipReason);
    }

    [Fact]
    public void InteractiveSessionKeepsTheNukeWarningFlag()
    {
        const uint FOF_ALLOWUNDO = 0x40, FOF_WANTNUKEWARNING = 0x4000, FOFX_RECYCLEONDELETE = 0x80000;
        Assert.Equal(FOF_ALLOWUNDO | FOF_WANTNUKEWARNING | FOFX_RECYCLEONDELETE, ShellTrasher.OperationFlags & (FOF_ALLOWUNDO | FOF_WANTNUKEWARNING | FOFX_RECYCLEONDELETE));
        using var fp = new FakeProfile();
        fp.Write(fp.P(@"Downloads\a.bin"), new string('a', 2000));
        var trasher = new ShellTrasher { DryRun = true, IsInteractiveSession = () => true };
        var scan = new LargeFileScanner(fp.Locations, minimumSize: 1000).Scan();
        var report = new Cleaner(fp.Locations, trasher).MoveToRecycleBin(scan.Files.Select(f => f.Id).ToHashSet(), scan);
        Assert.Contains(report.SkippedItems, s => s.Reason.Contains("시험: 셸 작업을 부르지 않음"));
        Assert.Equal(ShellTrasher.OperationFlags, trasher.LastFlags);
    }

    // ---- 기본값은 거부 ----

    [Fact]
    public void DefaultOutcomeIsNeverApproval()
    {
        Assert.NotEqual(ConfirmationOutcome.Approved, default(ConfirmationResult).Outcome);
        Assert.Equal(ConfirmationOutcome.Unavailable, default(ConfirmationOutcome));
        Assert.NotEqual(0, (int)ConfirmationOutcome.Approved);
        Assert.Equal(ConfirmationOutcome.Approved, Enum.GetValues<ConfirmationOutcome>().Max());
    }

    // ---- 다른 프로그램이 "지우기"를 대신 누르기 ----

    [Fact]
    public void OnlyHardwareInputOnTheForegroundDialogCountsAsAClick()
    {
        foreach (int origin in new[] { TaskDialogConfirmer.IMO_UNAVAILABLE, TaskDialogConfirmer.IMO_HARDWARE, TaskDialogConfirmer.IMO_INJECTED, TaskDialogConfirmer.IMO_SYSTEM, 99 })
            foreach (bool fg in new[] { false, true })
                foreach (int device in new[] { 0, 1, 2, 4, 8 })
                    foreach (long age in new[] { -5L, 0L, 300L, TaskDialogConfirmer.HumanInputWindowMs, TaskDialogConfirmer.HumanInputWindowMs + 1, long.MaxValue })
                        Assert.Equal(origin == TaskDialogConfirmer.IMO_HARDWARE && fg && age >= 0 && age <= TaskDialogConfirmer.HumanInputWindowMs,
                            TaskDialogConfirmer.IsHumanClick(new(device, origin), age, fg));
        // 입력이 전혀 없었으면(기본값) 받지 않는다
        Assert.False(TaskDialogConfirmer.IsHumanClick(default, 0, true));
    }

    private static (Thread Thread, Func<ConfirmationResult> Result, nint Hwnd) ShowRealDialog(TimeSpan timeout)
    {
        if (InteractiveSession.UnavailableReason() is { } why) Assert.Skip($"화면이 없는 세션: {why}");
        if (!TaskDialogConfirmer.TaskDialogAvailable()) Assert.Skip("공용 컨트롤 v6 없음(시험 호스트에 매니페스트가 없음)");
        var request = Sample() with { Timeout = timeout };
        ConfirmationResult result = new(ConfirmationOutcome.Approved); // 덮어써지지 않으면 시험이 실패하도록
        var t = new Thread(() => result = new TaskDialogConfirmer().Confirm(request));
        t.Start();
        nint hwnd = 0;
        for (int i = 0; i < 100 && hwnd == 0; i++) { Thread.Sleep(50); hwnd = Native.FindWindow(null, ConfirmationRequest.WindowTitle); }
        Assert.NotEqual(0, hwnd);
        Thread.Sleep(1500); // "지우기" 1초 막기가 풀린 뒤
        return (t, () => result, hwnd);
    }

    private static System.Windows.Automation.AutomationElement ConfirmButton(nint hwnd) =>
        System.Windows.Automation.AutomationElement.FromHandle(hwnd).FindFirst(System.Windows.Automation.TreeScope.Descendants,
            new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.NameProperty, "지우기"))
        ?? throw new Xunit.Sdk.XunitException("'지우기' 단추를 찾지 못함");

    /// <summary>
    /// 실제 확인 창에 다른 코드가 "지우기"를 누르려 한다: <c>TDM_CLICK_BUTTON</c>(보낸 메시지), UI Automation <c>Invoke</c>.
    /// 둘 다 무시되고 창은 끝내 시간 초과(취소)로 닫혀야 한다. 화면이 있는 세션에서만 돈다(CI 러너 포함). 정리기와는 연결돼 있지 않다.
    /// </summary>
    [Fact]
    public void SentMessagesAndAutomationCannotPressDelete()
    {
        var (t, result, hwnd) = ShowRealDialog(TimeSpan.FromSeconds(8));
        TaskDialogConfirmer.LastClickSourceForTest = null;
        Native.SendMessage(hwnd, TaskDialogConfirmer.TDM_CLICK_BUTTON, TaskDialogConfirmer.ConfirmButtonId, 0);
        Assert.Equal(TaskDialogConfirmer.IMO_UNAVAILABLE, TaskDialogConfirmer.LastClickSourceForTest?.OriginId);
        Assert.True(t.IsAlive, "TDM_CLICK_BUTTON으로 창이 닫히면 안 된다");

        var confirm = ConfirmButton(hwnd);
        TaskDialogConfirmer.LastClickSourceForTest = null;
        if (confirm.TryGetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern, out var p)) ((System.Windows.Automation.InvokePattern)p).Invoke();
        Thread.Sleep(300);
        Assert.True(t.IsAlive, "UIA Invoke로 창이 닫히면 안 된다");
        if (TaskDialogConfirmer.LastClickSourceForTest is { } s) Assert.NotEqual(TaskDialogConfirmer.IMO_HARDWARE, s.OriginId);

        t.Join(TimeSpan.FromSeconds(30));
        Assert.Equal(ConfirmationOutcome.TimedOut, result().Outcome);
    }

    /// <summary>
    /// 주입한 마우스 클릭(SendInput 경로)도 받지 않는다. 그리고 콜백이 입력 처리 중에 불려 출처가 보인다는 것(IMO_INJECTED)을 확인한다 —
    /// 그래야 실제 마우스 클릭은 IMO_HARDWARE로 보여 받아들여진다. 사용자의 마우스를 움직이므로 CI에서만.
    /// </summary>
    [Fact]
    public void InjectedMouseClickCannotPressDelete_CIOnly()
    {
        if (Environment.GetEnvironmentVariable("CI") != "true") Assert.Skip("마우스를 움직이므로 CI에서만");
        var (t, result, hwnd) = ShowRealDialog(TimeSpan.FromSeconds(10));
        var r = ConfirmButton(hwnd).Current.BoundingRectangle;
        TaskDialogConfirmer.LastClickSourceForTest = null;
        for (int i = 0; i < 2 && TaskDialogConfirmer.LastClickSourceForTest is null; i++)
        {
            Native.Click((int)(r.Left + r.Width / 2), (int)(r.Top + r.Height / 2));
            Thread.Sleep(500);
        }
        var seen = TaskDialogConfirmer.LastClickSourceForTest;
        Assert.True(t.IsAlive, $"주입한 마우스 클릭으로 창이 닫히면 안 된다(출처 {seen})");
        Assert.True(seen is { OriginId: TaskDialogConfirmer.IMO_INJECTED },
            $"주입 클릭의 출처가 IMO_INJECTED로 보여야 실제 클릭(IMO_HARDWARE)을 가려낼 수 있다. 본 값: {seen?.ToString() ?? "콜백이 불리지 않음"}, 단추 {r}");
        t.Join(TimeSpan.FromSeconds(30));
        Assert.Equal(ConfirmationOutcome.TimedOut, result().Outcome);
    }

    private static class Native
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern nint FindWindow(string? cls, string title);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern nint SendMessage(nint h, uint msg, nint w, nint l);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(nint h);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern nint GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);

        /// <summary>주입 마우스 클릭(왼쪽 단추)</summary>
        public static void Click(int x, int y)
        {
            SetCursorPos(x, y);
            mouse_event(0x2, 0, 0, 0, 0);
            Thread.Sleep(50);
            mouse_event(0x4, 0, 0, 0, 0);
        }
    }
}
