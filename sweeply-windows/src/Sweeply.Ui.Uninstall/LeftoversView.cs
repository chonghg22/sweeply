using System.Windows;
using System.Windows.Controls;
using Sweeply.Core;
using static Sweeply.Ui.Uninstall.Ui;

namespace Sweeply.Ui.Uninstall;

internal static class LeftoverText
{
    public static string KindGlyph(LeftoverKind k) => k switch
    {
        LeftoverKind.folder => "",
        LeftoverKind.file => "",
        LeftoverKind.shortcut => "",
        _ => "",
    };

}

/// <summary>② 남은 흔적 목록: 이 사용자 영역(확신도별) + 관리자 영역(처음엔 꺼 둠, 고르면 정리할 때 UAC 1번).</summary>
internal sealed class LeftoversView : UserControl
{
    public LeftoversView(UninstallViewModel vm)
    {
        var scan = vm.Scan!;
        var app = vm.Target!;
        var page = new DockPanel().PageMargin();
        var top = V(Header("앱 제거", $"남은 흔적 찾기 끝 · {Math.Max(1, (int)Math.Round(scan.Elapsed.TotalSeconds))}초 걸렸어요 · 찾기는 아무것도 지우지 않아요",
            Btn("다시 찾기", "\uE72C", click: () => _ = vm.ScanAsync())), AppsUninstallPage.Stepper(vm, 1));
        DockPanel.SetDock(top, Dock.Top);
        page.Children.Add(top);

        var sel = vm.SelectedItems.ToList();
        int files = sel.Count(t => !t.IsRegistry);
        int regs = sel.Count(t => t.IsRegistry);
        bool admin = vm.SelectedAdminItems.Any();
        var summary = V(T($"{sel.Count}개 · {Bytes(vm.SelectedBytes)} 정리", "BodyStrong"),
            T($"파일 {files}개 → 휴지통 · 레지스트리 키 {regs}개 → .reg 백업 후 삭제", "Secondary"));
        var go = admin
            ? Btn("정리하기 (관리자 확인 1번)", AppListView.ShieldGlyph, accent: true, enabled: sel.Count > 0, click: vm.AskClean)
            : Btn("정리하기…", accent: true, enabled: sel.Count > 0, click: vm.AskClean);
        var bottom = Card(Row(null, summary, H(Btn("건너뛰기", click: () => _ = vm.BackToListAsync()).M(0, 0, 8, 0), go), 0), new Thickness(16, 10, 12, 10)).M(0, 12, 0, 0);
        var foot = V(bottom);
        if (scan.Items.Any(i => i.RequiresAdmin))
            foot.Children.Add(T("관리자 영역은 고른 항목의 번호(ID)와 화면에 보인 판정만 도우미에게 넘겨요. 도우미가 그 자리에서 다시 찾은 결과와 맞는 것만 정리하고, 경로를 넘겨받지 않아요.", "Secondary", 12)
                .Also(t => t.TextWrapping = TextWrapping.Wrap).M(2, 8, 0, 0));
        DockPanel.SetDock(foot, Dock.Bottom);
        page.Children.Add(foot);

        var list = new StackPanel();
        string name = AppNames.CleanName(app.Name);
        list.Children.Add(Card(Row(Glyph(vm.Broken ? "\uE90F" : "\uE73E", 20, vm.Broken ? "Sw.Warn" : "SystemFillColorSuccessBrush").M(4, 0, 0, 0),
            V(T(vm.Broken ? $"{name} · 고장 난 앱 정리" : $"{name}을(를) 제거했어요", "BodyStrong"),
              T(vm.Broken ? "제거 프로그램 파일이 없어 설치 폴더까지 흔적으로 찾았어요. 고른 것만 정리해요(강제 삭제 없음)."
                  : vm.IsAdminRun ? "관리자 권한으로 공식 제거 프로그램을 실행했고, 앱 목록에서 사라졌어요. 이름 · 게시자 · 설치 경로 · 제품 코드로 남은 흔적을 찾았어요."
                  : "제거 프로그램이 끝났고 앱 목록에서 사라졌어요. 이름 · 게시자 · 설치 경로 · 제품 코드로 남은 흔적을 찾았어요.", "Secondary")
                .Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 2, 0, 0)), null)));

        if (scan.RegisteredServices.Count > 0)
            list.Children.Add(InfoBar($"서비스 · 드라이버가 아직 등록돼 있어요({string.Join(", ", scan.RegisteredServices.Take(3))}).",
                "폴더를 지우면 부팅 · 실행 오류가 날 수 있어 폴더 항목은 고를 수 없어요. 앱을 다시 설치해 공식 제거 프로그램으로 지우거나, 서비스를 먼저 정리하세요.", "caution").M(0, 12, 0, 0));
        if (!vm.AdminAvailable)
            list.Children.Add(InfoBar("관리자 도우미가 없어요.", "이 설치에는 관리자 도우미가 없어 이 사용자 계정의 흔적만 정리해요.", "neutral").M(0, 12, 0, 0));

        if (scan.Items.Count == 0)
            list.Children.Add(InfoBar("남은 흔적이 없어요.", "제거 프로그램이 깔끔하게 지웠어요. ‘건너뛰기’를 누르면 앱 목록으로 돌아가요.", "success").M(0, 12, 0, 0));

        // 경고가 있는 것뿐이면(앱이 아직 실행될 수 있음 등) 아무것도 기본으로 고르지 않았다
        var exact = scan.Items.Where(i => !i.RequiresAdmin && i.Confidence == LeftoverConfidence.exact).ToList();
        bool anyDefault = exact.Any(i => scan.DefaultSelection.Contains(i.Id));
        Group(vm, list, "이 사용자 · 정확히 일치", anyDefault ? "기본으로 골랐어요 · 이 앱만 쓰는 곳 · 바로 정리해요"
            : "기본으로 고르지 않았어요 · 항목의 경고를 보고 직접 고르세요", exact, anyDefault ? "exact" : "warned");
        var adminItems = scan.Items.Where(i => i.RequiresAdmin).ToList();
        if (adminItems.Count > 0)
        {
            int picked = adminItems.Count(i => vm.Selection.Contains(i.Id) && vm.CanSelect(i));
            Group(vm, list, "관리자 영역", $"처음엔 꺼져 있어요 · {adminItems.Count}개 중 {picked}개 골랐어요 · {Bytes(LeftoverSizes.Total(vm.SelectedAdminItems))}",
                adminItems, "admin");
        }
        Group(vm, list, "이름만 비슷", "기본으로 고르지 않았어요 · 다른 앱의 것일 수 있어 직접 확인하세요",
            scan.Items.Where(i => !i.RequiresAdmin && i.Confidence == LeftoverConfidence.nameOnly), "similar");
        Group(vm, list, "다른 앱과 함께 쓰는 곳", "기본으로 고르지 않았어요 · 지우면 같은 게시자의 다른 앱이 망가질 수 있어요",
            scan.Items.Where(i => !i.RequiresAdmin && i.Confidence == LeftoverConfidence.shared), "shared");
        if (scan.Skipped.Count > 0)
        {
            list.Children.Add(V(H(T("건너뜀", "BodyStrong"), T($"  {scan.Skipped.Count}개", "Secondary").VCenter()),
                T("안전 규칙상 들어가지 않은 곳(정션 · 동기화 폴더 · 다른 앱 것 등)", "Secondary").M(0, 2, 0, 0)).M(2, 18, 0, 8));
            var card = new StackPanel();
            for (int i = 0; i < scan.Skipped.Count; i++)
            {
                var s = scan.Skipped[i];
                var row = Row(Glyph("\uE8D8", 14, "TextFillColorSecondaryBrush").Also(g => g.Width = 20),
                    V(T(s.Display, "Body").Also(x => { x.TextWrapping = TextWrapping.NoWrap; x.TextTrimming = TextTrimming.CharacterEllipsis; }),
                      T(s.Reason, "Secondary")).VCenter(), null, 12);
                row.Margin = new Thickness(16, 8, 16, 8);
                row.Opacity = 0.85;
                card.Children.Add(row);
                if (i < scan.Skipped.Count - 1) card.Children.Add(Divider());
            }
            list.Children.Add(Card(card, new Thickness(0, 4, 0, 4)));
        }
        page.Children.Add(Scroll(list));
        Content = page;
    }

    private static void Group(UninstallViewModel vm, StackPanel list, string title, string sub, IEnumerable<LeftoverItem> source, string kind)
    {
        var items = source.ToList();
        if (items.Count == 0) return;
        var head = H(T(title, "BodyStrong"), T($"  {items.Count}개", "Secondary").VCenter());
        if (kind == "exact") head.Children.Add(Tag("기본 선택", "success").M(8, 0, 0, 0));
        if (kind == "shared") head.Children.Add(Tag("주의").M(8, 0, 0, 0));
        UIElement header = V(head, T(sub, "Secondary").Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 2, 0, 0));
        if (kind == "admin")
        {
            // 확실한 항목만 한꺼번에 켠다. 함께 쓰는 곳 · 이름만 비슷한 곳은 하나씩 직접 고른다
            var group = items.Where(vm.InAdminGroup).ToList();
            int on = items.Count(i => vm.CanSelect(i) && vm.Selection.Contains(i.Id));
            bool allOn = group.Count > 0 && group.All(i => vm.Selection.Contains(i.Id));
            var all = new CheckBox
            {
                IsThreeState = true, IsChecked = on == 0 ? false : allOn ? true : null, IsEnabled = group.Count > 0 || on > 0,
                VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, Padding = new Thickness(0),
            };
            // 화면 읽기 프로그램의 Toggle은 Click 없이 IsChecked만 바꾼다. 상태가 바뀌는 모든 길에서 고른 목록을 맞춘다.
            RoutedEventHandler toggled = (_, _) => vm.ToggleAdminGroup(group.Count > 0 && !allOn);
            all.Checked += toggled;
            all.Unchecked += toggled;
            all.Indeterminate += toggled;
            System.Windows.Automation.AutomationProperties.SetName(all, "관리자 영역 모두 고르기");
            header = Row(all, header, vm.AdminAvailable ? ShieldTag("정리할 때 확인 창이 한 번 더 떠요") : Tag("관리자 도우미 없음", "neutral"), 12);
        }
        list.Children.Add(((FrameworkElement)header).M(2, 18, 0, 8));

        var card = new StackPanel();
        for (int i = 0; i < items.Count; i++)
        {
            var t = items[i];
            bool can = vm.CanSelect(t);
            bool on = can && vm.Selection.Contains(t.Id);
            var check = new CheckBox { IsChecked = on, IsEnabled = can, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, Padding = new Thickness(0) };
            check.Checked += (_, _) => vm.Toggle(t.Id, true);
            check.Unchecked += (_, _) => vm.Toggle(t.Id, false);
            System.Windows.Automation.AutomationProperties.SetName(check, t.Display);
            var name = H(Glyph(LeftoverText.KindGlyph(t.Kind), 14, "TextFillColorSecondaryBrush").M(0, 0, 8, 0),
                T(t.Display, "Body").Also(x => { x.TextWrapping = TextWrapping.NoWrap; x.TextTrimming = TextTrimming.CharacterEllipsis; x.MaxWidth = 560; }));
            if (t.IsRegistry) name.Children.Add(Tag("레지스트리", "neutral").M(6, 0, 0, 0));
            if (t.RequiresAdmin) name.Children.Add(ShieldTag("관리자 필요").M(6, 0, 0, 0));
            var detail = H(T(t.Reason, "Secondary"));
            if (t.Warning is not null)
                detail.Children.Add(H(Glyph("\uE7BA", 12, "SystemFillColorCautionBrush").M(10, 0, 4, 0), T(t.Warning, "Secondary").Fg("SystemFillColorCautionBrush")));
            var lines = V(name, detail.M(22, 1, 0, 0));
            if (t.Blocked is not null)
                lines.Children.Add(H(Glyph("\uE72E", 12, "Sw.Bad").M(22, 2, 4, 0), T(t.Blocked, "Secondary").Fg("Sw.Bad").Also(x => x.TextWrapping = TextWrapping.Wrap)));
            var right = T(t.IsRegistry ? "—" : Bytes(t.Size), "SizeText", 13).Fg(on ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            var row = Row(check, lines.VCenter(), right, 12);
            row.Margin = new Thickness(16, 8, 16, 8);
            if (!can) row.Opacity = 0.7;
            card.Children.Add(row);
            if (i < items.Count - 1) card.Children.Add(Divider());
        }
        list.Children.Add(Card(card, new Thickness(0, 4, 0, 4)));
    }
}

/// <summary>③ 정리 전 확인. 이름이 비슷하거나 함께 쓰는 곳을 골랐으면 경고한다.</summary>
internal sealed class LeftoversConfirmDialog : UserControl
{
    public LeftoversConfirmDialog(UninstallViewModel vm)
    {
        var app = vm.Target!;
        var pending = vm.Pending!; // 창을 띄울 때 고정한 목록 — 확인하면 정확히 이것만 정리한다
        var sel = pending.Items;
        var folders = sel.Where(t => t.Kind is LeftoverKind.folder or LeftoverKind.file).ToList();
        var links = sel.Where(t => t.Kind == LeftoverKind.shortcut).ToList();
        var regs = sel.Where(t => t.IsRegistry).ToList();
        // 고른 폴더 안의 항목은 폴더와 함께 옮겨지므로 용량은 한 번만 센다(개수는 고른 항목 그대로)
        var sized = LeftoverSizes.Outermost(sel);
        var risky = sel.Where(t => t.Confidence != LeftoverConfidence.exact || t.Warning is not null).ToList();

        var body = new StackPanel { Margin = new Thickness(24, 24, 24, 20) };
        body.Children.Add(T($"{AppNames.CleanName(app.Name)}의 남은 흔적 {sel.Count}개를 정리할까요?", "Subtitle").Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 0, 0, 6));
        body.Children.Add(T("모두 되돌릴 수 있게 정리해요. 고르지 않은 곳(이름만 비슷 · 함께 쓰는 곳 등)은 그대로 둬요.", "Body").Fg("TextFillColorSecondaryBrush").M(0, 0, 0, 14));

        var table = new StackPanel();
        void Line(StackPanel into, string glyph, string what, string count, Border where, string size, IEnumerable<LeftoverItem> items)
        {
            where.Margin = new Thickness(0, 0, 16, 0);
            var s = T(size, "SizeText"); s.MinWidth = 72;
            var label = T(what, "BodyStrong");
            var r = Row(null, H(Glyph(glyph, 16).M(0, 0, 12, 0), label, T("  " + count, "Secondary").VCenter()), H(where, s), 0);
            r.Margin = new Thickness(14, 9, 14, 9);
            // 모양은 그대로 두고, 줄에 마우스를 올리거나 화면 읽기 프로그램으로 들으면 정리할 항목을 모두 볼 수 있다
            string names = string.Join("\n", items.Select(i => i.Display));
            r.Background = System.Windows.Media.Brushes.Transparent;
            r.ToolTip = names;
            System.Windows.Automation.AutomationProperties.SetHelpText(label, names);
            into.Children.Add(r);
            into.Children.Add(Divider());
        }
        if (folders.Count > 0) Line(table, "", "폴더 · 파일", $"{folders.Count}개", Tag("휴지통으로", "neutral"), Bytes(sized.Where(t => t.Kind != LeftoverKind.shortcut).Sum(t => t.Size)), folders);
        if (links.Count > 0) Line(table, "", "바로가기", $"{links.Count}개", Tag("휴지통으로", "neutral"), Bytes(sized.Where(t => t.Kind == LeftoverKind.shortcut).Sum(t => t.Size)), links);
        if (regs.Count > 0) Line(table, "", "레지스트리 키", $"{regs.Count}개", Tag(".reg 백업 후 삭제", "neutral"), "—", regs);
        var total = Row(null, T("모두 합쳐", "BodyStrong"), T(Bytes(pending.Bytes), "SizeText", 16), 0);
        total.Margin = new Thickness(14, 10, 14, 10);
        table.Children.Add(total);
        body.Children.Add(new Border { Child = table, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), ClipToBounds = true }
            .Bg("CardBackgroundFillColorDefaultBrush").Also(b => b.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush")).M(0, 0, 0, 12));

        if (risky.Count > 0)
            body.Children.Add(InfoBar($"확실하지 않은 곳 {risky.Count}개를 골랐어요.",
                string.Join(" · ", risky.Take(3).Select(r => r.Display)) + (risky.Count > 3 ? " …" : "") + " — 이름만 비슷하거나 다른 앱과 함께 쓰는 곳이라 다른 앱의 것일 수 있어요.", "caution"));

        if (regs.Count > 0)
        {
            body.Children.Add(T("레지스트리 백업 위치", "Secondary"));
            body.Children.Add(Code(BackupHint(vm, app)).M(0, 4, 0, 12));
        }
        var admins = pending.AdminItems.ToList();
        if (admins.Count > 0)
            body.Children.Add(InfoBar($"관리자 영역 {admins.Count}개는 관리자 도우미가 정리해요.",
                "‘정리하기’를 누르면 Windows 확인 창(UAC)이 한 번 떠요. " + UacGuide.HowToCheck + " 도우미에게는 항목 번호(ID)와 화면에 보인 판정만 넘기고, 도우미가 그 자리에서 다시 찾아 맞는 것만 정리해요. ‘아니요’를 누르면 관리자 항목은 그대로 둬요.", "caution"));
        body.Children.Add(InfoBar("", "파일 · 바로가기는 휴지통으로 옮겨요. 휴지통에 넣을 수 없는 파일(너무 큼 · 휴지통 꺼짐 등)은 지우지 않고 건너뛰어요. 레지스트리 키는 .reg로 백업한 뒤 지우고, 백업에 실패하면 그 키는 지우지 않아요.", "neutral"));
        var ok = admins.Count > 0
            ? Btn("정리하기 (관리자 확인 1번)", AppListView.ShieldGlyph, accent: true, click: () => _ = vm.ConfirmCleanAsync())
            : Btn("정리하기", accent: true, click: () => _ = vm.ConfirmCleanAsync());
        var cancel = Btn("취소", click: vm.CloseDialog);
        Content = AppsUninstallPage.DialogFrame(body, ok, cancel, 640);
    }

    private static string BackupHint(UninstallViewModel vm, AppEntry app)
    {
        string name = new(app.Name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
        return $@"%LOCALAPPDATA%\Sweeply\백업\레지스트리\{DateTime.Now:yyyy-MM-dd HH-mm-ss} {name}.reg";
    }
}
