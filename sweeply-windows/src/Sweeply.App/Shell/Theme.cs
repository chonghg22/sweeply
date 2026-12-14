using System.Windows;
using Microsoft.Win32;
using Sweeply.App.Services;

namespace Sweeply.App.Shell;

/// <summary>
/// 앱 테마. 라이트 = 초안 A(넓은 사이드바 · 컬러 타일), 다크 = 초안 B(아이콘 레일 · 게이지 카드).
/// 색은 <c>Themes/Light.xaml</c> · <c>Themes/Dark.xaml</c> 중 하나를 앱 리소스 맨 뒤에 끼워 바꾸고,
/// 레이아웃이 다른 부분(사이드바 · 홈 · 스마트 스캔)은 <see cref="Changed"/>를 받은 창이 다시 만든다.
/// '시스템 설정 따르기'는 Windows 앱 모드(HKCU …\Personalize\AppsUseLightTheme)를 읽고, 바뀌면 바로 따라간다.
/// </summary>
public static class Theme
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static readonly Uri LightUri = new("pack://application:,,,/Sweeply;component/Themes/Light.xaml");
    private static readonly Uri DarkUri = new("pack://application:,,,/Sweeply;component/Themes/Dark.xaml");
    private static readonly Uri StylesUri = new("pack://application:,,,/Sweeply;component/Styles.xaml");

    private static Application? _app;
    private static ResourceDictionary? _palette, _styles;
    private static bool _watching;

    /// <summary>지금 고른 값(설정에 저장되는 것)</summary>
    public static ThemeChoice Choice { get; private set; } = ThemeChoice.System;

    /// <summary>지금 실제로 그리는 테마가 다크(B)인가</summary>
    public static bool IsDark { get; private set; }

    /// <summary>명령줄 <c>--theme</c>로 정했으면 저장된 설정으로 덮지 않는다(캡처 도구 · 시험)</summary>
    public static bool PinnedByArgument { get; private set; }

    /// <summary>실제 테마(라이트 · 다크)가 바뀌었다. 창은 사이드바와 페이지를 다시 만든다.</summary>
    public static event Action? Changed;

    /// <summary>앱 시작 때 한 번. <paramref name="argument"/>는 <c>--theme</c> 값(light · dark · system · null).</summary>
    public static void Initialize(Application app, string? argument)
    {
        _app = app;
        PinnedByArgument = argument is "light" or "dark";
        Choice = Parse(argument);
        Apply(force: true);
        if (!_watching)
        {
            _watching = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            app.Exit += (_, _) => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
    }

    public static ThemeChoice Parse(string? value) => value switch
    {
        "light" => ThemeChoice.Light,
        "dark" => ThemeChoice.Dark,
        _ => ThemeChoice.System,
    };

    /// <summary>설정에서 고른 값을 적용한다(실제 테마가 바뀔 때만 <see cref="Changed"/>).</summary>
    public static void SetChoice(ThemeChoice choice)
    {
        Choice = choice;
        Apply(force: false);
    }

    /// <summary>저장된 설정 값. 명령줄로 정했으면 무시한다.</summary>
    public static void ApplySaved(ThemeChoice saved)
    {
        if (PinnedByArgument) return;
        SetChoice(saved);
    }

    /// <summary>Windows 앱 모드가 다크인가(값이 없거나 읽지 못하면 라이트)</summary>
    public static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }

    public static bool Resolve(ThemeChoice choice, Func<bool> systemDark) => choice switch
    {
        ThemeChoice.Light => false,
        ThemeChoice.Dark => true,
        _ => systemDark(),
    };

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (Choice != ThemeChoice.System || _app is null) return;
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)) return;
        _app.Dispatcher.BeginInvoke(() => Apply(force: false));
    }

    private static void Apply(bool force)
    {
        if (_app is null) return;
        bool dark = Resolve(Choice, SystemPrefersDark);
        if (!force && dark == IsDark && _palette is not null) return;
        IsDark = dark;
#pragma warning disable WPF0001
        _app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        // Fluent 사전이 들어간 뒤에 팔레트 · 공용 스타일을 맨 뒤에 둔다(같은 키는 뒤의 것이 이긴다)
        var merged = _app.Resources.MergedDictionaries;
        if (_palette is not null) merged.Remove(_palette);
        _styles ??= new ResourceDictionary { Source = StylesUri };
        merged.Remove(_styles);
        _palette = new ResourceDictionary { Source = dark ? DarkUri : LightUri };
        merged.Add(_palette);
        merged.Add(_styles);
        Changed?.Invoke();
    }
}
