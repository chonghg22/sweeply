using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sweeply.Core.PcCare;

/// <summary>바꾼 것의 종류</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChangeKind>))]
public enum ChangeKind
{
    /// <summary>시작 프로그램 켬/끔(StartupApproved 값)</summary>
    startup,
    /// <summary>예약 작업 사용/사용 안 함</summary>
    scheduledTask,
}

/// <summary>
/// 바꾸기 기록 한 줄. 바꾸기 <b>전에</b> 원래 값을 적고(<see cref="Status"/> = pending), 바꾼 뒤 결과 줄을 덧붙인다.
/// "원래대로 되돌리기"는 이 기록의 <see cref="Before"/>로 한다.
/// </summary>
public sealed record ChangeRecord
{
    public required string Id { get; init; }
    public required DateTimeOffset At { get; init; }
    public required ChangeKind Kind { get; init; }
    /// <summary>스캔 결과의 항목 ID(시작 프로그램) 또는 작업 경로(예약 작업)</summary>
    public required string Target { get; init; }
    public required string Display { get; init; }
    /// <summary>시작 프로그램: StartupApproved 키(<c>HKCU\…\StartupApproved\Run</c>)와 값 이름. 예약 작업: 작업 경로.</summary>
    public string? Location { get; init; }
    public string? ValueName { get; init; }
    /// <summary>
    /// 원래 값. 시작 프로그램은 16진 바이트(<c>02000000…</c>) 또는 <c>absent</c>(값이 없었음 = 켜짐),
    /// 예약 작업은 <c>enabled</c> · <c>disabled</c>.
    /// </summary>
    public required string Before { get; init; }
    public required string After { get; init; }
    /// <summary>되돌리기 기록이면 되돌린 원래 기록의 ID</summary>
    public string? UndoOf { get; init; }
    /// <summary>pending(바꾸기 직전) · done · failed</summary>
    public string Status { get; init; } = "pending";
    public string? Note { get; init; }
}

/// <summary>
/// 되돌리기 기록 파일(JSON Lines, 덧붙이기만 한다). 기본 위치 <c>%LOCALAPPDATA%\Sweeply\되돌리기\pc-care.jsonl</c>.
/// 시험은 임시 폴더의 파일을 쓴다. 이 파일은 기록만 하고, 다른 파일을 지우거나 옮기지 않는다.
/// </summary>
public sealed class ChangeJournal
{
    public string FilePath { get; }

    public ChangeJournal(string filePath) { FilePath = filePath; }

    public static ChangeJournal Default => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sweeply", "되돌리기", "pc-care.jsonl"));

    private static readonly object Gate = new();

    /// <summary>한 줄 덧붙이고 디스크까지 내린다. 못 쓰면 예외(그때 호출한 쪽은 바꾸지 않는다).</summary>
    public void Append(ChangeRecord record)
    {
        string line = JsonSerializer.Serialize(record, JournalJson.Default.ChangeRecord) + "\n";
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            using var fs = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read);
            var bytes = Encoding.UTF8.GetBytes(line);
            fs.Write(bytes);
            fs.Flush(flushToDisk: true);
        }
    }

    /// <summary>모든 줄(읽지 못한 줄은 건너뜀). 파일이 없으면 빈 목록.</summary>
    public IReadOnlyList<ChangeRecord> ReadAll()
    {
        if (!File.Exists(FilePath)) return [];
        var list = new List<ChangeRecord>();
        foreach (var line in File.ReadAllLines(FilePath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonSerializer.Deserialize(line, JournalJson.Default.ChangeRecord) is { } r) list.Add(r);
            }
            catch (JsonException) { }
        }
        return list;
    }

    /// <summary>
    /// 되돌릴 수 있는 바꾸기: 끝난(done) 바꾸기 중 아직 되돌리지 않은 것. 같은 ID의 마지막 상태 줄을 본다.
    /// 새것이 앞.
    /// </summary>
    public IReadOnlyList<ChangeRecord> Undoable()
    {
        var all = ReadAll();
        var last = all.GroupBy(r => r.Id).Select(g => g.Last()).ToList();
        var undone = last.Where(r => r.UndoOf is not null && r.Status == "done").Select(r => r.UndoOf!).ToHashSet();
        return last.Where(r => r.UndoOf is null && r.Status == "done" && !undone.Contains(r.Id)).OrderByDescending(r => r.At).ToList();
    }

    /// <summary>결과 줄 없이 pending으로 남은 기록(바꾼 뒤 기록을 못 쓴 경우 등)</summary>
    public IReadOnlyList<ChangeRecord> Pending() =>
        ReadAll().GroupBy(r => r.Id).Select(g => g.Last()).Where(r => r.Status == "pending").ToList();

    public static string NewId() => "chg_" + Guid.NewGuid().ToString("N")[..12];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ChangeRecord))]
internal sealed partial class JournalJson : JsonSerializerContext;
