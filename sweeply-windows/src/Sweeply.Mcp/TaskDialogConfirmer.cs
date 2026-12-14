using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Sweeply.Core;

namespace Sweeply.Mcp;

/// <summary>
/// AI 요청 확인 창: Windows 기본 대화 상자(<c>TaskDialogIndirect</c>)를 이 프로세스가 직접 띄운다(화면 5b-mcp-confirm).
/// <list type="bullet">
/// <item>기본 단추 · Enter · Esc · 닫기(X)는 모두 <b>취소</b>다. "지우기"는 창이 뜬 뒤 1초 동안 눌리지 않는다(쌓인 키 입력 방지).</item>
/// <item>맨 위(<c>HWND_TOPMOST</c>)에 뜬다. 매초 남은 시간을 보여 주고, 시간이 다 되면 스스로 취소한다.</item>
/// <item>창이 스스로 닫히지 않아도 시간 + 15초 뒤에는 취소로 본다(감시).</item>
/// <item>비대화형 세션(서비스 · SSH · 끊긴 원격 · 잠금 화면 — <see cref="InteractiveSession"/>)이면 띄우지 않고 거부한다.</item>
/// <item>승인은 단 한 경우뿐이다: 대화 상자가 성공을 돌려주고, 누른 단추가 "지우기"이고, 시간이 다 되어 닫힌 것이 아닐 때(<see cref="Interpret"/>).
/// 자동 승인 경로는 없다 — 오류 · 예외 · 시간 초과 · 모르는 단추는 모두 승인이 아니다.</item>
/// </list>
/// </summary>
public sealed partial class TaskDialogConfirmer : IConfirmer
{
    internal const int ConfirmButtonId = 1001;
    internal const int IDCANCEL = 2;
    internal static readonly TimeSpan ConfirmEnableDelay = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan WatchdogGrace = TimeSpan.FromSeconds(15);

    private readonly Func<string?> _sessionCheck;
    private readonly Func<ConfirmationRequest, ConfirmationResult> _show;

    public TaskDialogConfirmer() : this(InteractiveSession.UnavailableReason, null) { }

    /// <summary>시험: 세션 판정과 창 띄우기를 바꿔 끼운다.</summary>
    internal TaskDialogConfirmer(Func<string?> sessionCheck, Func<ConfirmationRequest, ConfirmationResult>? show)
    {
        _sessionCheck = sessionCheck;
        _show = show ?? ShowOnOwnThread;
    }

    public ConfirmationResult Confirm(ConfirmationRequest request)
    {
        string? reason;
        try { reason = _sessionCheck(); }
        catch (Exception) { reason = "화면 세션을 확인할 수 없음"; }
        if (reason is not null) return ConfirmationResult.Unavailable(reason);
        try
        {
            var result = _show(request);
            return result;
        }
        catch (Exception e)
        {
            return ConfirmationResult.Unavailable($"확인 창을 띄우지 못함({e.GetType().Name})");
        }
    }

    /// <summary>
    /// 대화 상자 결과 → 확인 결과. 승인은 <c>hr == S_OK</c>이고 단추가 <see cref="ConfirmButtonId"/>이고 시간 초과로 닫힌 것이 아닐 때뿐.
    /// </summary>
    internal static ConfirmationResult Interpret(int hr, int button, bool timedOut, bool finishedInTime)
    {
        if (!finishedInTime || timedOut) return new(ConfirmationOutcome.TimedOut);
        if (hr < 0) return ConfirmationResult.Unavailable($"확인 창을 띄우지 못함(0x{hr:X8})");
        if (hr == 0 && button == ConfirmButtonId) return new(ConfirmationOutcome.Approved);
        return new(ConfirmationOutcome.Cancelled);
    }

    /// <summary>공용 컨트롤 v6의 <c>TaskDialogIndirect</c>를 쓸 수 있는지(매니페스트가 붙었는지). 창은 띄우지 않는다.</summary>
    public static bool TaskDialogAvailable()
    {
        if (!NativeLibrary.TryLoad("comctl32.dll", out var lib)) return false;
        return NativeLibrary.TryGetExport(lib, "TaskDialogIndirect", out _);
    }

    // ---- 실제 창 ----

    private sealed class State
    {
        public required ConfirmationRequest Request;
        public required string Title, Heading, Body, ConfirmLabel, CancelLabel;
        public string Footer = "";
        public int LastShownSeconds = -1;
        public volatile bool TimedOut;
        public bool ConfirmEnabled;
        public nint Hwnd;
        public readonly long StartedTicks = Environment.TickCount64;
        /// <summary>창이 실제로 뜬 시각(TDN_CREATED). "지우기" 1초 막기는 이때부터 잰다.</summary>
        public long CreatedTicks;
        /// <summary>사람의 입력이 아니라서 무시한 "지우기" 누름 수(다른 프로그램이 누르려 한 흔적)</summary>
        public int IgnoredSyntheticClicks;
        /// <summary>확인 창(과 그 자식 창)이 마지막으로 받은 누름 입력(마우스 단추 · 키 · 펜/터치)의 출처와 시각</summary>
        public InputSource LastInput;
        public long LastInputTicks;
        public readonly List<nint> Subclassed = [];
        public GCHandle Self;
    }

    private static ConfirmationResult ShowOnOwnThread(ConfirmationRequest request)
    {
        if (!TaskDialogAvailable()) return ConfirmationResult.Unavailable("Windows 확인 창(TaskDialog)을 쓸 수 없음");
        var state = new State
        {
            Request = request,
            Title = ConfirmationRequest.WindowTitle,
            Heading = request.Heading,
            Body = request.Body,
            ConfirmLabel = request.ConfirmLabel,
            CancelLabel = "취소",
            Footer = ConfirmationRequest.Countdown(Seconds(request.Timeout)),
        };
        int hr = unchecked((int)0x80004005);
        int button = 0;
        var thread = new Thread(() =>
        {
            try { hr = Show(state, out button); }
            catch (Exception) { hr = unchecked((int)0x80004005); button = 0; }
        })
        { IsBackground = true, Name = "Sweeply confirm" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        bool finished = thread.Join(request.Timeout + WatchdogGrace);
        if (!finished)
        {
            // 창이 스스로 닫히지 않았다: 취소 단추를 누르게 하고 취소로 본다(결과는 버린다)
            state.TimedOut = true;
            if (state.Hwnd != 0) PostMessage(state.Hwnd, TDM_CLICK_BUTTON, IDCANCEL, 0);
            thread.Join(TimeSpan.FromSeconds(3));
        }
        return Interpret(hr, button, state.TimedOut, finished);
    }

    private static int Seconds(TimeSpan t) => Math.Max(1, (int)Math.Round(t.TotalSeconds));

    private static unsafe int Show(State state, out int button)
    {
        var handle = GCHandle.Alloc(state);
        nint title = Marshal.StringToHGlobalUni(state.Title);
        nint heading = Marshal.StringToHGlobalUni(state.Heading);
        nint body = Marshal.StringToHGlobalUni(state.Body);
        nint footer = Marshal.StringToHGlobalUni(state.Footer);
        nint confirm = Marshal.StringToHGlobalUni(state.ConfirmLabel);
        nint cancel = Marshal.StringToHGlobalUni(state.CancelLabel);
        try
        {
            // 단추 순서: 왼쪽 실행, 오른쪽 취소(기본)
            var buttons = stackalloc TASKDIALOG_BUTTON[2];
            buttons[0] = new TASKDIALOG_BUTTON { nButtonID = ConfirmButtonId, pszButtonText = confirm };
            buttons[1] = new TASKDIALOG_BUTTON { nButtonID = IDCANCEL, pszButtonText = cancel };
            var config = new TASKDIALOGCONFIG
            {
                cbSize = (uint)sizeof(TASKDIALOGCONFIG),
                dwFlags = TDF_ALLOW_DIALOG_CANCELLATION | TDF_CALLBACK_TIMER,
                pszWindowTitle = title,
                hMainIcon = TD_WARNING_ICON,
                pszMainInstruction = heading,
                pszContent = body,
                cButtons = 2,
                pButtons = buttons,
                nDefaultButton = IDCANCEL,
                hFooterIcon = TD_INFORMATION_ICON,
                pszFooter = footer,
                pfCallback = &Callback,
                lpCallbackData = GCHandle.ToIntPtr(handle),
                cxWidth = DialogWidthDlu,
            };
            int b = 0;
            int hr = TaskDialogIndirect(&config, &b, null, null);
            button = b;
            return hr;
        }
        finally
        {
            foreach (var p in new[] { title, heading, body, footer, confirm, cancel }) Marshal.FreeHGlobal(p);
            handle.Free();
            if (state.Self.IsAllocated) state.Self.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe int Callback(nint hwnd, uint msg, nint wParam, nint lParam, nint refData)
    {
        try
        {
            if (GCHandle.FromIntPtr(refData).Target is not State state) return S_OK;
            switch (msg)
            {
                case TDN_CREATED:
                    state.Hwnd = hwnd;
                    state.CreatedTicks = Environment.TickCount64;
                    SetAppIcon(hwnd);
                    WatchInput(state, hwnd);
                    // 맨 위에, 그리고 처음 1초는 실행 단추를 막는다
                    SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    SetForegroundWindow(hwnd);
                    SendMessage(hwnd, TDM_ENABLE_BUTTON, ConfirmButtonId, 0);
                    state.ConfirmEnabled = false;
                    break;
                case TDN_TIMER:
                {
                    var elapsed = TimeSpan.FromMilliseconds(Environment.TickCount64 - state.StartedTicks);
                    if (!state.ConfirmEnabled && state.CreatedTicks != 0
                        && TimeSpan.FromMilliseconds(Environment.TickCount64 - state.CreatedTicks) >= ConfirmEnableDelay)
                    {
                        SendMessage(hwnd, TDM_ENABLE_BUTTON, ConfirmButtonId, 1);
                        state.ConfirmEnabled = true;
                    }
                    var left = state.Request.Timeout - elapsed;
                    if (left <= TimeSpan.Zero)
                    {
                        if (!state.TimedOut)
                        {
                            state.TimedOut = true;
                            PostMessage(hwnd, TDM_CLICK_BUTTON, IDCANCEL, 0);
                        }
                        break;
                    }
                    int secs = (int)Math.Ceiling(left.TotalSeconds);
                    if (secs != state.LastShownSeconds)
                    {
                        state.LastShownSeconds = secs;
                        nint text = Marshal.StringToHGlobalUni(ConfirmationRequest.Countdown(secs));
                        try { SendMessage(hwnd, TDM_SET_ELEMENT_TEXT, TDE_FOOTER, text); }
                        finally { Marshal.FreeHGlobal(text); }
                    }
                    break;
                }
                case TDN_BUTTON_CLICKED:
                    // 시간이 다 된 뒤의 실행 단추, 막혀 있는 동안의 실행 단추는 닫지 않는다(S_FALSE)
                    if ((int)wParam == ConfirmButtonId && (state.TimedOut || !state.ConfirmEnabled)) return S_FALSE;
                    // 같은 사용자의 다른 프로그램이 대신 누르는 것을 줄인다: 방금(1초 안) 이 창이 받은 누름 입력이 하드웨어(실제 키보드 · 마우스 ·
                    // 펜 · 터치)이고 이 창이 앞에 있을 때만 받는다. TDM_CLICK_BUTTON · BM_CLICK · UI Automation Invoke는 입력이 없고,
                    // SendInput은 주입(IMO_INJECTED)이라 받지 않는다. (TaskDialog는 단추 알림을 입력 처리 밖에서 보내므로
                    // 알림 안에서 GetCurrentInputMessageSource를 보면 늘 '출처 없음'이다 — 그래서 창의 입력 메시지를 직접 지켜본다.)
                    if ((int)wParam == ConfirmButtonId)
                    {
                        var source = state.LastInput;
                        long age = state.LastInputTicks == 0 ? long.MaxValue : Environment.TickCount64 - state.LastInputTicks;
                        LastClickSourceForTest = source;
                        if (!IsHumanClick(source, age, GetForegroundWindow() == hwnd))
                        {
                            state.IgnoredSyntheticClicks++;
                            nint text = Marshal.StringToHGlobalUni("다른 프로그램이 누른 것은 무시했어요. 직접 요청한 일이면 마우스나 키보드로 직접 눌러 주세요.");
                            try { SendMessage(hwnd, TDM_SET_ELEMENT_TEXT, TDE_FOOTER, text); }
                            finally { Marshal.FreeHGlobal(text); }
                            state.LastShownSeconds = -1;
                            return S_FALSE;
                        }
                    }
                    break;
                case TDN_DIALOG_CONSTRUCTED:
                    WatchInput(state, hwnd);
                    break;
                case TDN_DESTROYED:
                    foreach (var w in state.Subclassed) RemoveWindowSubclass(w, &InputWatch, InputWatchId);
                    state.Subclassed.Clear();
                    state.Hwnd = 0;
                    break;
            }
        }
        catch (Exception)
        {
            // 콜백에서 예외를 밖으로 던지지 않는다
        }
        return S_OK;
    }

    // ---- 입력 출처 ----

    internal readonly record struct InputSource(int DeviceType, int OriginId);

    internal const int IMO_UNAVAILABLE = 0, IMO_HARDWARE = 1, IMO_INJECTED = 2, IMO_SYSTEM = 4;

    /// <summary>시험용: 마지막 "지우기" 누름의 입력 출처</summary>
    internal static InputSource? LastClickSourceForTest;

    /// <summary>누름 직전 하드웨어 입력으로 인정하는 시간</summary>
    internal const long HumanInputWindowMs = 1000;

    /// <summary>
    /// 사람이 누른 것으로 받는 조건: 확인 창이 방금(<see cref="HumanInputWindowMs"/> 안) 받은 마지막 누름 입력이 하드웨어(IMO_HARDWARE)이고,
    /// 이 창이 앞(foreground)에 있다. 입력이 없었거나(보낸 메시지 · UIA) 주입 입력이면 받지 않는다.
    /// </summary>
    internal static bool IsHumanClick(InputSource lastInput, long ageMs, bool dialogIsForeground) =>
        lastInput.OriginId == IMO_HARDWARE && ageMs >= 0 && ageMs <= HumanInputWindowMs && dialogIsForeground;

    private const nuint InputWatchId = 0x5357;

    /// <summary>확인 창과 모든 자식 창(TaskDialog의 DirectUI 창)을 서브클래싱해 누름 입력의 출처를 적는다.</summary>
    private static unsafe void WatchInput(State state, nint dialog)
    {
        if (!state.Self.IsAllocated) state.Self = GCHandle.Alloc(state);
        Subclass(state, dialog);
        EnumChildWindows(dialog, &EnumChild, GCHandle.ToIntPtr(state.Self));
    }

    private static unsafe void Subclass(State state, nint w)
    {
        if (state.Subclassed.Contains(w)) return;
        if (SetWindowSubclass(w, &InputWatch, InputWatchId, (nuint)GCHandle.ToIntPtr(state.Self))) state.Subclassed.Add(w);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EnumChild(nint hwnd, nint lParam)
    {
        try
        {
            if (GCHandle.FromIntPtr(lParam).Target is State state) Subclass(state, hwnd);
        }
        catch (Exception) { }
        return 1;
    }

    private const uint WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private const uint WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_POINTERDOWN = 0x0246, WM_POINTERUP = 0x0247;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint InputWatch(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint refData)
    {
        try
        {
            if (msg is WM_KEYDOWN or WM_KEYUP or WM_SYSKEYDOWN or WM_SYSKEYUP or WM_LBUTTONDOWN or WM_LBUTTONUP or WM_POINTERDOWN or WM_POINTERUP
                && GCHandle.FromIntPtr((nint)refData).Target is State state)
            {
                // 이 메시지를 처리하는 지금이 입력 처리 중이다 — 여기서 출처를 읽는다(단추 알림보다 먼저)
                state.LastInput = CurrentInputSource();
                state.LastInputTicks = Environment.TickCount64;
            }
        }
        catch (Exception) { }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private static InputSource CurrentInputSource()
    {
        try { return GetCurrentInputMessageSource(out var s) ? new(s.deviceType, s.originId) : new(0, IMO_UNAVAILABLE); }
        catch (Exception) { return new(0, IMO_UNAVAILABLE); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT_MESSAGE_SOURCE { public int deviceType; public int originId; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCurrentInputMessageSource(out INPUT_MESSAGE_SOURCE source);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetWindowSubclass(nint hWnd, delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id, nuint refData);

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool RemoveWindowSubclass(nint hWnd, delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id);

    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint hWnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumChildWindows(nint parent, delegate* unmanaged[Stdcall]<nint, nint, int> proc, nint lParam);

    /// <summary>작업 표시줄 · Alt+Tab에 Sweeply 아이콘(exe에 넣은 ApplicationIcon, 리소스 ID 32512)을 보인다. 못 읽으면 그대로 둔다.</summary>
    private static void SetAppIcon(nint hwnd)
    {
        nint module = GetModuleHandleW(0);
        if (module == 0) return;
        foreach (var (which, metric) in new[] { (ICON_BIG, SM_CXICON), (ICON_SMALL, SM_CXSMICON) })
        {
            int size = GetSystemMetrics(metric);
            nint icon = LoadImageW(module, AppIconResource, IMAGE_ICON, size, size, LR_SHARED);
            if (icon != 0) SendMessage(hwnd, WM_SETICON, which, icon);
        }
    }

    private const uint WM_SETICON = 0x0080;
    private const nint ICON_SMALL = 0, ICON_BIG = 1;
    private const int SM_CXICON = 11, SM_CXSMICON = 49;
    private const uint IMAGE_ICON = 1, LR_SHARED = 0x8000;
    /// <summary>.NET SDK가 ApplicationIcon을 넣는 아이콘 그룹 ID(MAKEINTRESOURCE(32512))</summary>
    private const nint AppIconResource = 32512;

    [LibraryImport("kernel32.dll")]
    private static partial nint GetModuleHandleW(nint moduleName);

    [LibraryImport("user32.dll")]
    private static partial nint LoadImageW(nint hInst, nint name, uint type, int cx, int cy, uint load);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    // ---- Win32 ----

    private const int S_OK = 0;
    private const int S_FALSE = 1;
    private const uint TDF_ALLOW_DIALOG_CANCELLATION = 0x0008;
    private const uint TDF_CALLBACK_TIMER = 0x0800;
    /// <summary>창 너비(대화 상자 단위). 화면 초안(약 520px)에 맞춘다.</summary>
    private const uint DialogWidthDlu = 260;
    private const uint TDN_CREATED = 0;
    private const uint TDN_BUTTON_CLICKED = 2;
    private const uint TDN_TIMER = 4;
    private const uint TDN_DESTROYED = 5;
    private const uint TDN_DIALOG_CONSTRUCTED = 7;
    private const uint WM_USER = 0x0400;
    internal const uint TDM_CLICK_BUTTON = WM_USER + 102;
    private const uint TDM_SET_ELEMENT_TEXT = WM_USER + 108;
    private const uint TDM_ENABLE_BUTTON = WM_USER + 111;
    private const nint TDE_FOOTER = 2;
    private static readonly nint TD_WARNING_ICON = 0xFFFF;      // MAKEINTRESOURCEW(-1)
    private static readonly nint TD_INFORMATION_ICON = 0xFFFD;  // MAKEINTRESOURCEW(-3)
    private static readonly nint HWND_TOPMOST = -1;
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_SHOWWINDOW = 0x0040;

    // commctrl.h는 TaskDialog 구조체를 pack(1)로 선언한다
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TASKDIALOG_BUTTON
    {
        public int nButtonID;
        public nint pszButtonText;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private unsafe struct TASKDIALOGCONFIG
    {
        public uint cbSize;
        public nint hwndParent;
        public nint hInstance;
        public uint dwFlags;
        public uint dwCommonButtons;
        public nint pszWindowTitle;
        public nint hMainIcon;
        public nint pszMainInstruction;
        public nint pszContent;
        public uint cButtons;
        public TASKDIALOG_BUTTON* pButtons;
        public int nDefaultButton;
        public uint cRadioButtons;
        public nint pRadioButtons;
        public int nDefaultRadioButton;
        public nint pszVerificationText;
        public nint pszExpandedInformation;
        public nint pszExpandedControlText;
        public nint pszCollapsedControlText;
        public nint hFooterIcon;
        public nint pszFooter;
        public delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint, int> pfCallback;
        public nint lpCallbackData;
        public uint cxWidth;
    }

    [LibraryImport("comctl32.dll")]
    private static unsafe partial int TaskDialogIndirect(TASKDIALOGCONFIG* pTaskConfig, int* pnButton, int* pnRadioButton, int* pfVerificationFlagChecked);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);
}
