using System.Runtime.InteropServices;

namespace Sweeply.Connect;

/// <summary>
/// AI 설정 파일을 원자적으로 쓴다: 같은 폴더의 임시 파일에 다 쓰고 디스크까지 내린 뒤(<c>Flush(true)</c>) 한 번에 바꾼다.
/// 중간에 전원이 나가거나 디스크가 가득 차도 원래 파일은 그대로이거나 새 내용 전체다(빈 파일 · 반쯤 쓴 파일이 남지 않는다).
/// <para>
/// <b>"지우기 · 옮기기는 Cleaner만" 규칙의 유일한 예외</b>(시험 <c>SafetyRulesTests</c>가 이 파일만 허용한다):
/// <c>ReplaceFileW</c>(원래 파일을 새 내용으로 바꿈, 원래 파일의 권한 · 속성 유지), <c>MoveFileExW</c>(새 파일 만들기, 덮어쓰지 않음),
/// <c>DeleteFileW</c>(이 호출이 방금 만든 임시 파일 <c>*.sweeply-tmp-*</c>를 실패 때 치우기만). 사용자 파일은 지우지 않는다.
/// 원본 백업은 <see cref="McpConfigFile"/>이 바꾸기 전에 따로 남긴다.
/// </para>
/// </summary>
internal static partial class AtomicConfigWrite
{
    /// <summary>시험 훅: 임시 파일을 다 쓴 뒤, 바꾸기 직전에 부른다(실패 · 끼어들기 흉내).</summary>
    [ThreadStatic] internal static Action<string>? BeforeSwap;

    internal const string TempMarker = ".sweeply-tmp-";

    /// <summary>
    /// <paramref name="path"/>를 <paramref name="data"/>로 바꾼다. <paramref name="expected"/>가 있으면 바꾸기 직전 지금 내용이 그것과 같아야 한다
    /// (그사이 다른 프로그램이 바꿨으면 쓰지 않음). <paramref name="expected"/>가 null이면 파일이 없어야 한다(새로 만듦).
    /// 실패하면 원래 파일은 그대로이고 이유를 돌려준다.
    /// </summary>
    public static string? Write(string path, byte[] data, byte[]? expected)
    {
        string temp = $"{path}{TempMarker}{Guid.NewGuid():N}";
        bool tempCreated = false;
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                tempCreated = true;
                fs.Write(data);
                fs.Flush(true);
            }
            BeforeSwap?.Invoke(path);
            if (expected is null)
            {
                // 새 파일: 그사이 생겼으면 덮어쓰지 않는다
                if (!MoveFileEx(temp, path, MOVEFILE_WRITE_THROUGH))
                    return Marshal.GetLastPInvokeError() is ERROR_ALREADY_EXISTS or ERROR_FILE_EXISTS
                        ? "그사이 다른 프로그램이 설정 파일을 만들어서 쓰지 않았어요. 다시 시도해 주세요"
                        : $"설정 파일을 만들 수 없음(오류 {Marshal.GetLastPInvokeError()})";
                tempCreated = false;
                return null;
            }
            byte[] current;
            using (var check = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                current = new byte[check.Length];
                check.ReadExactly(current);
            }
            if (!current.AsSpan().SequenceEqual(expected))
                return "그사이 다른 프로그램이 설정 파일을 바꿔서 쓰지 않았어요. 다시 시도해 주세요";
            if (!ReplaceFile(path, temp, null, REPLACEFILE_WRITE_THROUGH, 0, 0))
                return $"설정 파일을 바꿀 수 없음(오류 {Marshal.GetLastPInvokeError()}) — 원래 파일은 그대로예요";
            tempCreated = false;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"설정 파일에 쓸 수 없음({e.GetType().Name}: {e.Message}) — 원래 파일은 그대로예요";
        }
        finally
        {
            // 이 호출이 만든 임시 파일만 치운다(바꾸기에 성공하면 임시 파일은 이미 원래 이름이 되었다)
            if (tempCreated && temp.Contains(TempMarker, StringComparison.Ordinal)) DeleteFile(temp);
        }
    }

    private const uint MOVEFILE_WRITE_THROUGH = 0x8;
    private const uint REPLACEFILE_WRITE_THROUGH = 0x1;
    private const int ERROR_FILE_EXISTS = 80;
    private const int ERROR_ALREADY_EXISTS = 183;

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string existing, string newName, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "ReplaceFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReplaceFile(string replaced, string replacement, string? backup, uint flags, nint exclude, nint reserved);

    [LibraryImport("kernel32.dll", EntryPoint = "DeleteFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteFile(string path);
}
