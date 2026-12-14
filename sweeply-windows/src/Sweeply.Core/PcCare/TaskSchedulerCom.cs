using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
// VARIANT(24바이트) 값 인자는 64비트 호출 규약(x64 · ARM64)에서 복사본의 주소로 넘어간다 — 그래서 nint(복사본 주소)로 선언한다.

namespace Sweeply.Core.PcCare;

// 작업 스케줄러 2.0 COM(taskschd.h) 중 Sweeply가 쓰는 부분만. 소스 생성 COM이라 NativeAOT에서 돈다.
// vtable 순서를 맞추려고 쓰지 않는 메서드 자리는 이름 없는 자리 표시(_slotNN)로 둔다 — 작업 만들기 · 지우기 · 실행 · 멈추기 ·
// 폴더 만들기 · 지우기는 이 프로세스에서 부를 수 없다. 바꾸는 것은 IRegisteredTask.put_Enabled 하나뿐이다
// (저장소 시험 SafetyRulesTests가 확인).
internal static class TaskSchedulerCom
{
    public static readonly Guid CLSID_TaskScheduler = new("0f87369f-a4e5-4cfc-bd3e-73e6154572dd");
    public const int TASK_ENUM_HIDDEN = 1;
    public const short VARIANT_TRUE = -1;
    public const short VARIANT_FALSE = 0;
}

/// <summary>VARIANT 자리(24바이트). VT_EMPTY 또는 VT_I4만 쓴다.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RawVariant
{
    public ushort Vt;
    public ushort R1, R2, R3;
    public long A;
    public long B;

    public static RawVariant I4(int v) => new() { Vt = 3, A = v };

    public static void Require64Bit()
    {
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException("64비트 프로세스에서만 작업 스케줄러를 읽습니다.");
    }
}

[GeneratedComInterface, Guid("2faba4c7-4da9-4013-9697-20cc3fd40f85")]
internal partial interface ITaskService
{
    [PreserveSig] int _slot07(); // IDispatch.GetTypeInfoCount
    [PreserveSig] int _slot08(); // IDispatch.GetTypeInfo
    [PreserveSig] int _slot09(); // IDispatch.GetIDsOfNames
    [PreserveSig] int _slot10(); // IDispatch.Invoke
    [PreserveSig] int GetFolder([MarshalAs(UnmanagedType.BStr)] string path, out ITaskFolder? folder);
    [PreserveSig] int _slot12(); // GetRunningTasks
    [PreserveSig] int _slot13(); // NewTask
    [PreserveSig] int Connect(nint serverName, nint user, nint domain, nint password);
}

[GeneratedComInterface, Guid("8cfac062-a080-4c15-9a88-aa7c2af80dfc")]
internal partial interface ITaskFolder
{
    [PreserveSig] int _slot07();
    [PreserveSig] int _slot08();
    [PreserveSig] int _slot09();
    [PreserveSig] int _slot10();
    [PreserveSig] int GetName([MarshalAs(UnmanagedType.BStr)] out string name);
    [PreserveSig] int GetPath([MarshalAs(UnmanagedType.BStr)] out string path);
    [PreserveSig] int GetFolder([MarshalAs(UnmanagedType.BStr)] string path, out ITaskFolder? folder);
    [PreserveSig] int GetFolders(int flags, out ITaskFolderCollection? folders);
    [PreserveSig] int _slot15(); // CreateFolder
    [PreserveSig] int _slot16(); // DeleteFolder
    [PreserveSig] int GetTask([MarshalAs(UnmanagedType.BStr)] string path, out IRegisteredTask? task);
    [PreserveSig] int GetTasks(int flags, out IRegisteredTaskCollection? tasks);
}

[GeneratedComInterface, Guid("79184a66-8664-423f-97f1-637356a5d812")]
internal partial interface ITaskFolderCollection
{
    [PreserveSig] int _slot07();
    [PreserveSig] int _slot08();
    [PreserveSig] int _slot09();
    [PreserveSig] int _slot10();
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetItem(nint index, out ITaskFolder? folder);
}

[GeneratedComInterface, Guid("86627eb4-42a7-41e4-a4d9-ac33a72f2d52")]
internal partial interface IRegisteredTaskCollection
{
    [PreserveSig] int _slot07();
    [PreserveSig] int _slot08();
    [PreserveSig] int _slot09();
    [PreserveSig] int _slot10();
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetItem(nint index, out IRegisteredTask? task);
}

[GeneratedComInterface, Guid("9c86f320-dee3-4dd1-b972-a303f26b061e")]
internal partial interface IRegisteredTask
{
    [PreserveSig] int _slot07();
    [PreserveSig] int _slot08();
    [PreserveSig] int _slot09();
    [PreserveSig] int _slot10();
    [PreserveSig] int GetName([MarshalAs(UnmanagedType.BStr)] out string name);
    [PreserveSig] int GetPath([MarshalAs(UnmanagedType.BStr)] out string path);
    [PreserveSig] int GetState(out int state);
    [PreserveSig] int GetEnabled(out short enabled);
    [PreserveSig] int PutEnabled(short enabled);
    [PreserveSig] int _slot16(); // Run
    [PreserveSig] int _slot17(); // RunEx
    [PreserveSig] int _slot18(); // GetInstances
    [PreserveSig] int GetLastRunTime(out double date);
    [PreserveSig] int GetLastTaskResult(out int result);
    [PreserveSig] int GetNumberOfMissedRuns(out int count);
    [PreserveSig] int GetNextRunTime(out double date);
    [PreserveSig] int _slot23(); // get_Definition
    [PreserveSig] int GetXml([MarshalAs(UnmanagedType.BStr)] out string xml);
}
