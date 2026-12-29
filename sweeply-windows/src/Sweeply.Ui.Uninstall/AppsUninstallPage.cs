using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Sweeply.Core;
using static Sweeply.Ui.Uninstall.Ui;

namespace Sweeply.Ui.Uninstall;

/// <summary>
/// "앱 제거" 페이지 전체(앱 본체의 탐색 항목에 그대로 넣는다). 단계마다 화면을 바꾸고, 확인 창은 페이지 위에 덮는다.
/// 앱 본체 연결: <c>new AppsUninstallPage(new UninstallViewModel(UninstallEngine.Current))</c>, 처음 보일 때 <see cref="UninstallViewModel.RefreshAsync"/>.
/// </summary>
public sealed class AppsUninstallPage : UserControl
{
    public UninstallViewModel Model { get; }
    /// <summary>미리보기 캡처용: 지금 목록의 정렬 메뉴를 연다</summary>
    internal static Action? OpenSortMenuForPreview { get; set; }
    private readonly ContentControl _body = new();
    private readonly Grid _dialogLayer = new() { Visibility = Visibility.Collapsed };
    private readonly ContentControl _dialogHost = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private AppListView? _list;
    private UninstallStage? _shown;
    private UninstallViewModel.Dialog _shownDialog;
    private object? _shownSubject;
    /// <summary>확인 창을 띄운 단추 · 체크 상자(종류와 자동화 이름). 뒤 화면은 다시 그려지므로 개체가 아니라 이것으로 되찾는다.</summary>
    private (Type Type, string Name)? _focusBehind;
    private DateTime _dialogOpenedAt;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    public AppsUninstallPage(UninstallViewModel model)
    {
        Model = model;
        Resources.MergedDictionaries.Add(Ui.Resources);
        var root = new Grid();
        root.Children.Add(_body);
        _dialogLayer.Bg("Sw.Smoke");
        _dialogLayer.Children.Add(_dialogHost);
        root.Children.Add(_dialogLayer);
        Content = root;
        Model.Changed += () => Dispatcher.BeginInvoke(Render);
        _clock.Tick += (_, _) => { if (Model.Stage == UninstallStage.Running && Model.RunResult is null) Render(force: true); };
        Loaded += (_, _) => _clock.Start();
        Unloaded += (_, _) => _clock.Stop();
        PreviewKeyDown += (_, e) => { if (ShouldSwallowKey(e.Key, e.IsRepeat, DateTime.UtcNow)) e.Handled = true; };
        Render();
    }

    /// <summary>
    /// 확인 창이 떠 있을 때 Enter · Space 자동 반복과 창이 뜬 직후의 Enter · Space를 먹는다(본 창의 확인 창과 같은 규칙).
    /// 이 화면은 확인 창을 직접 띄우므로 본 창의 규칙이 닿지 않는다.
    /// </summary>
    internal bool ShouldSwallowKey(Key key, bool isRepeat, DateTime utcNow) =>
        Model.OpenDialog != UninstallViewModel.Dialog.None
        && DialogKeys.ShouldSwallow(key, isRepeat, _shownDialog == UninstallViewModel.Dialog.None ? TimeSpan.Zero : utcNow - _dialogOpenedAt);

    private void Render() => Render(force: false);

    private void Render(bool force)
    {
        var stage = Model.Stage;
        // 아래에서 화면을 다시 그리면 초점이 창으로 빠지므로 그 전에 적어 둔다
        if (_shownDialog == UninstallViewModel.Dialog.None && Model.OpenDialog != UninstallViewModel.Dialog.None)
            _focusBehind = Keyboard.FocusedElement is Control c && _body.IsAncestorOf(c) ? (c.GetType(), NameOf(c)) : null;
        if (stage == UninstallStage.List)
        {
            if (_shown != UninstallStage.List || _list is null) { _list = new AppListView(Model); _body.Content = _list; }
            else _list.Update();
        }
        else
        {
            _list = null;
            _body.Content = stage switch
            {
                UninstallStage.Running => Progress(),
                UninstallStage.Scanning => Busy(1, "남은 흔적을 찾는 중", "이름 · 게시자 · 설치 경로 · 제품 코드로 찾아요. 찾기는 아무것도 지우지 않아요."),
                UninstallStage.Leftovers => new LeftoversView(Model),
                UninstallStage.Cleaning => Busy(2, "정리하는 중", "파일은 휴지통으로 옮기고, 레지스트리는 .reg로 백업한 뒤 지워요."),
                _ => Done(),
            };
        }
        _shown = stage;
        _ = force;
        RenderDialog();
    }

    private void RenderDialog()
    {
        object? subject = Model.OpenDialog switch
        {
            UninstallViewModel.Dialog.None => null,
            UninstallViewModel.Dialog.ConfirmClean => Model.Pending,
            _ => Model.Plan,
        };
        // 같은 것을 묻는 창은 다시 만들지 않는다(뒤에서 목록이 바뀔 때마다 초점이 튀지 않게)
        if (Model.OpenDialog == _shownDialog && ReferenceEquals(subject, _shownSubject)) return;
        _shownDialog = Model.OpenDialog;
        _shownSubject = subject;
        _dialogOpenedAt = DateTime.UtcNow;
        UIElement? dialog = Model.OpenDialog switch
        {
            UninstallViewModel.Dialog.ConfirmUninstall => UninstallConfirm(),
            UninstallViewModel.Dialog.ConfirmClean => new LeftoversConfirmDialog(Model),
            UninstallViewModel.Dialog.ConfirmBroken => BrokenConfirm(),
            _ => null,
        };
        _dialogHost.Content = dialog;
        _dialogLayer.Visibility = dialog is null ? Visibility.Collapsed : Visibility.Visible;
        // 덮기만 하면 키보드 · UI 자동화는 뒤 화면에 닿는다 — 본 창의 확인 창처럼 뒤를 막는다
        _body.IsEnabled = dialog is null;
        if (dialog is null && _focusBehind is { } behind)
        {
            _focusBehind = null;
            _body.UpdateLayout(); // 새로 그린 화면의 단추가 만들어진 뒤에 찾는다
            Descendants<Control>(_body).FirstOrDefault(c => c.GetType() == behind.Type && c.IsEnabled && c.Focusable && NameOf(c) == behind.Name)?.Focus();
        }
        if (dialog is FrameworkElement fe) fe.Loaded += (_, _) => FocusDefault(fe);
    }

    private static void FocusDefault(FrameworkElement dialog)
    {
        // 기본 단추(취소)에 초점. 정리 · 제거는 그 단추를 직접 눌러야 한다
        foreach (var b in Descendants<Button>(dialog)) if (b.IsDefault) { b.Focus(); Keyboard.Focus(b); return; }
    }

    private static string NameOf(Control c) => UIElementAutomationPeer.CreatePeerForElement(c)?.GetName() ?? "";

    private static IEnumerable<TElement> Descendants<TElement>(DependencyObject d) where TElement : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is TElement e) yield return e;
            foreach (var x in Descendants<TElement>(c)) yield return x;
        }
    }

    // ---- 단계 표시 ----

    /// <summary>
    /// 단계 표시. <paramref name="logical"/>: 0 공식 제거 프로그램 · 1 남은 흔적 찾기 · 2 정리 · 3 완료.
    /// 관리자 제거는 앞에 '관리자 확인'이 붙고(4단계), 제거 프로그램이 없는 앱은 흔적 찾기부터(2단계).
    /// </summary>
    internal static UIElement Stepper(UninstallViewModel vm, int logical)
    {
        if (vm.Broken) return Stepper(["남은 흔적 찾기", "정리"], logical - 1);
        if (vm.IsAdminRun)
            return Stepper(["관리자 확인", "공식 제거 프로그램", "남은 흔적 찾기", "정리"], logical == 0 && vm.AdminStarted is null ? 0 : logical + 1);
        return Stepper(["공식 제거 프로그램", "남은 흔적 찾기", "정리"], logical);
    }

    internal static UIElement Stepper(string[] names, int current)
    {
        var p = H();
        for (int i = 0; i < names.Length; i++)
        {
            bool done = i < current, now = i == current;
            var dot = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1.5),
                Child = done ? Glyph("\uE73E", 12, "TextOnAccentFillColorPrimaryBrush")
                    : T((i + 1).ToString(), "BodyStrong", 12).Also(t =>
                    {
                        t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center;
                        if (now) t.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
                    }),
            };
            if (done) dot.Bg("Sw.Ok").SetResourceReference(Border.BorderBrushProperty, "Sw.Ok");
            else if (now) dot.Bg("AccentFillColorDefaultBrush").SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
            else dot.SetResourceReference(Border.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");
            p.Children.Add(dot);
            p.Children.Add(T(names[i], now ? "BodyStrong" : "Body").Fg(done || now ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush").VCenter().M(8, 0, 0, 0));
            if (i < names.Length - 1)
                p.Children.Add(new Border { Width = names.Length > 3 ? 40 : 48, Height = 1, Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center }
                    .Bg(done ? "Sw.Ok" : "ControlStrongStrokeColorDefaultBrush"));
        }
        p.Margin = new Thickness(0, 0, 0, 18);
        return p;
    }

    internal static UIElement AppBadge(AppEntry app, string sub) =>
        Row(Initial(app.Name, 48, 20), V(T(app.Name, "Subtitle"), T(sub, "Secondary", 13).M(0, 2, 0, 0)).VCenter(), null);

    internal static string KindText(AppEntry a) => a.Source switch
    {
        AppSource.msix => "스토어 앱",
        AppSource.win32User => "데스크톱 앱(이 사용자)",
        _ => "데스크톱 앱(모든 사용자)",
    };

    private UIElement Busy(int step, string title, string sub)
    {
        var page = new StackPanel().PageMargin();
        page.Children.Add(Header("앱 제거", Model.Target is { } t ? $"{AppNames.CleanName(t.Name)} · {title}" : title));
        page.Children.Add(Stepper(Model, step));
        page.Children.Add(Card(Row(new ProgressBar { IsIndeterminate = true, Width = 120, Height = 4 }.VCenter(),
            V(T(title, "BodyStrong"), T(sub, "Secondary").Also(x => x.TextWrapping = TextWrapping.Wrap).M(0, 2, 0, 0)), null), new Thickness(20, 16, 20, 16)));
        return Scroll(page);
    }

    // ---- 확인: 제거 시작 ----

    private UIElement UninstallConfirm()
    {
        var plan = Model.Plan!;
        var app = plan.App;
        if (plan.RequiresAdmin) return AdminConfirm(plan);
        bool store = plan.Kind == UninstallKind.msixPackage;
        var body = new StackPanel { Margin = new Thickness(24, 24, 24, 20) };
        body.Children.Add(T($"{AppNames.CleanName(app.Name)}을(를) 제거할까요?", "Subtitle").M(0, 0, 0, 6));
        body.Children.Add(T(store
                ? "Windows가 이 사용자 계정에서 앱과 앱 데이터를 지워요. 휴지통에는 남지 않아요. 다시 쓰려면 Microsoft Store에서 받으면 돼요."
                : "앱이 설치할 때 넣어 둔 공식 제거 프로그램을 열어요. 그 창에서 진행하면 되고, 끝나면 Sweeply가 남은 흔적을 찾아 보여 드려요.", "Body")
            .Fg("TextFillColorSecondaryBrush").M(0, 0, 0, 12));
        body.Children.Add(T(store ? "제거할 패키지" : "실행할 명령", "Secondary"));
        body.Children.Add(Code(plan.DisplayCommand).M(0, 4, 0, 12));
        if (plan.RunningProcesses.Count > 0)
            body.Children.Add(InfoBar($"{string.Join(", ", plan.RunningProcesses.Take(3))}이(가) 실행 중이에요.", "먼저 앱을 종료하면 제거 프로그램이 깔끔하게 끝나요.", "caution"));
        var ok = Btn(store ? "제거" : "제거 프로그램 열기", accent: true, click: () => _ = Model.StartUninstallAsync());
        var cancel = Btn("취소", click: Model.CloseDialog);
        return DialogFrame(body, ok, cancel, 560);
    }

    private UIElement AdminConfirm(UninstallPlan plan)
    {
        var app = plan.App;
        var body = new StackPanel { Margin = new Thickness(24, 24, 24, 20) };
        body.Children.Add(T($"{AppNames.CleanName(app.Name)}을(를) 관리자 권한으로 제거할까요?", "Subtitle").Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 0, 0, 6));
        body.Children.Add(T("컴퓨터 전체에 설치된 앱이라 이 PC의 모든 사용자에게서 지워져요. 다음에 Windows 확인 창(UAC)이 한 번 떠요. " + UacGuide.HowToCheck + " ‘아니요’를 누르면 아무것도 바뀌지 않아요.", "Body")
            .Fg("TextFillColorSecondaryBrush").Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 0, 0, 12));
        body.Children.Add(T("도우미가 실행할 명령 · 레지스트리에서 다시 읽어 직접 만들어요", "Secondary"));
        body.Children.Add(Code(plan.DisplayCommand).M(0, 4, 0, 12));
        if (plan.Quiet) body.Children.Add(InfoBar("창 없이 진행돼요.", "이 앱은 조용한 제거 명령만 남겨 두었어요.", "neutral"));
        if (plan.RunningProcesses.Count > 0)
            body.Children.Add(InfoBar($"{string.Join(", ", plan.RunningProcesses.Take(3))}이(가) 실행 중이에요.", "먼저 앱을 종료하면 제거 프로그램이 깔끔하게 끝나요.", "caution"));
        var ok = Btn("관리자 권한으로 제거", AppListView.ShieldGlyph, accent: true, click: () => _ = Model.StartUninstallAsync());
        var cancel = Btn("취소", click: Model.CloseDialog);
        return DialogFrame(body, ok, cancel, 580);
    }

    private UIElement BrokenConfirm()
    {
        var app = Model.Selected!;
        var body = new StackPanel { Margin = new Thickness(24, 24, 24, 20) };
        body.Children.Add(T($"{AppNames.CleanName(app.Name)}의 남은 흔적을 찾을까요?", "Subtitle").Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 0, 0, 6));
        body.Children.Add(T("고장 난 앱 정리: 제거 프로그램 파일이 없어 앱을 공식 방법으로 지울 수 없어요. Sweeply는 앱을 강제로 지우지 않고, 남은 흔적을 찾아 보여 드려요. 찾기는 아무것도 지우지 않고, 정리는 고른 것만 해요.", "Body")
            .Fg("TextFillColorSecondaryBrush").Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 0, 0, 12));
        body.Children.Add(InfoBar("", "설치 폴더와 앱 목록의 등록(Uninstall 키)도 흔적으로 보여요. 관리자 영역은 처음엔 꺼져 있고, 고르면 정리할 때 확인 창이 한 번 떠요.", "neutral"));
        var ok = Btn("흔적 찾기", accent: true, click: () => _ = Model.StartBrokenCleanupAsync());
        var cancel = Btn("취소", click: Model.CloseDialog);
        return DialogFrame(body, ok, cancel, 560);
    }

    internal static Border DialogFrame(UIElement body, Button ok, Button cancel, double width)
    {
        cancel.IsDefault = true; // Enter · Esc 모두 취소
        cancel.IsCancel = true;
        ok.HorizontalAlignment = HorizontalAlignment.Stretch;
        cancel.HorizontalAlignment = HorizontalAlignment.Stretch;
        var buttons = new Grid { Margin = new Thickness(24, 20, 24, 24) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.Children.Add(ok);
        Grid.SetColumn(cancel, 2);
        buttons.Children.Add(cancel);
        var footer = new Border { Child = buttons, CornerRadius = new CornerRadius(0, 0, 16, 16), BorderThickness = new Thickness(0, 1, 0, 0) }
            .Bg("Sw.Surface2").Also(b => b.SetResourceReference(Border.BorderBrushProperty, "Sw.Line"));
        return new Border
        {
            Width = width, MaxHeight = 860, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1),
            Child = new DockPanel { Children = { footer.Also(f => DockPanel.SetDock(f, Dock.Bottom)), Scroll(body) } },
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 32, ShadowDepth = 8, Opacity = 0.3 },
        }.Bg("Sw.Surface").Also(b => b.SetResourceReference(Border.BorderBrushProperty, "Sw.CardBorder"));
    }

    // ---- ① 진행 ----

    private UIElement Progress()
    {
        var app = Model.Target!;
        var plan = Model.TargetPlan!;
        var page = new StackPanel().PageMargin();
        var r = Model.RunResult;
        page.Children.Add(Header("앱 제거", r is null ? $"{AppNames.CleanName(app.Name)} 제거 중 · 다른 화면으로 가도 계속 기다려요" : $"{AppNames.CleanName(app.Name)} · 제거 프로그램이 끝났어요"));
        page.Children.Add(Stepper(Model, 0));
        if (plan.RequiresAdmin && r is null) return AdminProgress(page, app);
        page.Children.Add(Card(AppBadge(app, $"{app.Publisher} · {KindText(app)}{(app.EstimatedSize is { } s ? " · 약 " + Bytes(s) : "")}"), new Thickness(20, 16, 20, 16)));
        bool store = plan.Kind == UninstallKind.msixPackage;
        if (r is null)
        {
            var elapsed = DateTime.Now - (Model.RunStartedAt ?? DateTime.Now);
            var wait = V(
                T(store ? "Windows가 앱을 제거하고 있어요" : "제거 프로그램이 열려 있어요", "Subtitle", 18),
                T(store ? "끝나면 Sweeply가 앱이 사라졌는지 확인하고, 남은 흔적을 찾기 시작해요."
                        : $"{AppNames.CleanName(app.Name)} 제거 창에서 진행하세요. 그 창이 닫히면 Sweeply가 앱이 사라졌는지 확인하고, 남은 흔적을 찾기 시작해요.", "Body")
                    .Fg("TextFillColorSecondaryBrush").M(0, 4, 0, 0),
                new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 16, 0, 6) },
                Row(null, T($"{(store ? "제거" : "제거 프로그램 실행")} 중 · {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00} 지남", "Secondary"),
                    T(store ? "" : "진행률은 제거 프로그램 창에 보여요", "Secondary"), 0),
                Divider().M(-20, 16, -20, 12),
                T(store ? "제거하는 패키지" : "실행한 명령", "Secondary"),
                Code(plan.DisplayCommand));
            page.Children.Add(Card(wait, new Thickness(20, 18, 20, 18)).M(0, 4, 0, 4));
            if (!store)
            {
                page.Children.Add(InfoBar("제거 프로그램 창이 안 보이나요?", "다른 창 뒤에 있을 수 있어요. ‘창 앞으로’를 누르세요.", "info",
                    Btn("창 앞으로", "", click: () => Model.BringToFront())));
                page.Children.Add(InfoBar("", "제거 프로그램에서 ‘취소’를 누르면 앱은 그대로 두고, 남은 흔적도 찾지 않아요.", "neutral"));
            }
            page.Children.Add(H(Btn("기다리지 않고 그만두기", click: Model.StopWaiting)).M(0, 12, 0, 0));
        }
        else
        {
            var (title, kind) = r.Status switch
            {
                UninstallStatus.RequiresAdministrator => ("관리자 권한이 필요한 제거예요", "caution"),
                UninstallStatus.StoppedWaiting => ("기다리기를 그만뒀어요", "neutral"),
                UninstallStatus.Failed => ("제거하지 못했어요", "critical"),
                _ => ("앱이 아직 설치돼 있어요", "caution"),
            };
            page.Children.Add(InfoBar(title, (r.Message ?? "") + " 제거가 끝났다면 ‘다시 확인’을 누르세요. 남은 흔적은 앱이 사라진 뒤에만 찾아요.", kind).M(0, 4, 0, 4));
            page.Children.Add(Card(V(T("실행한 명령", "Secondary"), Code(plan.DisplayCommand)), new Thickness(20, 14, 20, 14)));
            page.Children.Add(H(Btn("다시 확인", "", accent: true, click: () => _ = Model.CheckAgainAsync()),
                Btn("앱 목록으로", "", click: () => _ = Model.BackToListAsync()).M(8, 0, 0, 0)).M(0, 12, 0, 0));
        }
        return Scroll(page);
    }

    private UIElement AdminProgress(StackPanel page, AppEntry app)
    {
        var started = Model.AdminStarted;
        var elapsed = DateTime.Now - (Model.RunStartedAt ?? DateTime.Now);
        string name = AppNames.CleanName(app.Name);
        var spinner = new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 14, 0, 6) };
        UIElement body;
        if (started is null)
        {
            body = V(T("Windows 확인 창(UAC)을 기다리고 있어요", "Subtitle", 18),
                T(UacGuide.HowToCheck + " 그러면 공식 제거 프로그램이 열려요. ‘아니요’를 누르면 아무것도 바뀌지 않아요.", "Body")
                    .Fg("TextFillColorSecondaryBrush").Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 4, 0, 0),
                spinner);
        }
        else
        {
            body = V(T(started.Quiet ? $"{name}을(를) 제거하고 있어요(창 없이 진행)" : $"{name} 제거 프로그램이 실행 중이에요", "Subtitle", 18),
                T(started.Quiet ? "관리자 도우미가 레지스트리에서 다시 읽은 조용한 제거 명령을 실행했어요. 끝나면 Sweeply가 앱이 사라졌는지 확인하고, 남은 흔적을 찾기 시작해요."
                        : "관리자 도우미가 레지스트리에서 다시 읽은 공식 제거 프로그램을 띄웠어요. 그 창에서 진행하세요. 창이 닫히면 Sweeply가 앱이 사라졌는지 확인하고, 남은 흔적을 찾기 시작해요.", "Body")
                    .Fg("TextFillColorSecondaryBrush").Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 4, 0, 0),
                spinner,
                Row(null, T($"실행 중 · {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00} 지남", "Secondary"), null, 0),
                Code($"{started.Display} · PID {started.Pid} · 관리자").M(0, 10, 0, 0));
        }
        var buttons = H();
        if (started is { Quiet: false }) buttons.Children.Add(Btn("제거 창 앞으로", "\uE8A7", click: () => Model.BringToFront()).M(0, 0, 8, 0));
        buttons.Children.Add(Btn("기다리기 그만", click: Model.StopWaiting));
        buttons.Margin = new Thickness(0, 14, 0, 0);
        ((StackPanel)body).Children.Add(buttons);
        page.Children.Add(Card(body, new Thickness(22, 20, 22, 20)).M(0, 0, 0, 12));
        page.Children.Add(InfoBar("", "제거 프로그램에서 ‘취소’를 누르면 앱은 그대로 두고, 남은 흔적도 찾지 않아요. ‘기다리기 그만’은 제거 프로그램을 끄지 않아요.", "info"));
        return Scroll(page);
    }

    // ---- ④ 완료 ----

    private UIElement Done()
    {
        var app = Model.Target!;
        var outcomes = Model.Outcomes.ToList();
        var done = outcomes.Where(o => o.Done).ToList();
        var failed = outcomes.Where(o => !o.Done).ToList();
        long trashed = done.Where(o => o.Kind != LeftoverKind.registryKey).Sum(o => o.Bytes);
        int moved = done.Count(o => o.Kind != LeftoverKind.registryKey);
        int keys = done.Count(o => o.Kind == LeftoverKind.registryKey);

        var page = new StackPanel().PageMargin();
        page.Children.Add(Header("앱 제거", "정리를 마쳤어요", Btn("앱 목록으로", "", click: () => _ = Model.BackToListAsync())));
        page.Children.Add(Stepper(Model, 3));
        var big = Row(Glyph("", 40, "SystemFillColorSuccessBrush").M(4, 0, 4, 0), V(
            T($"{AppNames.CleanName(app.Name)}과(와) 남은 흔적을 정리했어요", "Subtitle"),
            T($"휴지통으로 {Bytes(trashed)}({moved}개) 옮김 · 레지스트리 키 {keys}개 삭제(.reg 백업){(failed.Count > 0 ? $" · 건너뜀 {failed.Count}개" : "")}", "Body")
                .Fg("TextFillColorSecondaryBrush").M(0, 4, 0, 0)), null);
        page.Children.Add(Card(big, new Thickness(20, 18, 20, 18)));

        page.Children.Add(T("되돌리는 방법", "SectionHeader"));
        page.Children.Add(Card(Row(Glyph("", 20).M(4, 0, 0, 0), V(
            T("파일 · 바로가기 → 휴지통에서 복원", "BodyStrong"),
            T($"휴지통을 열어 항목을 고르고 ‘선택한 항목 복원’을 누르면 원래 자리로 돌아가요. 공간은 휴지통을 비워야 생겨요(지금 비우면 {Bytes(trashed)}).", "Secondary")
                .Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 2, 0, 0)),
            Btn("휴지통 열기", "", click: Model.OpenRecycleBin))));
        if (Model.AdminNotice is { } adminNotice)
            page.Children.Add(InfoBar("관리자 영역은 그대로예요.", adminNotice, "caution").M(0, 0, 0, 8));
        if (Model.AdminBackupPath is { } adminBackup && adminBackup != Model.UserReport?.BackupPath)
            page.Children.Add(Card(Row(Glyph("\uE81C", 20).M(4, 0, 0, 0), V(
                T("관리자 영역 레지스트리 → .reg 백업 파일 실행", "BodyStrong"),
                T("관리자 도우미가 지우기 전에 백업했어요. 되돌리려면 관리자 권한으로 이 파일을 실행하세요.", "Secondary").Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 2, 0, 0),
                Code(adminBackup).Also(c => c.HorizontalAlignment = HorizontalAlignment.Left).M(0, 8, 0, 0)),
                Btn("백업 폴더 열기", click: () => Model.OpenFolder(System.IO.Path.GetDirectoryName(adminBackup)!)))));
        if (Model.UserReport?.BackupPath is { } backup)
        {
            page.Children.Add(Card(Row(Glyph("", 20).M(4, 0, 0, 0), V(
                T("레지스트리 → .reg 백업 파일 실행", "BodyStrong"),
                T("백업 파일을 두 번 누르고 ‘예’를 고르면 지운 키가 그대로 돌아와요.", "Secondary")
                    .Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 2, 0, 0),
                Code(backup).Also(c => c.HorizontalAlignment = HorizontalAlignment.Left).M(0, 8, 0, 0)),
                Btn("백업 폴더 열기", "", click: () => Model.OpenFolder(System.IO.Path.GetDirectoryName(backup)!)))));
        }

        var untouched = Model.Untouched.ToList();
        if (failed.Count > 0 || untouched.Count > 0) page.Children.Add(T("남은 것", "SectionHeader"));
        foreach (var g in failed.GroupBy(f => f.Reason ?? "건너뜀").Take(4))
            page.Children.Add(InfoBar($"{g.Key} {g.Count()}개:", string.Join(" · ", g.Take(2).Select(x => x.Display)) + (g.Count() > 2 ? " …" : ""), "neutral"));
        if (untouched.Count > 0)
        {
            int similar = untouched.Count(i => i.Confidence == LeftoverConfidence.nameOnly);
            int shared = untouched.Count(i => i.Confidence == LeftoverConfidence.shared);
            var parts = new List<string>();
            if (similar > 0) parts.Add($"이름만 비슷한 {similar}곳");
            if (shared > 0) parts.Add($"다른 앱과 함께 쓰는 {shared}곳");
            var rest = untouched.Where(i => i.Confidence == LeftoverConfidence.exact).Take(2).Select(i => i.Display);
            page.Children.Add(InfoBar($"고르지 않은 {untouched.Count}곳은 그대로예요:", string.Join(" · ", parts.Concat(rest)), "neutral"));
        }
        if (Model.UserReport?.PermanentlyDeleted.Count > 0)
            page.Children.Add(InfoBar("휴지통에 들어가지 않고 영구 삭제된 항목:", string.Join(" · ", Model.UserReport.PermanentlyDeleted), "critical"));
        return Scroll(page);
    }
}
