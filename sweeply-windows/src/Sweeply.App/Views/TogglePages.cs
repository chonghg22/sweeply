using System.Windows;
using System.Windows.Controls;
using Sweeply.App.ViewModels;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Views;

/// <summary>
/// 시작 프로그램(초안 A-startup · B-startup). 머리 + 요약 카드 셋 + (A: 고르기 칩과 목록 카드 / B: 표).
/// 초안의 '시작 영향'은 관리자 전용 부팅 기록으로 재는 값이라 넣지 않고, 그 자리에 등록된 곳(내 계정 · 모든 사용자)을 보인다.
/// 켬/끔은 뷰모델 → 엔진(StartupApproved 값만)으로만 하고, 모든 사용자 · 한 번만 실행 항목은 스위치를 막고 이유를 보인다.
/// </summary>
public sealed class StartupPage : PcPage
{
    private readonly StartupViewModel _vm;

    public StartupPage(StartupViewModel vm) : base(vm)
    {
        _vm = vm;
    }

    protected override void Build(StackPanel page)
    {
        var undo = Btn("원래대로 되돌리기", "", enabled: _vm.CanUndo).Named("원래대로 되돌리기").Tip(_vm.UndoHint);
        ToolTipService.SetShowOnDisabled(undo, true);
        undo.Click += async (_, _) => await _vm.UndoLatestAsync();
        page.Children.Add(Header("시작 프로그램",
            Dark ? "PC를 켤 때 같이 실행되는 앱이에요. 끄면 다음 부팅부터 적용돼요." : "PC를 켤 때 같이 실행되는 앱이에요. 꺼도 앱은 그대로 쓸 수 있어요.",
            Rescan(_vm.LoadAsync, !_vm.Busy && _vm.State != PageState.Scanning), undo));

        switch (_vm.State)
        {
            case PageState.Idle or PageState.Scanning:
                page.Children.Add(Common.Progress("시작 프로그램을 읽고 있어요…", "레지스트리 Run 키와 시작 폴더를 읽기만 해요.", null));
                return;
            case PageState.Failed:
                page.Children.Add(Common.Failed(_vm.Error));
                return;
        }

        if (_vm.Notice is { } n) page.Children.Add(NoticeBar(n, _vm.UndoAsync, _vm.DismissNotice, _vm.Busy));

        page.Children.Add(Columns(
        [
            Stat("", "Sw.Ok", Dark ? "켜진 앱" : "PC를 켤 때 같이 켜져요", Dark ? $"{_vm.Total}개 중 {_vm.OnCount}개" : $"{_vm.OnCount}개", "",
                _vm.Total == 0 ? 0 : (double)_vm.OnCount / _vm.Total, _vm.OnCount.ToString()),
            Stat("", "Sw.Warn", Dark ? "관리자가 필요한 앱" : "관리자 필요 · 보여 주기만 해요", $"{_vm.LockedCount}개", Dark ? "보여 주기만 해요" : "",
                _vm.Total == 0 ? 0 : (double)_vm.LockedCount / _vm.Total, _vm.LockedCount.ToString()),
            Stat("", "Sw.Muted", Dark ? "꺼 둔 앱" : "꺼 뒀어요 · 언제든 되돌려요", $"{_vm.OffCount}개", Dark ? "언제든 되돌려요" : ""),
        ]).M(0, 0, 0, 18));

        if (_vm.Total == 0)
        {
            page.Children.Add(Common.Empty("시작 프로그램이 없어요", "PC를 켤 때 같이 실행되는 앱이 없어요."));
            return;
        }

        if (Dark) TableB(page);
        else ListA(page);

        page.Children.Add(InfoBar("", "켜고 끄는 것은 작업 관리자와 같은 방법(StartupApproved 값)이라 앱 · 등록 항목은 지우지 않아요. "
            + "시작 영향(높음 · 중간 · 낮음)은 관리자 전용 부팅 기록으로 재는 값이라 보여 드리지 않아요.", "neutral").M(0, 14, 0, 0));
        if (_vm.Result?.Unreadable is { Count: > 0 } bad)
            page.Children.Add(InfoBar("읽지 못한 곳:", string.Join(" · ", bad), "caution"));
    }

    private void ListA(StackPanel page)
    {
        var chips = new WrapPanel();
        foreach (var (f, label) in new[] { (StartupFilter.All, "전체"), (StartupFilter.On, "켜짐"), (StartupFilter.Off, "꺼짐"), (StartupFilter.Locked, "관리자 필요") })
            chips.Children.Add(Chip($"{label} {_vm.Count(f)}", _vm.Filter == f, () => _vm.Filter = f).M(0, 0, 8, 0));
        var bar = Row(null, chips, T("바꿀 수 있는 것 먼저 · 이름 순", "Secondary", 12.5), 0);
        bar.Margin = new Thickness(0, 0, 0, 12);
        page.Children.Add(bar);
        if (_vm.Shown.Count == 0)
        {
            page.Children.Add(Common.Empty("해당하는 앱이 없어요", "다른 칩을 눌러 보세요.", ""));
            return;
        }
        page.Children.Add(ListBox(Lines(_vm.Shown.Select(e =>
        {
            var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            name.Inlines.Add(new System.Windows.Documents.Run(e.Name) { FontWeight = FontWeights.Bold, FontSize = 14 }.Also(r => r.SetResourceReference(TextBlock.ForegroundProperty, "Sw.Ink")));
            name.Inlines.Add(new System.Windows.Documents.Run("   " + e.Publisher) { FontSize = 12 }.Also(r => r.SetResourceReference(TextBlock.ForegroundProperty, "Sw.Muted")));
            name.ToolTip = e.Item.Command;
            var mid = H(name);
            if (e.Missing) mid.Children.Add(Tag("실행 파일 없음", "caution"));
            var row = Row(Avatar(e.Name, e.Initial), mid, SwitchCell(e, _vm.Busy, on => _vm.SetEnabledAsync(e, on)), 14);
            row.Margin = new Thickness(18, 9, 18, 9);
            row.MinHeight = 32;
            return (FrameworkElement)row;
        }))));
    }

    private void TableB(StackPanel page)
    {
        var head = Cells(T("앱", "Secondary"), T("게시자", "Secondary"), T("등록된 곳", "Secondary"), T("상태", "Secondary").Also(t => t.HorizontalAlignment = HorizontalAlignment.Right));
        head.MinHeight = 38;
        var rows = new List<FrameworkElement> { head };
        foreach (var e in _vm.Shown)
        {
            double dim = e.IsOn ? 1 : 0.55;
            var name = Row(Avatar(e.Name, e.Initial, 26), T(e.Name, "BodyStrong", 13.5).VCenter().Tip(e.Item.Command), null, 12);
            name.Opacity = dim;
            var pub = T(e.Publisher, "Secondary", 12.5).VCenter().Also(t => t.Opacity = dim);
            var where = H(T(e.Where, "Secondary", 12.5).VCenter());
            if (e.Missing) where.Children.Add(Tag("실행 파일 없음", "caution"));
            where.Opacity = dim;
            var r = Cells(name, pub, where, SwitchCell(e, _vm.Busy, on => _vm.SetEnabledAsync(e, on)));
            r.MinHeight = 50;
            rows.Add(r);
        }
        page.Children.Add(ListBox(Lines(rows)));
    }

    private static Grid Cells(FrameworkElement app, FrameworkElement publisher, FrameworkElement where, FrameworkElement state)
    {
        var g = new Grid { Margin = new Thickness(18, 0, 18, 0) };
        foreach (var w in new[] { 2.2, 1.4, 1.3 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 120 });
        var cells = new[] { app, publisher, where, state };
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i].VerticalAlignment = VerticalAlignment.Center;
            if (i < 3) cells[i].Margin = new Thickness(0, 0, 12, 0);
            if (i == 3) cells[i].HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(cells[i], i);
            g.Children.Add(cells[i]);
        }
        return g;
    }
}

/// <summary>
/// 예약 작업. 앱이 만든 작업을 먼저 보이고 Windows 시스템 작업은 칩으로 따로 본다.
/// 사용 / 사용 안 함만 바꾸고(지우지 않음), 시스템 · 다른 사용자 · 관리자 작업은 스위치를 막고 이유를 보인다.
/// </summary>
public sealed class TasksPage : PcPage
{
    private const int MaxRows = 300;
    private readonly ScheduledTasksViewModel _vm;

    public TasksPage(ScheduledTasksViewModel vm) : base(vm)
    {
        _vm = vm;
    }

    protected override void Build(StackPanel page)
    {
        var undo = Btn("원래대로 되돌리기", "", enabled: _vm.CanUndo).Named("원래대로 되돌리기").Tip(_vm.UndoHint);
        ToolTipService.SetShowOnDisabled(undo, true);
        undo.Click += async (_, _) => await _vm.UndoLatestAsync();
        page.Children.Add(Header("예약 작업", "정해진 때에 저절로 실행되는 작업이에요. 끄면 지우지 않고 멈춰만 둬요.",
            Rescan(_vm.LoadAsync, !_vm.Busy && _vm.State != PageState.Scanning), undo));

        switch (_vm.State)
        {
            case PageState.Idle or PageState.Scanning:
                page.Children.Add(Common.Progress("예약 작업을 읽고 있어요…", "작업 스케줄러 목록을 읽기만 해요(숨은 작업 포함).", null));
                return;
            case PageState.Failed:
                page.Children.Add(Common.Failed(_vm.Error));
                return;
        }

        if (_vm.Notice is { } n) page.Children.Add(NoticeBar(n, _vm.UndoAsync, _vm.DismissNotice, _vm.Busy));

        page.Children.Add(Columns(
        [
            Stat("", "Sw.Info", "앱이 만든 작업", $"{_vm.AppCount}개", $"켜진 것 {_vm.AppOnCount}개",
                _vm.AppCount == 0 ? 0 : (double)_vm.AppOnCount / _vm.AppCount, _vm.AppCount.ToString()),
            Stat("", "Sw.Ok", "내 계정 작업", $"{_vm.ToggleableCount}개", "켜고 끌 수 있어요",
                _vm.AppCount == 0 ? 0 : (double)_vm.ToggleableCount / Math.Max(1, _vm.AppCount), _vm.ToggleableCount.ToString()),
            Stat("", "Sw.Muted", "Windows 시스템 작업", $"{_vm.SystemCount}개", "끄지 않아요"),
        ]).M(0, 0, 0, 18));

        var chips = new WrapPanel();
        foreach (var (f, label) in new[] { (TaskFilter.Apps, "앱 작업"), (TaskFilter.On, "켜짐"), (TaskFilter.Off, "꺼짐"), (TaskFilter.Windows, "Windows 시스템") })
            chips.Children.Add(Chip($"{label} {_vm.Count(f)}", _vm.Filter == f, () => _vm.Filter = f).M(0, 0, 8, 0));
        var bar = Row(null, chips, T(_vm.HiddenAppCount > 0 ? $"숨은 작업 {_vm.HiddenAppCount}개 포함" : "숨은 작업 포함", "Secondary", 12.5), 0);
        bar.Margin = new Thickness(0, 0, 0, 12);
        page.Children.Add(bar);

        var shown = _vm.Shown;
        if (shown.Count == 0)
        {
            page.Children.Add(Common.Empty("해당하는 작업이 없어요", _vm.Filter == TaskFilter.Apps ? "앱이 만든 예약 작업이 없어요." : "다른 칩을 눌러 보세요.", ""));
        }
        else
        {
            page.Children.Add(ListBox(Lines(shown.Take(MaxRows).Select(e =>
            {
                var title = H(T(e.Name, "BodyStrong", 14).Also(t => t.FontWeight = FontWeights.Bold).VCenter());
                if (e.Task.Hidden) title.Children.Add(Tag("숨김", "neutral"));
                var who = string.Join(" · ", new[] { e.Publisher, e.ProgramName, e.FolderText }.Where(x => !string.IsNullOrEmpty(x)));
                var when = string.Join(" · ", new[] { e.WhenText, e.LastRunText, e.NextRunText }.Where(x => x is not null));
                var text = V(title, T(who, "Secondary", 12).M(0, 2, 0, 0).Tip(e.Task.Executable), T(when, "Secondary", 12).Fg("Sw.Faint").M(0, 1, 0, 0));
                text.Opacity = e.IsOn ? 1 : 0.7;
                var row = Row(GlyphBox(e.Task.IsSystem ? "" : "", e.IsOn ? "Sw.Info" : "Sw.Muted"), text, SwitchCell(e, _vm.Busy, on => _vm.SetEnabledAsync(e, on)), 14);
                row.Margin = new Thickness(18, 11, 18, 11);
                return (FrameworkElement)row;
            }))));
            if (shown.Count > MaxRows) page.Children.Add(T($"외 {shown.Count - MaxRows:N0}개", "Secondary").M(4, 8, 0, 0));
        }
        page.Children.Add(InfoBar("", "끄기는 작업을 지우지 않고 '사용 안 함'으로만 바꿔요. Windows 시스템 작업과 다른 사용자 · 관리자 권한으로 도는 작업은 보여 주기만 해요.", "neutral").M(0, 14, 0, 0));
        if (_vm.Result?.Unreadable is { Count: > 0 } bad)
            page.Children.Add(InfoBar("읽지 못한 폴더:", $"{bad.Count}곳(권한 없음)", "neutral"));
    }
}
