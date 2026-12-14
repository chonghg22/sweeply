using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Sweeply.App.Services;
using Sweeply.App.ViewModels;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Views;

/// <summary>설정: 화면 테마(시스템 따르기 · 라이트 · 다크), 새 버전 알림(기본 꺼짐), 버전, 라이선스, 개인 정보 안내.</summary>
public sealed class SettingsPage : UserControl, IDetachable
{
    private readonly SettingsViewModel _vm;
    private readonly ISystemLinks _links;
    private readonly TextBlock _status = T("", "Secondary", 13);
    private readonly Button _checkNow = Btn("지금 확인", "\uE72C");
    private readonly Button _openRelease = Btn("릴리스 페이지 열기", "\uE8A7", accent: true);
    private readonly StackPanel _updateDetail = new() { Margin = new Thickness(40, 12, 0, 0) };
    private readonly Dictionary<ThemeChoice, RadioButton> _themeButtons = [];

    public SettingsPage(SettingsViewModel vm, ISystemLinks links)
    {
        _vm = vm;
        _links = links;
        var page = new StackPanel().PageMargin();
        page.Children.Add(Header("설정", "화면 테마 · 새 버전 알림 · 버전 · 라이선스"));

        page.Children.Add(T("화면", "SectionHeader").M(2, 0, 0, 10));
        var choices = new WrapPanel { Margin = new Thickness(40, 12, 0, 0) };
        foreach (var (choice, label) in new[] { (ThemeChoice.System, "시스템 설정 따르기"), (ThemeChoice.Light, "라이트"), (ThemeChoice.Dark, "다크") })
        {
            var rb = new RadioButton { Style = S("ChoiceItem"), Content = label, GroupName = "theme", IsChecked = vm.Theme == choice, Margin = new Thickness(0, 0, 8, 6) }.Named(label);
            rb.Checked += (_, _) => _vm.Theme = choice;
            _themeButtons[choice] = rb;
            choices.Children.Add(rb);
        }
        page.Children.Add(Card(V(Row(Glyph("", 20).M(4, 0, 0, 0),
            V(T("테마", "BodyStrong"),
                T("기본은 Windows의 앱 모드(라이트 · 다크)를 따르고, 바뀌면 바로 따라가요. 라이트는 컬러 타일, 다크는 게이지 화면이에요.", "Secondary")
                    .Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 2, 0, 0)), null), choices)));

        page.Children.Add(T("업데이트", "SectionHeader"));
        var toggle = Switch(vm.UpdateCheckEnabled).Named("새 버전 알림")
            .Bind(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, vm, nameof(SettingsViewModel.UpdateCheckEnabled), System.Windows.Data.BindingMode.TwoWay);
        var head = Row(Glyph("\uEA8F", 20).M(4, 0, 0, 0),
            V(T("새 버전 알림", "BodyStrong"),
                T("켜면 하루 한 번 GitHub Releases에서 새 버전이 나왔는지만 확인해요. 내려받거나 설치하지 않아요.", "Secondary").M(0, 2, 0, 0)),
            toggle);
        _checkNow.Click += async (_, _) => await _vm.CheckNowAsync();
        _openRelease.Click += (_, _) => _links.Open(_vm.Latest?.Page ?? SettingsViewModel.ReleasesUri);
        _updateDetail.Children.Add(Row(null, _status.VCenter(), H(_openRelease.M(0, 0, 8, 0), _checkNow), 0));
        page.Children.Add(Card(V(head, _updateDetail)));

        page.Children.Add(T("정보", "SectionHeader"));
        var notes = Btn("릴리스 노트", "\uE8A7");
        notes.Click += (_, _) => _links.Open(SettingsViewModel.ReleasesUri);
        page.Children.Add(Card(Row(Glyph("\uE946", 20).M(4, 0, 0, 0),
            V(T($"Sweeply {vm.Version}", "BodyStrong"), T("Windows 미리보기 · 관리자 권한 없이 돌아요", "Secondary").M(0, 2, 0, 0)), notes)));
        var license = Btn("라이선스 보기", "\uE8A7");
        license.Click += (_, _) => _links.Open(SettingsViewModel.LicenseUri);
        page.Children.Add(Card(Row(Glyph("\uE8A5", 20).M(4, 0, 0, 0),
            V(T("라이선스", "BodyStrong"), T(vm.License, "Secondary").M(0, 2, 0, 0)), license)));
        page.Children.Add(Card(Row(Glyph("\uE72E", 20).M(4, 0, 0, 0),
            V(T("개인 정보", "BodyStrong"),
                T("Sweeply는 사용 정보를 보내지 않아요. 새 버전 알림을 켰을 때만 GitHub에 익명으로 최신 버전을 물어봐요.", "Secondary").M(0, 2, 0, 0)), null)));

        Content = Scroll(page);
        _vm.PropertyChanged += OnChanged;
        Update();
    }

    public void Detach() => _vm.PropertyChanged -= OnChanged;

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess()) Dispatcher.BeginInvoke(Update);
        else Update();
    }

    private void Update()
    {
        _updateDetail.Visibility = _vm.UpdateCheckEnabled ? Visibility.Visible : Visibility.Collapsed;
        string last = _vm.LastCheck is { } t ? $"마지막 확인 {t.LocalDateTime:yyyy-MM-dd HH:mm}" : "아직 확인하지 않았어요";
        _status.Text = _vm.Status is { } s ? $"{s} · {last}" : last;
        _checkNow.IsEnabled = !_vm.IsChecking;
        _openRelease.Visibility = _vm.UpdateAvailable ? Visibility.Visible : Visibility.Collapsed;
        if (_themeButtons.TryGetValue(_vm.Theme, out var rb) && rb.IsChecked != true) rb.IsChecked = true;
    }
}
