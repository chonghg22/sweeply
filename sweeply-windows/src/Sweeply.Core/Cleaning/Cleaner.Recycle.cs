using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Sweeply.Core.Native;

namespace Sweeply.Core;

internal enum TrashOutcome { Recycled, DeletedPermanently, Failed }

internal readonly record struct TrashResult(TrashOutcome Outcome, string? Reason = null);

/// <summary>휴지통 이동 방법. 앱은 <see cref="ShellTrasher"/>(IFileOperation), 시험은 임시 폴더로 옮기는 가짜를 넣는다.</summary>
internal interface ITrasher
{
    /// <summary>휴지통으로 옮길 수 있으면 null, 아니면 건너뛸 이유(옮기지 않는다 — 절대 영구 삭제로 대체하지 않는다).</summary>
    string? CanRecycle(string finalPath, long size);

    /// <summary>
    /// <paramref name="item"/>(PathGuard가 검사한 그 객체)을 휴지통으로 옮긴다. 부르는 쪽(Cleaner)이 부모 폴더를 고정해 두고
    /// <see cref="RecycleIdentity.Verify"/>로 한 번 확인한 뒤 부른다. 구현은 셸에 넘기기 직전에 다시 확인해야 한다.
    /// </summary>
    TrashResult MoveToRecycleBin(GuardedItem item);
}

/// <summary>
/// 휴지통 이동의 "검사한 그 객체" 보장(TOCTOU). 셸은 경로 문자열로만 일하므로, 검사와 이동 사이에 경로가 다른 객체를
/// 가리키게 되면 셸은 그 다른 객체를 옮긴다. 그래서
/// <list type="number">
/// <item><see cref="PinParent"/>: 부모 폴더를 <c>FILE_LIST_DIRECTORY</c>로, <b>공유 삭제 없이</b> 열어 둔다. 그동안 부모는
///   이름 바꾸기 · 지우기 · 정션으로 바꿔치기를 할 수 없고, 열린 폴더를 품은 조상 폴더도 이름을 바꿀 수 없다(NTFS 규칙).</item>
/// <item><see cref="Verify"/>: 이동 직전에 (a) 검사한 핸들의 지금 최종 경로가 검사 때와 같고, (b) 조상에 reparse point가 없고,
///   (c) 그 경로를 새로 열면 같은 (볼륨 일련번호, 파일 ID)인지 본다. 파일 자체를 지우고 같은 이름으로 다시 만든 바꿔치기는 여기서 걸린다.</item>
/// <item><see cref="Locate"/>: 옮긴 뒤 검사한 핸들이 지금 어디를 가리키는지 본다. <c>$Recycle.Bin</c> 안이어야 "검사한 그 객체가 휴지통에 갔다".</item>
/// </list>
/// </summary>
internal static class RecycleIdentity
{
    internal enum Where { Original, RecycleBin, Gone, Elsewhere }

    /// <summary>부모 폴더를 고정한다. 실패하면 null과 이유(옮기지 않는다).</summary>
    public static SafeFileHandle? PinParent(GuardedItem item, out string? reason)
    {
        reason = null;
        string? parent = Path.GetDirectoryName(item.FinalPath);
        if (parent is null || !PathSyntax.TryNormalize(parent, out var parentNorm, out _))
        {
            reason = "상위 폴더를 확인할 수 없음";
            return null;
        }
        var h = Win32.OpenNoFollow(PathSyntax.ToExtended(parentNorm),
            Win32.FILE_LIST_DIRECTORY | Win32.FILE_READ_ATTRIBUTES | Win32.SYNCHRONIZE,
            Win32.FILE_SHARE_READ | Win32.FILE_SHARE_WRITE, out var err); // FILE_SHARE_DELETE 없음 — 이것이 고정이다
        if (h.IsInvalid)
        {
            h.Dispose();
            reason = err is Win32.ERROR_SHARING_VIOLATION or Win32.ERROR_LOCK_VIOLATION
                ? "상위 폴더를 다른 프로그램이 바꾸는 중이라 고정할 수 없음"
                : "상위 폴더를 고정할 수 없음";
            return null;
        }
        if (!Win32.TryGetAttributeTag(h, out var tag)
            || (tag.FileAttributes & Win32.FILE_ATTRIBUTE_DIRECTORY) == 0
            || (tag.FileAttributes & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0
            || Win32.FinalPath(h) is not { } now || !PathSyntax.TryNormalize(now, out var nowNorm, out _)
            || !string.Equals(nowNorm, parentNorm, StringComparison.OrdinalIgnoreCase))
        {
            h.Dispose();
            reason = "검사한 뒤 상위 폴더가 바뀜";
            return null;
        }
        return h;
    }

    /// <summary>이동 직전 확인. 검사한 객체가 지금도 그 경로에 있고 그 경로가 그 객체를 가리키면 null, 아니면 이유.</summary>
    public static string? Verify(GuardedItem item)
    {
        if (Win32.FinalPath(item.Handle) is not { } now || !PathSyntax.TryNormalize(now, out var nowNorm, out _)
            || !string.Equals(nowNorm, item.FinalPath, StringComparison.OrdinalIgnoreCase))
            return "검사한 뒤 파일이 옮겨지거나 이름이 바뀜";
        if (PathGuard.AncestorCheck(item.FinalPath) != PathRejection.None)
            return "검사한 뒤 상위 폴더가 정션 · 링크로 바뀜";
        using var fresh = Win32.OpenNoFollow(PathSyntax.ToExtended(item.FinalPath), Win32.FILE_READ_ATTRIBUTES,
            Win32.FILE_SHARE_READ | Win32.FILE_SHARE_WRITE | Win32.FILE_SHARE_DELETE, out _);
        if (fresh.IsInvalid || !Win32.TryGetId(fresh, out var id) || !Win32.TryGetAttributeTag(fresh, out var tag))
            return "이동 직전에 파일을 다시 확인할 수 없음";
        if (id.VolumeSerialNumber != item.VolumeSerial || id.FileId != item.FileId)
            return "검사한 파일과 지금 그 자리의 파일이 다름(바꿔치기)";
        if ((tag.FileAttributes & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0 || Win32.IsCloudOrOffline(tag.FileAttributes, tag.ReparseTag))
            return "검사한 뒤 파일이 링크 · 클라우드 파일로 바뀜";
        return null;
    }

    /// <summary>옮긴 뒤 검사한 핸들이 가리키는 곳.</summary>
    public static Where Locate(GuardedItem item, out string? path)
    {
        path = Win32.FinalPath(item.Handle);
        if (path is null)
        {
            // 지워져(삭제 대기) 이름이 없는 핸들은 경로를 돌려주지 않는다
            return Win32.TryGetStandard(item.Handle, out var std) && std.DeletePending == 0 ? Where.Elsewhere : Where.Gone;
        }
        if (Win32.TryGetStandard(item.Handle, out var s) && s.DeletePending != 0) return Where.Gone;
        if (string.Equals(path, item.FinalPath, StringComparison.OrdinalIgnoreCase)) return Where.Original;
        string bin = PathSyntax.DriveRoot(item.FinalPath) + "$Recycle.Bin\\";
        return path.StartsWith(bin, StringComparison.OrdinalIgnoreCase) ? Where.RecycleBin : Where.Elsewhere;
    }
}

/// <summary>
/// 셸 휴지통으로 옮긴다(IFileOperation, STA 스레드, NativeAOT 호환 COM 소스 생성). 조용한 영구 삭제 3중 대응:
/// ① <see cref="CanRecycle"/>: 고정 로컬 드라이브이고 <c>SHQueryRecycleBin</c>이 되고, 그룹 정책 · 볼륨 설정상 휴지통이 꺼져 있지 않으며
///    파일이 휴지통 최대 크기보다 작을 때만(<see cref="RecycleBinPolicy"/>).
/// ② <c>FOFX_RECYCLEONDELETE | FOF_ALLOWUNDO | FOF_WANTNUKEWARNING</c> + 셸 안 확인(<c>PreDeleteItem</c>)이 영구 삭제를 취소한다.
/// ⓪ <b>비대화형 세션(서비스 · SSH · 끊긴 원격 · 잠금 화면, 판정 실패 포함)에서는 휴지통 이동을 아예 하지 않고 건너뛴다</b>
///    (<see cref="NonInteractiveSkipReason"/>). 경고 창을 볼 사람이 없고, 경고를 끄면 셸의 <c>PreDeleteItem</c> 플래그 동작에 기대게 되기 때문이다.
///    사전 판정(<see cref="CanRecycle"/>)과 셸 작업 직전(<c>PerformOperations</c> 바로 앞) 두 번 확인한다.
/// ③ 옮긴 뒤 검사한 핸들이 <c>$Recycle.Bin</c> 안을 가리키는지, <c>PostDeleteItem</c>의 <c>psiNewlyCreated</c>가 있는지 본다 → 아니면 결과에 적는다.
/// 셸에 넘기기 직전 <see cref="RecycleIdentity.Verify"/>로 검사한 그 객체인지 다시 확인한다.
/// 긴 경로(259자 초과)는 셸이 다루지 못하므로 PathGuard 단계에서 이미 건너뛴다.
/// </summary>
internal sealed partial class ShellTrasher : ITrasher
{
    private const uint FOF_SILENT = 0x0004;
    private const uint FOF_NOCONFIRMATION = 0x0010;
    private const uint FOF_ALLOWUNDO = 0x0040;
    private const uint FOF_NOCONFIRMMKDIR = 0x0200;
    private const uint FOF_NOERRORUI = 0x0400;
    private const uint FOF_WANTNUKEWARNING = 0x4000;
    private const uint FOFX_RECYCLEONDELETE = 0x00080000;
    private const uint FOFX_EARLYFAILURE = 0x00100000;
    /// <summary>
    /// 휴지통 이동 플래그(대화형 세션). 셸이 휴지통에 넣을 수 없을 때 OS가 묻는 영구 삭제 경고(<c>FOF_WANTNUKEWARNING</c>)를 켠다.
    /// 그래도 그 경고에 기대지 않는다: 셸이 영구 삭제하려 하면 <see cref="Sink.PreDeleteItem"/>이 먼저 취소한다.
    /// </summary>
    internal const uint OperationFlags = FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_NOCONFIRMMKDIR | FOF_ALLOWUNDO
                                         | FOF_WANTNUKEWARNING | FOFX_RECYCLEONDELETE | FOFX_EARLYFAILURE;

    /// <summary>비대화형 세션이면 휴지통으로 옮기지 않고 이 이유로 건너뛴다(영구 삭제로 넘어갈 길을 열지 않는다).</summary>
    internal const string NonInteractiveSkipReason = "화면이 있는 대화형 세션이 아니라 휴지통으로 옮기지 않음(영구 삭제 경고를 볼 사람이 없음)";

    /// <summary>지금 대화형 세션인지(시험은 바꿔 끼운다). 판정에 실패하면 비대화형으로 본다.</summary>
    internal Func<bool> IsInteractiveSession { get; init; } = () => InteractiveSession.UnavailableReason() is null;

    /// <summary>마지막 이동에 쓴 플래그(시험용)</summary>
    internal uint LastFlags { get; private set; }

    private const uint CLSCTX_INPROC_SERVER = 0x1;
    private const uint CLSCTX_LOCAL_SERVER = 0x4;
    private static readonly Guid CLSID_FileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");

    private readonly RecycleBinPolicy.RegistryRead? _registry;

    public ShellTrasher() { }

    /// <summary>시험: 레지스트리 읽기를 바꿔 끼운다(정책 · 볼륨 설정).</summary>
    internal ShellTrasher(RecycleBinPolicy.RegistryRead registry) => _registry = registry;

    /// <summary>시험 훅: 셸 항목을 만든 뒤, 마지막 확인 바로 전에 부른다(바꿔치기 흉내).</summary>
    internal Action<GuardedItem>? BeforeFinalVerify { get; init; }

    /// <summary>시험 훅: 마지막 확인을 통과한 뒤 PerformOperations 바로 전에 부른다(셸 안 확인 <c>PreDeleteItem</c> 시험용).</summary>
    internal Action<GuardedItem>? BeforePerform { get; init; }

    /// <summary>시험: 마지막 확인까지 하고 셸 작업(PerformOperations)은 부르지 않는다.</summary>
    internal bool DryRun { get; init; }

    public string? CanRecycle(string finalPath, long size)
    {
        if (!SafeIsInteractive()) return NonInteractiveSkipReason;
        if (finalPath.Length > PathSyntax.MaxPathLength) return "경로가 너무 김(휴지통이 다루지 못함)";
        string root = PathSyntax.DriveRoot(finalPath);
        if (Win32.GetDriveType(root) != Win32.DRIVE_FIXED) return "고정 로컬 드라이브가 아니라 휴지통을 쓸 수 없음";
        var info = new Win32.SHQUERYRBINFO { cbSize = (uint)Marshal.SizeOf<Win32.SHQUERYRBINFO>() };
        if (Win32.SHQueryRecycleBin(root, ref info) != 0) return "이 드라이브의 휴지통을 확인할 수 없음";
        var policy = RecycleBinPolicy.For(root, _registry);
        return policy.SkipReason(size);
    }

    public TrashResult MoveToRecycleBin(GuardedItem item)
    {
        TrashResult result = new(TrashOutcome.Failed, "휴지통으로 옮기지 못함");
        var thread = new Thread(() => result = MoveOnSta(item)) { IsBackground = true, Name = "Sweeply recycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private TrashResult MoveOnSta(GuardedItem item)
    {
        IFileOperation? op = null;
        IShellItem? shellItem = null;
        try
        {
            int hr = CoCreateInstance(CLSID_FileOperation, 0, CLSCTX_INPROC_SERVER | CLSCTX_LOCAL_SERVER,
                typeof(IFileOperation).GUID, out op);
            if (hr < 0 || op is null) return new(TrashOutcome.Failed, $"셸 파일 작업을 만들 수 없음(0x{hr:X8})");
            if (!SafeIsInteractive()) return new(TrashOutcome.Failed, NonInteractiveSkipReason);
            LastFlags = OperationFlags;
            hr = op.SetOperationFlags(OperationFlags);
            if (hr < 0) return new(TrashOutcome.Failed, HResultReason(hr));
            hr = SHCreateItemFromParsingName(item.FinalPath, 0, typeof(IShellItem).GUID, out shellItem);
            if (hr < 0 || shellItem is null) return new(TrashOutcome.Failed, $"셸 항목을 만들 수 없음(0x{hr:X8})");
            var sink = new Sink(item);
            hr = op.DeleteItem(shellItem, sink);
            if (hr < 0) return new(TrashOutcome.Failed, HResultReason(hr));

            // 셸이 경로를 다시 읽기 직전: 검사한 그 객체인지 마지막으로 확인한다(부모는 Cleaner가 고정해 두었다)
            BeforeFinalVerify?.Invoke(item);
            if (RecycleIdentity.Verify(item) is { } mismatch) return new(TrashOutcome.Failed, mismatch);
            if (DryRun) return new(TrashOutcome.Failed, "시험: 셸 작업을 부르지 않음");

            BeforePerform?.Invoke(item);
            // 셸 작업 바로 앞에서 한 번 더: 그사이 화면이 잠기거나 연결이 끊겼으면 옮기지 않는다
            if (!SafeIsInteractive()) return new(TrashOutcome.Failed, NonInteractiveSkipReason);
            int perform = op.PerformOperations();
            bool aborted = op.GetAnyOperationsAborted(out bool ab) >= 0 && ab;

            // ③ 어떤 결과든 먼저 검사한 핸들이 지금 어디를 가리키는지로 판정한다(경로가 아니라 객체 기준).
            //    셸이 일부를 처리한 뒤 실패를 돌려줘도 실제로 일어난 일을 보고한다.
            var where = RecycleIdentity.Locate(item, out var now);
            if (where == RecycleIdentity.Where.RecycleBin) return new(TrashOutcome.Recycled);
            // 셸 안 확인(PreDeleteItem)이 취소했으면 셸은 그 항목에 손대지 않았다 — 검사한 객체가 사라졌어도 셸이 한 일이 아니다
            if (sink.Vetoed is { } veto) return new(TrashOutcome.Failed, veto);
            if (where == RecycleIdentity.Where.Gone) return new(TrashOutcome.DeletedPermanently);
            if (where == RecycleIdentity.Where.Elsewhere) return new(TrashOutcome.Failed, $"휴지통이 아닌 곳으로 옮겨짐: {now}");
            // 검사한 파일은 원래 자리에 그대로 있다
            if (aborted) return new(TrashOutcome.Failed, "취소됨");
            // 성공 HRESULT에는 COPYENGINE_S_*(예: 0x00270008)도 있다 — 음수만 실패
            if (sink.Called && sink.Result < 0) return new(TrashOutcome.Failed, HResultReason(sink.Result));
            if (perform < 0) return new(TrashOutcome.Failed, HResultReason(perform));
            if (!sink.Called) return new(TrashOutcome.Failed, "결과를 확인할 수 없음");
            return new(TrashOutcome.Failed, sink.Recycled
                ? "검사한 파일은 옮겨지지 않음(다른 항목이 휴지통으로 옮겨졌을 수 있으니 휴지통을 확인하세요)"
                : "검사한 파일은 옮겨지지 않음(다른 항목이 휴지통을 거치지 않고 지워졌을 수 있음)");
        }
        catch (Exception e)
        {
            // STA 스레드의 처리되지 않은 예외는 프로세스를 끝낸다 — 무엇이든 실패(건너뜀)로 돌린다
            return new(TrashOutcome.Failed, HResultReason(e.HResult));
        }
        finally
        {
            ((object?)shellItem as ComObject)?.FinalRelease();
            ((object?)op as ComObject)?.FinalRelease();
        }
    }

    private bool SafeIsInteractive()
    {
        try { return IsInteractiveSession(); }
        catch (Exception) { return false; }
    }

    /// <summary>Win32 facility(7)의 HRESULT만 Win32 오류로 풀어 쓴다(COPYENGINE_E_* 같은 다른 facility를 잘못 읽지 않게).</summary>
    private static string HResultReason(int hr) => (((hr >> 16) & 0x1FFF) == 7 ? hr & 0xFFFF : -1) switch
    {
        Win32.ERROR_SHARING_VIOLATION or Win32.ERROR_LOCK_VIOLATION => "사용 중",
        Win32.ERROR_ACCESS_DENIED => "권한 없음",
        Win32.ERROR_FILENAME_EXCED_RANGE => "경로가 너무 김",
        _ => $"휴지통으로 옮기지 못함(0x{hr:X8})",
    };

    [GeneratedComClass]
    internal sealed partial class Sink(GuardedItem item) : IFileOperationProgressSink
    {
        private const uint TSF_DELETE_RECYCLE_IF_POSSIBLE = 0x80;
        private const uint SIGDN_FILESYSPATH = 0x80058000;
        private const int E_ABORT = unchecked((int)0x80004004);

        public bool Called;
        /// <summary>셸이 지우기 직전 확인(<see cref="PreDeleteItem"/>)에서 취소한 이유</summary>
        public string? Vetoed;
        public bool Recycled;
        public int Result;

        public int StartOperations() => 0;
        public int FinishOperations(int hrResult) => 0;
        public int PreRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName) => 0;
        public int PostRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName, int hrRename, IShellItem? psiNewlyCreated) => 0;
        public int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) => 0;
        public int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrMove, IShellItem? psiNewlyCreated) => 0;
        public int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) => 0;
        public int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated) => 0;
        /// <summary>
        /// 셸이 그 항목을 실제로 지우기 바로 전에 부른다 — 마지막 틈을 여기서 닫는다. 다르면 실패를 돌려줘 그 항목을 취소한다.
        /// (a) 셸이 휴지통으로 보낼 수 없어 영구 삭제하려 하면(<c>TSF_DELETE_RECYCLE_IF_POSSIBLE</c> 없음) 취소,
        /// (b) 셸 항목의 경로가 검사한 경로가 아니면 취소, (c) 그 경로가 지금 검사한 객체(볼륨, 파일 ID)가 아니면 취소.
        /// </summary>
        public int PreDeleteItem(uint dwFlags, IShellItem psiItem)
        {
            try
            {
                if ((dwFlags & TSF_DELETE_RECYCLE_IF_POSSIBLE) == 0)
                    return Veto($"셸이 휴지통 대신 영구 삭제하려 해서 취소함(flags 0x{dwFlags:X})");
                string? path = null;
                if (psiItem.GetDisplayName(SIGDN_FILESYSPATH, out var p) >= 0 && p != 0)
                {
                    try { path = Marshal.PtrToStringUni(p); }
                    finally { Win32.CoTaskMemFree(p); }
                }
                if (path is null || !PathSyntax.TryNormalize(path, out var n, out _)
                    || !string.Equals(n, item.FinalPath, StringComparison.OrdinalIgnoreCase))
                    return Veto("셸이 지우려는 항목의 경로가 검사한 경로와 다름");
                if (RecycleIdentity.Verify(item) is { } mismatch) return Veto(mismatch);
                return 0;
            }
            catch (Exception)
            {
                return Veto("셸이 지우기 직전에 항목을 확인할 수 없음");
            }
        }

        private int Veto(string reason)
        {
            Vetoed ??= reason;
            return E_ABORT;
        }
        public int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated)
        {
            Called = true;
            Result = hrDelete;
            Recycled = psiNewlyCreated is not null;
            return 0;
        }
        public int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName) => 0;
        public int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName, string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem) => 0;
        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    // ---- COM 선언(소스 생성: [GeneratedComInterface] · [LibraryImport] — 런타임 리플렉션 · 내장 COM 없이 NativeAOT에서 돈다) ----

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid rclsid, nint pUnkOuter, uint dwClsContext, in Guid riid, out IFileOperation? ppv);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string pszPath, nint pbc, in Guid riid, out IShellItem? ppv);

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    internal partial interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint pbc, in Guid bhid, in Guid riid, out nint ppv);
        [PreserveSig] int GetParent(out IShellItem? ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out nint ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    internal partial interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink pfops, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
        [PreserveSig] int SetProgressMessage(string pszMessage);
        [PreserveSig] int SetProgressDialog(nint popd);
        [PreserveSig] int SetProperties(nint pproparray);
        [PreserveSig] int SetOwnerWindow(nint hwndOwner);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem psiItem);
        [PreserveSig] int ApplyPropertiesToItems(nint punkItems);
        [PreserveSig] int RenameItem(IShellItem psiItem, string pszNewName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int RenameItems(nint pUnkItems, string pszNewName);
        [PreserveSig] int MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int MoveItems(nint punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, string? pszCopyName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int CopyItems(nint punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int DeleteItem(IShellItem psiItem, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int DeleteItems(nint punkItems);
        [PreserveSig] int NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, string pszName, string? pszTemplateName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
    internal partial interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName);
        [PreserveSig] int PostRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName, int hrRename, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName);
        [PreserveSig] int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrMove, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName);
        [PreserveSig] int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreDeleteItem(uint dwFlags, IShellItem psiItem);
        [PreserveSig] int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName);
        [PreserveSig] int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName, string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem);
        [PreserveSig] int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
}

/// <summary>
/// 휴지통이 그 파일을 받아 줄지(읽기 전용 판정). 아래 중 하나라도 걸리면 셸은 휴지통 대신 <b>영구 삭제</b>하므로 옮기지 않는다.
/// <list type="number">
/// <item>그룹 정책 <c>Policies\Explorer\NoRecycleFiles</c>(HKCU · HKLM) = 1 — 휴지통 사용 안 함.</item>
/// <item>그룹 정책 <c>Policies\Explorer\RecycleBinSize</c>(HKCU · HKLM, 드라이브의 %) — 최대 크기. 0이면 사실상 꺼짐.</item>
/// <item>볼륨 설정 <c>HKCU\…\Explorer\BitBucket\Volume\{GUID}</c>의 NukeOnDelete · MaxCapacity(MB).</item>
/// <item>예전 전역 설정 <c>HKLM\…\Explorer\BitBucket</c>(UseGlobalSettings=1이면 NukeOnDelete · Percent).</item>
/// <item>볼륨 키가 없으면(아직 휴지통을 안 쓴 드라이브) 최대 크기를 드라이브의 5%로 낮게 잡는다(Windows 기본값보다 작다).</item>
/// <item>볼륨 GUID를 알 수 없으면 판정할 수 없으므로 옮기지 않는다.</item>
/// </list>
/// </summary>
public sealed record RecycleBinPolicy(bool Disabled, string? DisabledBy, long? MaxCapacityBytes, string? CapacitySource)
{
    /// <summary>레지스트리 값 하나 읽기(hive, 키, 이름) → 값 또는 null. 시험에서 가짜로 바꿔 끼운다.</summary>
    public delegate object? RegistryRead(RegistryHive hive, string key, string name);

    internal const string PolicyKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    internal const string BitBucketKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket";

    /// <summary>판정할 수 없을 때(옮기지 않는다).</summary>
    public static RecycleBinPolicy Unknown(string why) => new(true, why, null, null);

    /// <summary>이 크기의 파일을 옮기면 영구 삭제될 상황이면 그 이유, 아니면 null.</summary>
    public string? SkipReason(long size)
    {
        if (Disabled) return $"휴지통을 쓸 수 없어 옮기지 않음 — 옮기면 영구 삭제됨({DisabledBy})";
        if (MaxCapacityBytes is { } max && size >= max)
            return $"휴지통 최대 크기({max / (1024 * 1024)}MB, {CapacitySource})보다 커서 옮기지 않음 — 옮기면 영구 삭제됨";
        return null;
    }

    public static RecycleBinPolicy For(string driveRoot, RegistryRead? read = null)
    {
        read ??= ReadRegistry;
        string? volume = Win32.VolumeGuidPath(driveRoot); // \\?\Volume{guid}\
        int open = volume?.IndexOf('{') ?? -1, close = volume?.IndexOf('}') ?? -1;
        string? guid = volume is not null && open >= 0 && close > open ? volume[open..(close + 1)] : null;
        long? total = Win32.GetDiskFreeSpaceEx(driveRoot, out _, out var t, out _) ? (long)t : null;
        return Evaluate(guid, total, read);
    }

    /// <summary>판정 본체(레지스트리 읽기만 받는다 — 시험이 직접 부른다).</summary>
    public static RecycleBinPolicy Evaluate(string? volumeGuid, long? volumeTotalBytes, RegistryRead read)
    {
        // 1. 그룹 정책이 사용자 설정보다 우선한다
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            if (AsInt(read(hive, PolicyKey, "NoRecycleFiles")) is { } no && no != 0)
                return new(true, $"그룹 정책 NoRecycleFiles({HiveName(hive)})", null, null);
        }
        // RecycleBinSize는 두 hive 중 작은 쪽을 쓴다(컴퓨터 정책이 사용자 정책보다 작으면 실제 휴지통은 그만큼 작다)
        (int Pct, RegistryHive Hive)? size = null;
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            if (AsInt(read(hive, PolicyKey, "RecycleBinSize")) is { } pct && (size is null || pct < size.Value.Pct))
                size = (pct, hive);
        }
        if (size is { } sz)
        {
            if (sz.Pct <= 0) return new(true, $"그룹 정책 RecycleBinSize=0({HiveName(sz.Hive)})", null, null);
            if (volumeTotalBytes is not { } tot) return Unknown("드라이브 크기를 알 수 없어 정책 RecycleBinSize를 판정할 수 없음");
            return new(false, null, tot / 100 * Math.Min(sz.Pct, 100), $"그룹 정책 RecycleBinSize {sz.Pct}%({HiveName(sz.Hive)})");
        }

        // 2. 예전 전역 설정(전역 사용으로 되어 있으면 그것이 이긴다)
        if (AsInt(read(RegistryHive.LocalMachine, BitBucketKey, "UseGlobalSettings")) == 1)
        {
            if (AsInt(read(RegistryHive.LocalMachine, BitBucketKey, "NukeOnDelete")) is { } gn && gn != 0)
                return new(true, "전역 휴지통 설정 NukeOnDelete", null, null);
            if (AsInt(read(RegistryHive.LocalMachine, BitBucketKey, "Percent")) is { } gp && volumeTotalBytes is { } gt)
                return gp <= 0 ? new(true, "전역 휴지통 설정 Percent=0", null, null)
                    : new(false, null, gt / 100 * Math.Min(gp, 100), $"전역 휴지통 설정 {gp}%");
        }

        // 3. 볼륨별 설정
        if (volumeGuid is null) return Unknown("드라이브의 볼륨 GUID를 알 수 없어 휴지통 설정을 판정할 수 없음");
        string volKey = $@"{BitBucketKey}\Volume\{volumeGuid}";
        object? nuke = read(RegistryHive.CurrentUser, volKey, "NukeOnDelete");
        object? cap = read(RegistryHive.CurrentUser, volKey, "MaxCapacity");
        if (AsInt(nuke) is { } n && n != 0) return new(true, "이 드라이브의 휴지통 설정: 즉시 삭제(NukeOnDelete)", null, null);
        if (AsInt(cap) is { } mb)
        {
            if (mb <= 0) return new(true, "이 드라이브의 휴지통 최대 크기 0", null, null);
            return new(false, null, mb * 1024L * 1024L, "이 드라이브의 휴지통 설정");
        }
        // 4. 키가 없다 — 아직 정해지지 않은 기본값. 낮게(드라이브의 5%) 잡는다
        if (volumeTotalBytes is not { } vt) return Unknown("드라이브 크기를 알 수 없어 휴지통 기본 크기를 판정할 수 없음");
        return new(false, null, vt / 20, "설정이 없어 드라이브의 5%로 추정");
    }

    private static int? AsInt(object? v) => v switch
    {
        int i => i,
        long l => (int)Math.Clamp(l, int.MinValue, int.MaxValue),
        _ => null,
    };

    private static string HiveName(RegistryHive h) => h == RegistryHive.LocalMachine ? "HKLM" : "HKCU";

    private static object? ReadRegistry(RegistryHive hive, string key, string name)
    {
        try
        {
            using var b = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var k = b.OpenSubKey(key);
            return k?.GetValue(name);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
