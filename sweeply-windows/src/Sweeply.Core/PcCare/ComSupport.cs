using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Sweeply.Core.PcCare;

/// <summary>
/// PC 관리 기능의 COM 공용 도구(작업 스케줄러 · WMI). 소스 생성 COM(<c>StrategyBasedComWrappers</c>)이라 NativeAOT에서 돈다.
/// COM 호출은 이 프로세스의 다른 스레드 상태와 섞이지 않게 전용 MTA 스레드에서 한다.
/// </summary>
internal static partial class ComSupport
{
    private static readonly StrategyBasedComWrappers Wrappers = new();

    /// <summary>전용 MTA 스레드에서 실행한다. 예외는 호출한 쪽으로 다시 던진다.</summary>
    public static T RunMta<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            int hr = CoInitializeEx(0, COINIT_MULTITHREADED);
            try { result = work(); }
            catch (Exception e) { error = e; }
            finally { if (hr >= 0) CoUninitialize(); }
        }) { IsBackground = true, Name = "Sweeply COM" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new ComCallException(error.Message, error);
        return result;
    }

    /// <summary>CLSID로 만들어 그 IID의 원시 포인터를 돌려준다(실패하면 HRESULT 예외).</summary>
    public static nint Create(Guid clsid, Guid iid)
    {
        int hr = CoCreateInstance(clsid, 0, CLSCTX_INPROC_SERVER | CLSCTX_LOCAL_SERVER, iid, out nint ptr);
        if (hr < 0 || ptr == 0) throw new ComCallException($"COM 개체를 만들 수 없음(0x{hr:X8})", hr);
        return ptr;
    }

    /// <summary>원시 포인터를 소스 생성 래퍼로 감싼다. 포인터의 참조 하나는 여기서 놓는다.</summary>
    public static T Wrap<T>(nint ptr) where T : class
    {
        try { return (T)Wrappers.GetOrCreateObjectForComInstance(ptr, CreateObjectFlags.None); }
        finally { Marshal.Release(ptr); }
    }

    /// <summary>원격 프록시(WMI)에 가장 수준(impersonate)을 건다. 로컬 컴퓨터만 쓴다.</summary>
    public static void SetImpersonate(nint proxy)
    {
        _ = CoSetProxyBlanket(proxy, RPC_C_AUTHN_DEFAULT, RPC_C_AUTHZ_NONE, 0, RPC_C_AUTHN_LEVEL_CALL, RPC_C_IMP_LEVEL_IMPERSONATE, 0, EOAC_NONE);
    }

    public static void Check(int hr, string what)
    {
        if (hr < 0) throw new ComCallException($"{what} 실패(0x{hr:X8})", hr);
    }

    public const int E_ACCESSDENIED = unchecked((int)0x80070005);

    private const uint COINIT_MULTITHREADED = 0x0;
    private const uint CLSCTX_INPROC_SERVER = 0x1;
    private const uint CLSCTX_LOCAL_SERVER = 0x4;
    private const uint RPC_C_AUTHN_DEFAULT = 0xFFFFFFFF;
    private const uint RPC_C_AUTHZ_NONE = 0;
    private const uint RPC_C_AUTHN_LEVEL_CALL = 3;
    private const uint RPC_C_IMP_LEVEL_IMPERSONATE = 3;
    private const uint EOAC_NONE = 0;

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid rclsid, nint pUnkOuter, uint dwClsContext, in Guid riid, out nint ppv);

    [LibraryImport("ole32.dll")]
    private static partial int CoSetProxyBlanket(nint pProxy, uint dwAuthnSvc, uint dwAuthzSvc, nint pServerPrincName,
        uint dwAuthnLevel, uint dwImpLevel, nint pAuthInfo, uint dwCapabilities);
}

/// <summary>COM 호출 실패(HRESULT 포함)</summary>
public sealed class ComCallException : Exception
{
    public int HResult2 { get; }
    public ComCallException(string message, int hr) : base(message) { HResult2 = hr; }
    public ComCallException(string message, Exception inner) : base(message, inner) { HResult2 = inner is ComCallException c ? c.HResult2 : inner.HResult; }
    public bool IsAccessDenied => HResult2 == ComSupport.E_ACCESSDENIED || InnerException is UnauthorizedAccessException;
}
