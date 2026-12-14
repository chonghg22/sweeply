using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Sweeply.App.ViewModels;

namespace Sweeply.App.Services;

/// <summary>정리 전 확인 창. 앱 안의 확인 창은 기본 단추가 '정리하기'다(확정된 결정).</summary>
public interface IConfirmService
{
    Task<bool> ConfirmCleanAsync(CleanPlan plan);
    Task<bool> ConfirmTrashAsync(TrashPlan plan);
}

/// <summary>Windows 설정 · 웹 페이지 열기(셸 실행 대신 WinRT Launcher를 쓴다).</summary>
public interface ISystemLinks
{
    /// <summary>설정 › 시스템 › 저장소(관리자 항목은 여기서 정리하도록 안내)</summary>
    void OpenStorageSettings();
    void Open(Uri uri);
}

public sealed class SystemLinks : ISystemLinks
{
    public void OpenStorageSettings() => Open(new Uri("ms-settings:storagesense"));

    public void Open(Uri uri)
    {
        if (uri.Scheme is not ("https" or "ms-settings")) return;
        _ = Windows.System.Launcher.LaunchUriAsync(uri);
    }
}

/// <summary>앱 설정(<c>%LOCALAPPDATA%\Sweeply\settings.json</c>)</summary>
public sealed record AppSettings
{
    /// <summary>새 버전 알림. 기본은 꺼짐. 켜면 GitHub Releases를 하루 한 번 익명으로 확인만 한다(자동 설치 없음).</summary>
    public bool UpdateCheckEnabled { get; init; }
    public DateTimeOffset? LastUpdateCheck { get; init; }

    /// <summary>화면 테마. 기본은 Windows 설정(앱 모드)을 따른다.</summary>
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>앱 제거 목록 정렬(마지막으로 고른 것). 기본은 이름 오름.</summary>
    public Sweeply.Ui.Uninstall.AppSortKey AppSort { get; init; } = Sweeply.Ui.Uninstall.AppSortKey.Name;
    public bool AppSortDescending { get; init; }
}

/// <summary>설정의 테마 고르기: 시스템 설정 따르기(기본) · 라이트(초안 A) · 다크(초안 B)</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ThemeChoice>))]
public enum ThemeChoice { System, Light, Dark }

public interface ISettingsStore
{
    AppSettings Load();
    void Save(AppSettings settings);
}

public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _path;

    public JsonSettingsStore(string? path = null) =>
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sweeply", "settings.json");

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_path)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Options) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return new();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(settings, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public sealed record ReleaseInfo(string Version, Uri Page);

/// <summary>최신 릴리스 확인(읽기만). 내려받기 · 설치는 하지 않는다.</summary>
public interface IUpdateSource
{
    Task<ReleaseInfo?> LatestAsync(CancellationToken cancel);
}

public sealed class GitHubReleases : IUpdateSource
{
    public const string Repository = "chonghg22/sweeply";
    public static readonly Uri ReleasesPage = new($"https://github.com/{Repository}/releases");
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        // 익명 요청. 사용자를 알아볼 수 있는 정보는 보내지 않는다.
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Sweeply-Windows", AppInfo.Version));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public async Task<ReleaseInfo?> LatestAsync(CancellationToken cancel)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false));
        return Parse(doc.RootElement);
    }

    /// <summary>
    /// 응답을 읽는다. 모양이 이상하면(객체가 아님 · 문자열이 아님) null. 릴리스 페이지 주소는
    /// <c>https://github.com/chonghg22/sweeply/releases/…</c>일 때만 쓰고, 아니면 릴리스 목록 페이지로 바꾼다.
    /// </summary>
    internal static ReleaseInfo? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String || tag.GetString() is not { Length: > 0 and <= 64 } version)
            return null;
        Uri page = ReleasesPage;
        if (root.TryGetProperty("html_url", out var url) && url.ValueKind == JsonValueKind.String
            && Uri.TryCreate(url.GetString(), UriKind.Absolute, out var u) && IsOurReleasePage(u))
            page = u;
        return new ReleaseInfo(version, page);
    }

    internal static bool IsOurReleasePage(Uri u) =>
        u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && string.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(u.UserInfo)
        && u.AbsolutePath.StartsWith($"/{Repository}/releases/", StringComparison.Ordinal);
}

public static class AppInfo
{
    /// <summary>저장소의 VERSION 파일 값(빌드 때 들어감)</summary>
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var info = typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        int plus = info.IndexOf('+');
        return plus > 0 ? info[..plus] : info;
    }

    /// <summary>"v0.5.0" · "0.5.0" 같은 태그가 지금 버전보다 새 것이면 true.</summary>
    public static bool IsNewer(string candidate, string current)
    {
        static Version? Parse(string s)
        {
            s = s.Trim().TrimStart('v', 'V');
            int dash = s.IndexOfAny(['-', '+']);
            if (dash > 0) s = s[..dash];
            return System.Version.TryParse(s, out var v) ? v : null;
        }
        return Parse(candidate) is { } a && Parse(current) is { } b && a > b;
    }
}
