using System.Text;
using Sweeply.Core;

namespace Sweeply.Mcp;

/// <summary>확인 창에 보여 줄 내용(화면 5b-mcp-confirm). 맥 <c>ConfirmationRequest</c>와 같은 내용을 Windows 글로 쓴다.</summary>
public sealed record ConfirmationRequest
{
    /// <summary>요청한 AI 앱 이름(앱이 스스로 밝힌 이름, <see cref="DisplayName"/>로 다듬은 것)</summary>
    public required string ClientName { get; init; }
    /// <summary>예: "정크 정리"</summary>
    public required string ActionTitle { get; init; }
    /// <summary>실행 단추 글(예: "지우기", "휴지통으로 옮기기")</summary>
    public required string ConfirmLabel { get; init; }
    /// <summary>되돌릴 수 없게 바로 지우는지(아니면 휴지통으로 옮긴다)</summary>
    public required bool Permanent { get; init; }
    /// <summary>한 줄씩: (이름, 용량)</summary>
    public required IReadOnlyList<(string Name, string Size)> Lines { get; init; }
    public required int ItemCount { get; init; }
    public required long TotalBytes { get; init; }
    /// <summary>주의 항목 경고(한 줄씩)</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public required TimeSpan Timeout { get; init; }

    public const int MaxLines = 8;
    public const int MaxWarnings = 5;

    /// <summary>창 제목</summary>
    public const string WindowTitle = "Sweeply — 정리 요청 확인";

    /// <summary>큰 제목: "Claude Desktop이 정리를 요청했어요"</summary>
    public string Heading => $"{ClientName}{Korean.SubjectParticle(ClientName)} 정리를 요청했어요";

    /// <summary>본문(목록 · 경고). 맨 아래 시간 안내는 <see cref="Countdown"/>.</summary>
    public string Body
    {
        get
        {
            var sb = new StringBuilder();
            sb.Append($"「{ClientName}」에서 Sweeply로 다음을 {(Permanent ? "지우려고" : "휴지통으로 옮기려고")} 합니다.\n\n");
            sb.Append($"{ActionTitle} · {ItemCount}개 · {Format.Bytes(TotalBytes)}\n");
            sb.Append(Permanent ? "바로 삭제 — 되돌릴 수 없음\n" : "휴지통으로 이동 — 되돌릴 수 있음\n");
            foreach (var (name, size) in Lines.Take(MaxLines)) sb.Append($"\n•  {name}   {size}");
            if (Lines.Count > MaxLines) sb.Append($"\n•  … 외 {Lines.Count - MaxLines}개");
            if (Warnings.Count > 0)
            {
                sb.Append('\n');
                foreach (var w in Warnings.Take(MaxWarnings)) sb.Append($"\n⚠ {w}");
                if (Warnings.Count > MaxWarnings) sb.Append($"\n⚠ … 외 {Warnings.Count - MaxWarnings}개");
            }
            return sb.ToString();
        }
    }

    /// <summary>맨 아래 안내(남은 초를 매초 바꾼다)</summary>
    public static string Countdown(int secondsLeft) => $"직접 요청한 일이 아니면 취소를 누르세요. {secondsLeft}초 안에 누르지 않으면 취소돼요.";

    /// <summary>앱이 밝힌 이름을 창에 넣을 수 있게 다듬는다: 제어 문자 · 방향 바꾸기 문자 제거, 길이 제한. 없으면 "이름을 밝히지 않은 AI 앱".</summary>
    public static string DisplayName(string? raw)
    {
        const string unnamed = "이름을 밝히지 않은 AI 앱";
        if (raw is null) return unnamed;
        string cleaned = new string(raw.Where(c => !char.IsControl(c) && !IsInvisibleFormat(c)).ToArray()).Trim();
        if (cleaned.Length == 0) return unnamed;
        return cleaned.Length > 60 ? cleaned[..60] + "…" : cleaned;
    }

    /// <summary>목록 한 줄에 넣을 이름(파일 이름 등)을 다듬는다: 제어 · 방향 문자 제거, 길이 제한.</summary>
    public static string CleanLine(string raw, int max = 80)
    {
        string cleaned = new string(raw.Select(c => char.IsControl(c) ? ' ' : c).Where(c => !IsInvisibleFormat(c)).ToArray()).Trim();
        return cleaned.Length > max ? cleaned[..(max - 1)] + "…" : cleaned;
    }

    /// <summary>
    /// 확인 창에 넣을 파일 경로: <b>파일 이름은 절대 자르지 않는다</b>(무엇을 옮기는지 알아볼 수 있게). 길면 가운데 폴더를 <c>…</c>로 줄이고
    /// 맨 앞(드라이브 · <c>%USERPROFILE%</c>)과 파일 이름에 가까운 폴더를 남긴다. 제어 · 방향 문자는 지운다.
    /// </summary>
    public static string PathLine(string raw, int max = 80)
    {
        string cleaned = new string(raw.Select(c => char.IsControl(c) ? ' ' : c).Where(c => !IsInvisibleFormat(c)).ToArray()).Trim();
        if (cleaned.Length <= max) return cleaned;
        var parts = cleaned.Split('\\');
        if (parts.Length <= 2) return cleaned; // 이름만 길다 — 그대로(자르지 않는다)
        string head = parts[0], name = parts[^1];
        var tail = new List<string> { name };
        int length = head.Length + 2 + name.Length; // "head\…\" + name
        for (int i = parts.Length - 2; i >= 1; i--)
        {
            if (length + parts[i].Length + 1 > max) break;
            tail.Insert(0, parts[i]);
            length += parts[i].Length + 1;
        }
        bool skipped = tail.Count < parts.Length - 1;
        return skipped ? $"{head}\\…\\{string.Join('\\', tail)}" : cleaned;
    }

    /// <summary>글자 방향을 바꾸거나 보이지 않는 서식 문자(RLO · LRO · 격리 · ZWJ 등) — 확인 창의 글을 속이는 데 쓰일 수 있다</summary>
    private static bool IsInvisibleFormat(char c)
    {
        int u = c;
        return u is 0x200B or 0x200C or 0x200D or 0x200E or 0x200F or 0x2028 or 0x2029 or 0xFEFF
            or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069);
    }
}

/// <summary>확인 결과. 지우는 것은 <see cref="Approved"/>일 때뿐이다.</summary>
/// <remarks>
/// 기본값(0)은 <see cref="Unavailable"/>(거부)다. <c>default(ConfirmationResult)</c> · 초기화하지 않은 값이 승인이 되지 않게
/// <see cref="Approved"/>는 0이 아닌 값으로 맨 뒤에 둔다(시험이 고정한다).
/// </remarks>
public enum ConfirmationOutcome
{
    /// <summary>확인 창을 띄울 수 없다(비대화형 세션 등) — 무조건 거부. 기본값.</summary>
    Unavailable = 0,
    Cancelled = 1,
    TimedOut = 2,
    Approved = 3,
}

public readonly record struct ConfirmationResult(ConfirmationOutcome Outcome, string? Reason = null)
{
    public static ConfirmationResult Unavailable(string reason) => new(ConfirmationOutcome.Unavailable, reason);
}

/// <summary>지우기 직전에 사람에게 묻는다. 실제는 <see cref="TaskDialogConfirmer"/>, 시험은 가짜를 넣는다(시험 프로젝트 안에만 있다).</summary>
public interface IConfirmer
{
    ConfirmationResult Confirm(ConfirmationRequest request);
}

internal static class Korean
{
    /// <summary>"이" 또는 "가". 한글은 받침으로, 영문 · 숫자는 끝소리로 어림한다(Desktop → 이, Cursor · Code → 가).</summary>
    public static string SubjectParticle(string word)
    {
        char last = word.TrimEnd().LastOrDefault(c => char.IsLetterOrDigit(c));
        if (last == default) return "이(가)";
        if (last >= '가' && last <= '힣') return (last - '가') % 28 == 0 ? "가" : "이";
        if (char.IsDigit(last)) return "013678".Contains(last) ? "이" : "가";
        char l = char.ToLowerInvariant(last);
        if (l is >= 'a' and <= 'z') return "aeiouyrw".Contains(l) ? "가" : "이";
        return "이(가)";
    }
}
