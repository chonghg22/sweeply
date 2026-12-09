using System.Text;
using System.Text.RegularExpressions;

namespace Sweeply.Core;

/// <summary>
/// 앱 이름 · 게시자 이름을 남은 흔적 찾기에 쓸 꼴로 다듬고 비교한다(순수 문자열, 디스크를 읽지 않는다).
/// <list type="bullet">
/// <item>표시 이름의 버전 · 아키텍처 꼬리를 뗀다: <c>7-Zip 24.08 (x64)</c> → <c>7-Zip</c>, <c>Lumen Notes 4.2.1</c> → <c>Lumen Notes</c>.</item>
/// <item>게시자의 회사 꼬리를 뗀다: <c>Lumen Labs, Inc.</c> → <c>Lumen Labs</c>, <c>Microsoft Corporation</c> → <c>Microsoft</c>.</item>
/// <item>비교는 글자 · 숫자만 남긴 소문자(<see cref="Compact"/>)로 한다: <c>Lumen Notes</c> = <c>LumenNotes</c> = <c>lumen-notes</c>.</item>
/// <item>시스템 · 공용 이름(<see cref="NeverMatch"/>)은 이름으로도 게시자로도 쓰지 않는다.</item>
/// </list>
/// </summary>
public static partial class AppNames
{
    /// <summary>앱 이름 · 게시자 · 폴더 이름으로 절대 쓰지 않는 이름(Compact 꼴). 시스템 · 공용 폴더와 키다.</summary>
    public static readonly IReadOnlySet<string> NeverMatch = new HashSet<string>(StringComparer.Ordinal)
    {
        "microsoft", "windows", "windowsnt", "packages", "programs", "program", "programfiles", "programfilesx86", "programdata",
        "temp", "tmp", "commonfiles", "windowsapps", "startmenu", "classes", "policies", "wow6432node", "desktop", "documents",
        "downloads", "appdata", "local", "roaming", "locallow", "users", "user", "public", "default", "system", "system32",
        "syswow64", "cache", "caches", "log", "logs", "data", "app", "apps", "application", "applications", "update", "updates",
        "updater", "installer", "installers", "install", "setup", "uninstall", "uninstaller", "crashdumps", "crashreports",
        "settings", "config", "shared", "common", "sweeply", "sweeplytests", "inc", "llc", "ltd", "corp", "corporation",
        "company", "software", "clients", "registeredapplications", "appdatalow", "explorer", "shell", "fonts", "drivers",
        "onedrive", "dropbox", "googledrive", "icloud", "icloudrive", "box", "nvidia", "intel", "amd", "realtek",
    };

    private static readonly string[] CompanySuffixes =
    [
        "incorporated", "corporation", "company", "limited", "gmbh & co. kg", "gmbh", "s.a.r.l.", "sarl", "s.r.l.", "srl", "s.a.",
        "b.v.", "bv", "n.v.", "a.g.", "ag", "oy", "ab", "as", "aps", "pty ltd", "pty. ltd.", "pte ltd", "pte. ltd.", "co., ltd.",
        "co.,ltd.", "co. ltd.", "co ltd", "co.", "corp.", "corp", "inc.", "inc", "llc", "l.l.c.", "ltd.", "ltd", "plc", "k.k.",
        "kk", "(주)", "주식회사", "유한회사",
    ];

    /// <summary>표시 이름에서 버전 · 아키텍처 꼬리를 뗀다.</summary>
    public static string CleanName(string display)
    {
        string s = display.Trim();
        for (int i = 0; i < 4; i++)
        {
            string before = s;
            s = TrailingParen().Replace(s, "").Trim();     // (x64) (64-bit) (64-bit x64) (사용자) …
            s = TrailingVersion().Replace(s, "").Trim();   // 24.08, 4.2.1, v1.2, 2024
            s = TrailingArch().Replace(s, "").Trim();      // x64, 64-bit, amd64
            s = s.TrimEnd('-', '–', '—', ':', ',', '.', ' ');
            if (s == before) break;
        }
        return s.Length == 0 ? display.Trim() : s;
    }

    /// <summary>게시자 이름에서 회사 꼬리를 뗀다. 비었거나 시스템 이름이면 null.</summary>
    public static string? CleanPublisher(string? publisher)
    {
        var s = StripCompany(publisher);
        return IsUsable(s, 3) ? s : null;
    }

    /// <summary>회사 꼬리만 뗀다(시스템 이름 판정 없음).</summary>
    private static string? StripCompany(string? publisher)
    {
        if (string.IsNullOrWhiteSpace(publisher)) return null;
        string s = publisher.Trim().Trim('"');
        for (int i = 0; i < 3; i++)
        {
            string before = s;
            foreach (var suffix in CompanySuffixes)
            {
                if (s.Length > suffix.Length && s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    char sep = s[s.Length - suffix.Length - 1];
                    if (sep is ' ' or ',' or '.')
                    {
                        s = s[..^suffix.Length].TrimEnd(' ', ',', '.');
                        break;
                    }
                }
            }
            if (s.StartsWith("(주)", StringComparison.Ordinal)) s = s[3..].Trim();
            if (s.StartsWith("주식회사", StringComparison.Ordinal)) s = s[4..].Trim();
            if (s == before) break;
        }
        return s.Length == 0 ? null : s;
    }

    /// <summary>글자 · 숫자만 남긴 소문자(비교용).</summary>
    public static string Compact(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    /// <summary>이름으로 쓸 수 있는지: 비교 꼴이 <paramref name="minLength"/>자 이상이고 시스템 이름이 아님.</summary>
    public static bool IsUsable(string? name, int minLength = 3)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var c = Compact(name);
        return c.Length >= minLength && !NeverMatch.Contains(c) && !c.All(char.IsDigit);
    }

    /// <summary>
    /// 이 앱의 이름 후보(비교 꼴). 다듬은 이름, 게시자 이름으로 시작하면 그 뒤 부분(예: <c>Microsoft Teams</c> → <c>teams</c>).
    /// </summary>
    public static IReadOnlyList<string> NameKeys(string displayName, string? publisher)
    {
        var keys = new List<string>();
        string clean = CleanName(displayName);
        if (IsUsable(clean)) keys.Add(Compact(clean));
        // 게시자 이름(회사 꼬리를 뗀 것, 시스템 이름이어도)으로 시작하면 그 뒤 부분도 후보: "Microsoft Teams" → teams
        foreach (var pub in new[] { CleanPublisher(publisher), StripCompany(publisher) })
        {
            if (pub is null || !clean.StartsWith(pub + " ", StringComparison.OrdinalIgnoreCase)) continue;
            string rest = clean[(pub.Length + 1)..].Trim();
            if (IsUsable(rest, 4)) keys.Add(Compact(rest));
        }
        // 다듬지 않은 이름도(버전 없이 "Notepad++"처럼 기호만 다른 경우는 Compact가 같다)
        if (IsUsable(displayName) && !keys.Contains(Compact(displayName))) keys.Add(Compact(displayName));
        return keys.Distinct().ToList();
    }

    /// <summary>게시자 후보(비교 꼴): 다듬은 게시자, 원래 게시자.</summary>
    public static IReadOnlyList<string> PublisherKeys(string? publisher)
    {
        var keys = new List<string>();
        if (CleanPublisher(publisher) is { } p) keys.Add(Compact(p));
        if (publisher is not null && IsUsable(publisher) && !keys.Contains(Compact(publisher))) keys.Add(Compact(publisher));
        // 첫 낱말(5자 이상): "NetSarang Computer, Inc." → netsarang. 게시자 폴더 · 키 자체는 안에 이 앱 것만 있고 같은 게시자의
        // 다른 앱이 설치돼 있지 않을 때만 정확히 일치이고, 아니면 "함께 쓰는 곳"(기본 해제 + 경고)이다.
        if (CleanPublisher(publisher) is { } cp && cp.Contains(' ') && FirstWord(cp) is { Length: >= 5 } fw && IsUsable(fw, 5) && !keys.Contains(fw))
            keys.Add(fw);
        return keys;
    }

    /// <summary>이름이 비슷한지(정확히 같지는 않음): 앱 이름(5자 이상)을 품거나, 앱 이름의 첫 낱말(5자 이상)로 시작.</summary>
    public static bool IsSimilar(string folderCompact, string displayName, IReadOnlyList<string> nameKeys)
    {
        if (folderCompact.Length < 4 || NeverMatch.Contains(folderCompact)) return false;
        if (nameKeys.Contains(folderCompact)) return false;
        foreach (var k in nameKeys)
            if (k.Length >= 5 && folderCompact.Contains(k, StringComparison.Ordinal)) return true;
        var first = FirstWord(CleanName(displayName));
        return first is { Length: >= 5 } && !NeverMatch.Contains(first) && folderCompact.StartsWith(first, StringComparison.Ordinal);
    }

    private static string? FirstWord(string s)
    {
        var parts = s.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? null : Compact(parts[0]);
    }

    [GeneratedRegex(@"\s*\([^()]*\)\s*$")]
    private static partial Regex TrailingParen();

    [GeneratedRegex(@"\s+v?\d+(\.\d+)*([a-z]\d*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingVersion();

    [GeneratedRegex(@"\s+(x64|x86|amd64|arm64|64-bit|32-bit|64bit|32bit|win64|win32)$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingArch();
}
