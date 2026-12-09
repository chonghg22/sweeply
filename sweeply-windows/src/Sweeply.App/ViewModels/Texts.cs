using Sweeply.Core;

namespace Sweeply.App.ViewModels;

/// <summary>화면 문구(초안 ui-draft-v1과 같은 말투)</summary>
public static class Texts
{
    public static string CategoryTitle(JunkCategory c) => c switch
    {
        JunkCategory.systemItems => "시스템 항목",
        JunkCategory.webCache => "웹 캐시",
        _ => c.Title(),
    };

    public static string CategorySubtitle(JunkCategory c, IReadOnlyList<JunkItem> items) => c switch
    {
        JunkCategory.tempFiles => "마지막 수정이 7일 넘은 것만 · 사용 중인 파일은 건너뛰어요",
        JunkCategory.browserCaches => Join(items.Select(i => i.Name.Split(" · ")[0]).Distinct().Take(4)) + " · 방문 기록 · 쿠키 · 로그인은 그대로",
        JunkCategory.appCaches => Join(items.Select(i => i.Name.Split(" · ")[0]).Distinct().Take(4)) + " 캐시 폴더만",
        JunkCategory.webCache => "예전 Internet Explorer · WinINet 캐시",
        JunkCategory.thumbnailCache => "탐색기가 다시 만들어요 · 아이콘 캐시는 건드리지 않아요",
        JunkCategory.shaderCache => "다음 게임 실행이 잠깐 느려질 수 있어요",
        JunkCategory.crashDumps => "앱이 멈출 때 남긴 덤프 · 오류 보고",
        JunkCategory.developerCaches => "패키지 관리자 · 빌드 도구 캐시 · 다시 내려받아야 해요",
        JunkCategory.recycleBin => $"{Join(items.Select(i => i.Id.Split(':', 2)[^1].TrimEnd('\\')))} 휴지통 {items.Sum(i => (long)i.FileCount):N0}개 · 비우면 영구 삭제, 되돌릴 수 없어요",
        JunkCategory.systemItems => "관리자 권한이 필요해 용량만 보여 드려요 · 설정 › 저장소에서 정리",
        JunkCategory.virtualDisks => "용량만 보여 드려요 · 정리는 Docker Desktop · WSL에서 하세요",
        _ => c.Summary(),
    };

    private static string Join(IEnumerable<string> parts) => string.Join(" · ", parts);

    /// <summary>프로필 기준 위치를 탐색기 이름으로(Documents → 문서)</summary>
    public static string FriendlyFolder(string relative)
    {
        if (relative.Length == 0) return "사용자 폴더";
        var parts = relative.Split('\\');
        parts[0] = parts[0] switch
        {
            "Documents" => "문서",
            "Downloads" => "다운로드",
            "Desktop" => "바탕 화면",
            "Pictures" => "사진",
            "Videos" => "동영상",
            "Music" => "음악",
            _ => parts[0],
        };
        return string.Join('\\', parts);
    }
}
