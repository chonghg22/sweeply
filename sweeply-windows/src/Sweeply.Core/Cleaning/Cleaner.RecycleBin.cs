using System.Runtime.InteropServices;
using Sweeply.Core.Native;

namespace Sweeply.Core;

/// <summary>휴지통 비우기: 파일을 직접 지우지 않고 셸의 <c>SHEmptyRecycleBinW</c>만 부른다(드라이브 하나씩, 현재 사용자 휴지통).</summary>
internal interface IRecycleBinEmptier
{
    /// <summary>그 드라이브 휴지통의 (바이트, 항목 수). 모르면 null.</summary>
    (long Bytes, long Items)? Query(string driveRoot);

    /// <summary>HRESULT. 0 이상이면 성공.</summary>
    int Empty(string driveRoot);
}

internal sealed partial class ShellRecycleBinEmptier : IRecycleBinEmptier
{
    private const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOPROGRESSUI = 0x2, SHERB_NOSOUND = 0x4;

    public (long Bytes, long Items)? Query(string driveRoot)
    {
        var info = new Win32.SHQUERYRBINFO { cbSize = (uint)Marshal.SizeOf<Win32.SHQUERYRBINFO>() };
        return Win32.SHQueryRecycleBin(driveRoot, ref info) == 0 ? (info.i64Size, info.i64NumItems) : null;
    }

    /// <summary>
    /// 확인은 앱 · MCP의 정리 전 확인 창에서 이미 받았다. 셸의 확인 · 진행 창은 띄우지 않는다.
    /// 셸 API는 STA를 기대하므로 STA 스레드에서 부른다(호출자는 스레드 풀일 수 있다).
    /// </summary>
    public int Empty(string driveRoot)
    {
        if (driveRoot.Length != 3 || driveRoot[1] != ':' || driveRoot[2] != '\\') return unchecked((int)0x80070057); // E_INVALIDARG(null이면 모든 드라이브가 비워진다)
        int hr = unchecked((int)0x8000FFFF);
        var t = new Thread(() => hr = SHEmptyRecycleBinW(0, driveRoot, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND));
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        return hr;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHEmptyRecycleBinW(nint hwnd, string pszRootPath, uint dwFlags);
}

public sealed partial class Cleaner
{
    public const string RecycleBinChangedReason = "휴지통 내용이 바뀌어 건너뜀 — 다시 스캔하세요";

    /// <summary>
    /// 휴지통 항목 하나(드라이브 하나)를 비운다.
    /// <list type="bullet">
    /// <item>결과 객체는 위조될 수 있으므로 드라이브는 항목의 경로가 아니라 지금 고정 드라이브 목록(<c>subst</c> 제외)에서
    /// ID(<c>recycleBin:C:\</c>)와 정확히 맞는 것만 쓴다. 실제 사용자 환경에서만.</item>
    /// <item>비우기 직전에 휴지통 크기 · 개수를 다시 재서 스캔 때(= 확인 창에 보인 것)와 다르면 비우지 않는다.
    /// 스캔 뒤 들어온 파일(예: 방금 큰 파일에서 옮긴 것)까지 영구 삭제하지 않기 위해서다.</item>
    /// </list>
    /// </summary>
    private void EmptyRecycleBin(JunkItem item, CleanReport report, Func<bool>? isCancelled)
    {
        if (isCancelled?.Invoke() == true)
        {
            report.SkippedItems.Add(new(item.Name, "취소됨"));
            return;
        }
        if (!_locations.IsRealUser)
        {
            report.SkippedItems.Add(new(item.Name, "실제 사용자 환경이 아니라 휴지통을 비우지 않음"));
            return;
        }
        string? root = FixedDriveRoots().FirstOrDefault(r => string.Equals(item.Id, $"{JunkCategory.recycleBin}:{r}", StringComparison.OrdinalIgnoreCase));
        if (root is null)
        {
            report.SkippedItems.Add(new(item.Name, "고정 드라이브의 휴지통이 아님"));
            return;
        }
        if (_emptier.Query(root) is not { } now)
        {
            report.SkippedItems.Add(new(item.Name, "휴지통 크기를 확인할 수 없어 비우지 않음"));
            return;
        }
        if (now.Bytes <= 0)
        {
            report.SkippedItems.Add(new(item.Name, "휴지통이 이미 비어 있음"));
            return;
        }
        if (now.Bytes != item.Size || Math.Min(int.MaxValue, now.Items) != item.FileCount)
        {
            report.SkippedItems.Add(new(item.Name, RecycleBinChangedReason));
            report.Notes.Add($"{item.Name}: 스캔 때 {Format.Bytes(item.Size)} · {item.FileCount:N0}개, 지금 {Format.Bytes(now.Bytes)} · {now.Items:N0}개라 비우지 않았습니다.");
            return;
        }
        int hr = _emptier.Empty(root);
        long after = _emptier.Query(root)?.Bytes ?? 0;
        if (hr >= 0 || after < now.Bytes)
        {
            report.ProcessedCount++;
            report.FreedBytes += Math.Max(0, now.Bytes - after);
            if (after > 0) report.SkippedItems.Add(new(item.Name, $"일부 항목을 비우지 못함({Format.Bytes(after)} 남음)"));
            return;
        }
        report.SkippedItems.Add(new(item.Name, $"휴지통을 비우지 못함(0x{hr:X8})"));
    }

    /// <summary>시험 훅: 휴지통을 비울 수 있는 드라이브 루트(기본은 지금 PC의 고정 드라이브, <c>subst</c> 제외).</summary>
    internal Func<IEnumerable<string>> FixedDriveRoots { get; set; } = Win32.RecycleBinDriveRoots;
}
