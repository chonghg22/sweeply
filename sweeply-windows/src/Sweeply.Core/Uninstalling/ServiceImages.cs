using Microsoft.Win32;

namespace Sweeply.Core;

/// <summary>등록된 서비스 · 드라이버 하나(이름과 실행 파일 경로).</summary>
public sealed record ServiceImage(string Name, string ImagePath)
{
    /// <summary>실행 파일이 이 폴더 안에 있는지(따옴표 · 인자 · <c>\??\</c> 접두를 감안한 앞부분 비교)</summary>
    public bool IsUnder(string folder)
    {
        string f = folder.TrimEnd('\\') + "\\";
        return ImagePath.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 서비스 · 드라이버 등록(<c>HKLM\SYSTEM\CurrentControlSet\Services\*\ImagePath</c>)을 읽기만 한다. 앱을 제거한 뒤에도 서비스 · 드라이버
/// 등록이 남아 있으면 그 폴더를 지우는 순간 부팅 · 실행 오류가 날 수 있어서, 남은 흔적 정리에서 그 앱의 폴더 항목을 막는 데 쓴다.
/// </summary>
public static class ServiceRegistry
{
    public static IReadOnlyList<ServiceImage> ReadImages()
    {
        var list = new List<ServiceImage>();
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var services = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (services is null) return list;
            foreach (var name in services.GetSubKeyNames())
            {
                try
                {
                    using var k = services.OpenSubKey(name);
                    if (k?.GetValue("ImagePath") is string image && Normalize(image) is { } path) list.Add(new ServiceImage(name, path));
                    // svchost 서비스는 실제 코드가 Parameters\ServiceDll(또는 키 바로 아래 ServiceDll)에 있다
                    using var parameters = k?.OpenSubKey("Parameters");
                    foreach (var dll in new[] { parameters?.GetValue("ServiceDll"), k?.GetValue("ServiceDll") })
                        if (dll is string d && Normalize(d) is { } dp) list.Add(new ServiceImage(name, dp));
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return list;
    }

    /// <summary><c>"C:\…\svc.exe" -k x</c> · <c>\??\C:\…</c> · <c>\SystemRoot\…</c> · <c>system32\drivers\x.sys</c>를 절대 경로 앞부분으로.</summary>
    public static string? Normalize(string image)
    {
        string s = image.Trim();
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            s = end > 1 ? s[1..end] : s.Trim('"');
        }
        if (s.StartsWith(@"\??\", StringComparison.Ordinal)) s = s[4..];
        else if (s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith(@"\\.\", StringComparison.Ordinal)) s = s[4..];
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(windows, s[@"\SystemRoot\".Length..]);
        else if (s.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(windows, s);
        return s.Length > 3 && s[1] == ':' ? s : null;
    }
}
