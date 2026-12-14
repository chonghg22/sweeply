using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Sweeply.App.ViewModels;
using Sweeply.Core.PcCare;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Views;

/// <summary>읽기 전용 화면의 상태 머리(읽는 중 · 실패). 결과가 있으면 false를 돌려 본문을 그리게 한다.</summary>
internal static class ReportState
{
    public static bool Handled<T>(StackPanel page, ReportViewModel<T> vm, string reading, string what) where T : class
    {
        switch (vm.State)
        {
            case PageState.Idle or PageState.Scanning:
                page.Children.Add(Common.Progress(reading, what, null));
                return true;
            case PageState.Failed:
                page.Children.Add(Common.Failed(vm.Error));
                return true;
        }
        return vm.Report is null;
    }

    public static string KindBrush(string kind) => kind switch { "ok" => "Sw.Ok", "warn" => "Sw.Warn", "bad" => "Sw.Bad", "info" => "Sw.Info", _ => "Sw.Muted" };
    public static string TagKind(string kind) => kind switch { "ok" => "success", "warn" => "caution", "bad" => "critical", _ => "neutral" };
}

/// <summary>PC 상태: 디스크 건강 · 전원 켜진 시간(관리자가 아니면 '알 수 없음'과 이유) · 켜 둔 시간. 읽기만.</summary>
public sealed class HealthPage : PcPage
{
    private readonly PcHealthViewModel _vm;

    public HealthPage(PcHealthViewModel vm) : base(vm) { _vm = vm; }

    protected override void Build(StackPanel page)
    {
        page.Children.Add(Header("PC 상태", "디스크 건강과 PC를 켜 둔 시간을 봐요. 읽기만 하고 아무것도 바꾸지 않아요.", Rescan(_vm.LoadAsync, _vm.State != PageState.Scanning)));
        if (ReportState.Handled(page, _vm, "PC 상태를 읽고 있어요…", "디스크 정보(WMI)와 이벤트 기록을 읽기만 해요.")) return;
        var r = _vm.Report!;
        var disks = _vm.Disks;
        var worst = _vm.Worst;
        long? hours = _vm.MaxPowerOnHours;

        page.Children.Add(Columns(
        [
            Stat("", ReportState.KindBrush(worst?.HealthKind ?? "muted"), "디스크 건강", worst?.Disk.Health ?? "알 수 없음",
                disks.Count == 0 ? "디스크를 못 읽었어요" : $"디스크 {disks.Count}개", worst?.HealthKind is "ok" ? 1 : worst is null ? 0 : 0.5),
            Stat("", hours is null ? "Sw.Muted" : "Sw.Info", "디스크 사용시간", hours is { } h ? $"{h:N0}시간" : "알 수 없음",
                hours is null ? "관리자 권한 필요" : "전원 켜진 시간", hours is { } h2 ? Math.Min(1, h2 / 26280.0) : null),
            Stat("", "Sw.Accent", "이번에 켠 뒤", _vm.SinceBootText, "빠른 시작 포함"),
        ]).M(0, 0, 0, 6));

        page.Children.Add(Section("디스크 건강", "MSFT_PhysicalDisk · 신뢰성 카운터"));
        if (r.Disks.Error is { } de) page.Children.Add(InfoBar("디스크 정보를 읽지 못했어요.", de, "caution"));
        if (disks.Any(d => !d.PowerOnKnown && d.PowerOnNote?.Contains("관리자", StringComparison.Ordinal) == true))
            page.Children.Add(InfoBar("전원 켜진 시간은 '알 수 없음'으로 보여요.",
                "이 값(과 SSD 마모)은 Windows가 관리자 권한이 있을 때만 알려 줘요. Sweeply는 관리자 권한 없이 돌아서 비워 뒀어요. 디스크 건강 상태(정상 · 경고)는 그대로 믿을 수 있어요.", "info"));
        foreach (var d in disks) page.Children.Add(DiskCard(d));

        page.Children.Add(Section("켜 둔 시간", $"최근 {PcHealthViewModel.Days}일 · 이벤트 기록으로 어림"));
        var usage = _vm.Usage;
        if (usage?.Error is { } ue) page.Children.Add(InfoBar("이벤트 기록을 읽지 못했어요.", ue, "caution"));
        var week = _vm.Week;
        var total7 = _vm.Total(7);
        var total30 = _vm.Total(PcHealthViewModel.Days);
        page.Children.Add(Columns(
        [
            Stat("", "Sw.Info", "최근 7일", PcCareTexts.ShortDuration(total7), $"하루 평균 {PcCareTexts.ShortDuration(total7 / 7)}"),
            Stat("", "Sw.Muted", $"최근 {PcHealthViewModel.Days}일", PcCareTexts.ShortDuration(total30), $"하루 평균 {PcCareTexts.ShortDuration(total30 / PcHealthViewModel.Days)}"),
        ]).M(0, 0, 0, 12));
        if (week.Count > 0) page.Children.Add(Card(WeekChart(week), new Thickness(22, 18, 22, 14)));
        if (usage is not null) page.Children.Add(T(usage.Note, "Secondary", 12).M(4, 4, 0, 0).Also(t => t.TextWrapping = TextWrapping.Wrap));
    }

    private Border DiskCard(DiskView d)
    {
        var head = Row(GlyphBox("", ReportState.KindBrush(d.HealthKind), 40),
            V(T(d.Name, "BodyStrong", 15).Also(t => t.FontWeight = FontWeights.Bold), T(d.Kind, "Secondary", 12.5).M(0, 2, 0, 0)).VCenter(),
            Tag(d.HealthText, ReportState.TagKind(d.HealthKind)), 14);
        var rows = new StackPanel { Margin = new Thickness(54, 12, 0, 0) };
        rows.Children.Add(Line("전원 켜진 시간", d.PowerOnText, d.PowerOnNote, d.PowerOnKnown ? null : "Sw.Muted"));
        rows.Children.Add(Line("SSD 마모", d.WearText ?? "알 수 없음", d.WearText is null ? (d.PowerOnKnown ? "드라이브가 알려 주지 않았어요." : "전원 켜진 시간과 같은 이유로 비워 뒀어요.") : null, d.WearText is null ? "Sw.Muted" : null));
        if (d.ErrorsText is { } err) rows.Children.Add(Line("오류 기록", err, null, null));
        if (d.Disk.OperationalStatus.Count > 0 && d.Disk.OperationalStatus.Any(s => !s.StartsWith("정상", StringComparison.Ordinal)))
            rows.Children.Add(Line("드라이브 상태", string.Join(" · ", d.Disk.OperationalStatus), null, "Sw.Warn"));
        var card = Card(V(head, rows), new Thickness(20, 16, 20, 16));
        if (!Dark) card.SetResourceReference(Border.CornerRadiusProperty, "Sw.BigRadius");
        return card;
    }

    private static Grid Line(string label, string value, string? note, string? valueBrush)
    {
        var v = V(T(value, "BodyStrong", 13.5).Also(t => { if (valueBrush is not null) t.Fg(valueBrush); }));
        if (note is not null) v.Children.Add(T(note, "Body", 12).Fg("Sw.Muted").M(0, 2, 0, 0));
        var g = Row(T(label, "Secondary", 12.5).Also(t => { t.Width = 110; t.VerticalAlignment = VerticalAlignment.Top; t.Margin = new Thickness(0, 1, 0, 0); }), v, null, 12);
        g.Margin = new Thickness(0, 4, 0, 4);
        return g;
    }

    /// <summary>최근 7일 막대(높이 = 그날 켜 둔 시간, 24시간 기준)</summary>
    private static Grid WeekChart(IReadOnlyList<DailyUsage> week)
    {
        var g = new Grid { Height = 150 };
        double max = Math.Max(1, week.Max(d => d.OnTime.TotalHours));
        for (int i = 0; i < week.Count; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var d = week[i];
            var bar = new Border { CornerRadius = new CornerRadius(6), Width = 30, Height = Math.Max(3, 92 * d.OnTime.TotalHours / max), VerticalAlignment = VerticalAlignment.Bottom };
            bar.SetResourceReference(Border.BackgroundProperty, i == week.Count - 1 ? "Sw.Accent" : "Sw.Info");
            if (i != week.Count - 1) bar.Opacity = 0.55;
            var col = new DockPanel { LastChildFill = true };
            var day = T(i == week.Count - 1 ? "오늘" : d.Date.ToString("M/d"), "Secondary", 11.5).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center).M(0, 6, 0, 0);
            DockPanel.SetDock(day, Dock.Bottom);
            col.Children.Add(day);
            var value = T(d.OnTime.TotalMinutes < 1 ? "—" : PcCareTexts.ShortDuration(d.OnTime), "Secondary", 11).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center).M(0, 0, 0, 4);
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            stack.Children.Add(value);
            stack.Children.Add(bar);
            col.Children.Add(stack);
            Grid.SetColumn(col, i);
            g.Children.Add(col);
        }
        return g;
    }
}

/// <summary>블루스크린 기록: 언제 · 어떤 원인 코드로 멈췄는지, 갑자기 꺼진 기록, 덤프 파일 목록. 읽기만.</summary>
public sealed class CrashPage : PcPage
{
    private readonly CrashHistoryViewModel _vm;

    public CrashPage(CrashHistoryViewModel vm) : base(vm) { _vm = vm; }

    protected override void Build(StackPanel page)
    {
        page.Children.Add(Header("블루스크린 기록", "Windows가 멈추고 다시 시작한 기록이에요. 읽기만 해요.", Rescan(_vm.LoadAsync, _vm.State != PageState.Scanning)));
        if (ReportState.Handled(page, _vm, "기록을 읽고 있어요…", "System 이벤트 로그와 덤프 폴더 목록을 읽기만 해요.")) return;
        var r = _vm.Report!;
        var latest = _vm.Latest;
        page.Children.Add(Columns(
        [
            Stat("", _vm.CrashCount > 0 ? "Sw.Bad" : "Sw.Ok", "블루스크린", $"{_vm.CrashCount}번",
                latest is null ? "기록 없음" : $"마지막 {latest.Time.LocalDateTime:yyyy-MM-dd}", _vm.CrashCount > 0 ? 1 : 0, _vm.CrashCount.ToString()),
            Stat("", _vm.UnexpectedCount > 0 ? "Sw.Warn" : "Sw.Ok", "갑자기 꺼짐", $"{_vm.UnexpectedCount}번", "원인 코드 없음",
                _vm.UnexpectedCount > 0 ? 1 : 0, _vm.UnexpectedCount.ToString()),
            Stat("", "Sw.Muted", "덤프 파일", $"{r.Minidumps.Count + (r.MemoryDump is null ? 0 : 1)}개", r.MinidumpNote is null ? "Minidump 폴더" : "일부만 보여요"),
        ]).M(0, 0, 0, 6));
        if (r.Error is { } err) page.Children.Add(InfoBar("이벤트 기록을 읽지 못했어요.", err, "caution").M(0, 12, 0, 0));

        page.Children.Add(Section("블루스크린", _vm.CrashCount > 0 ? "새것부터" : null));
        if (r.Crashes.Count == 0)
            page.Children.Add(Common.Empty("블루스크린 기록이 없어요", "System 이벤트 로그에 남은 블루스크린(BugCheck)이 없어요."));
        else
            page.Children.Add(ListBox(Lines(r.Crashes.Take(50).Select(c =>
            {
                var title = H(T(c.CodeName ?? "원인 이름 모름", "BodyStrong", 14).Also(t => t.FontWeight = FontWeights.Bold).VCenter());
                if (c.Code is not null) title.Children.Add(Tag(c.Code, "critical"));
                var text = V(title);
                if (PcCareTexts.CrashHint(c.Code) is { } hint) text.Children.Add(T(hint, "Body", 12.5).Fg("Sw.Muted2").M(0, 3, 0, 0));
                var meta = string.Join(" · ", new[] { c.Source, c.DumpPath is null ? null : $"덤프 {c.DumpPath}" }.Where(x => x is not null));
                text.Children.Add(T(meta, "Secondary", 11.5).Fg("Sw.Faint").M(0, 3, 0, 0).Tip(c.Parameters.Count > 0 ? "인자: " + string.Join(", ", c.Parameters) : null));
                var when = V(T(c.Time.LocalDateTime.ToString("yyyy-MM-dd"), "BodyStrong", 13), T(c.Time.LocalDateTime.ToString("HH:mm"), "Secondary", 12));
                when.Width = 92;
                var row = Row(when, text, null, 14);
                row.Margin = new Thickness(18, 12, 18, 12);
                return (FrameworkElement)row;
            }))));

        if (r.UnexpectedRestarts.Count > 0)
        {
            page.Children.Add(Section("갑자기 꺼진 기록", "전원이 끊기거나 강제로 끈 경우(블루스크린이 아님)"));
            var wrap = new WrapPanel();
            foreach (var t in r.UnexpectedRestarts.Take(24)) wrap.Children.Add(Tag(t.LocalDateTime.ToString("yyyy-MM-dd HH:mm"), "neutral").M(0, 0, 8, 6));
            if (r.UnexpectedRestarts.Count > 24) wrap.Children.Add(T($"외 {r.UnexpectedRestarts.Count - 24}번", "Secondary").VCenter());
            page.Children.Add(Card(wrap, new Thickness(18, 14, 18, 8)));
        }

        page.Children.Add(Section("덤프 파일", "Windows가 멈출 때 남긴 메모리 기록"));
        var dumps = r.Minidumps.ToList();
        if (r.MemoryDump is { } m) dumps.Insert(0, m);
        if (dumps.Count > 0)
            page.Children.Add(ListBox(Lines(dumps.Take(30).Select(d =>
            {
                var row = Row(GlyphBox("", "Sw.Muted", 30), T(d.Path, "Body", 13).VCenter().Also(t => { t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; }),
                    T($"{d.Modified.LocalDateTime:yyyy-MM-dd} · {Sizes.Format(d.Size)}", "Secondary", 12.5), 12);
                row.Margin = new Thickness(18, 9, 18, 9);
                return (FrameworkElement)row;
            }))));
        else if (r.MinidumpNote is null)
            page.Children.Add(InfoBar("", "덤프 파일이 없어요.", "neutral"));
        if (r.MinidumpNote is { } note)
            page.Children.Add(InfoBar("", note.Contains("관리자", StringComparison.Ordinal)
                ? "Minidump 폴더는 관리자 권한이 있어야 볼 수 있어요. Sweeply는 관리자 권한 없이 돌아서, 위 기록에 적힌 덤프 경로만 보여 드려요."
                : note, "info").M(0, 8, 0, 0));
    }
}

/// <summary>DNS · hosts 점검: 어댑터별 DNS 서버의 정체와 hosts 파일의 Windows 기본 외 항목. 고치는 단추는 없다.</summary>
public sealed class DnsPage : PcPage
{
    private readonly DnsViewModel _vm;

    public DnsPage(DnsViewModel vm) : base(vm) { _vm = vm; }

    protected override void Build(StackPanel page)
    {
        page.Children.Add(Header("DNS·hosts 점검", "인터넷 주소를 찾는 설정이 바뀌었는지 봐요. 점검만 하고 고치지 않아요.", Rescan(_vm.LoadAsync, _vm.State != PageState.Scanning)));
        if (ReportState.Handled(page, _vm, "점검하고 있어요…", "네트워크 어댑터 설정과 hosts 파일을 읽기만 해요.")) return;
        var r = _vm.Report!;
        bool ok = _vm.Verdict == "ok";
        var verdict = Row(GlyphBox(ok ? "" : "", ok ? "Sw.Ok" : "Sw.Warn", 46),
            V(T(_vm.VerdictText, "BodyStrong", 18).Also(t => t.FontWeight = FontWeights.Bold),
                T($"DNS 서버 {_vm.Servers.Count()}개 · hosts 추가 항목 {_vm.HostsCount}개 · {r.ScannedAt.LocalDateTime:HH:mm} 점검", "Secondary", 12.5).M(0, 3, 0, 0)).VCenter(),
            null, 16);
        var vcard = Card(verdict, new Thickness(22, 18, 22, 18));
        if (!Dark) vcard.SetResourceReference(Border.CornerRadiusProperty, "Sw.BigRadius");
        page.Children.Add(vcard);

        page.Children.Add(Section("DNS 서버", "켜진 네트워크 어댑터"));
        if (r.Adapters.Count == 0) page.Children.Add(InfoBar("", "켜진 네트워크 어댑터가 없어요.", "neutral"));
        foreach (var a in r.Adapters)
        {
            var rows = new List<FrameworkElement>();
            var head = Row(GlyphBox("", "Sw.Info", 32), V(T(a.Name, "BodyStrong", 14).Also(t => t.FontWeight = FontWeights.Bold), T(a.Description, "Secondary", 12).M(0, 1, 0, 0)).VCenter(),
                a.Gateways.Count > 0 ? T("공유기 " + string.Join(", ", a.Gateways), "Secondary", 12) : null, 12);
            head.Margin = new Thickness(18, 12, 18, 10);
            rows.Add(head);
            foreach (var s in a.Servers)
            {
                bool unknown = s.Kind.StartsWith("알 수 없는", StringComparison.Ordinal);
                var addr = new TextBlock { Text = s.Address, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 13, Width = 230, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }.Fg("Sw.Ink");
                var kind = H(T(s.Kind, "Body", 13).Fg(unknown ? "Sw.WarnText" : "Sw.Muted2").VCenter());
                if (s.Provider is { } p) kind.Children.Add(Tag(p, "success"));
                var row = Row(addr, kind, null, 12);
                row.Margin = new Thickness(62, 7, 18, 7);
                rows.Add(row);
            }
            page.Children.Add(ListBox(Lines(rows)).M(0, 0, 0, 10));
        }

        page.Children.Add(Section("hosts 파일", r.HostsPath));
        if (r.HostsError is { } he) page.Children.Add(InfoBar("hosts 파일을 읽지 못했어요.", he, "caution"));
        else if (r.HostsEntries.Count == 0) page.Children.Add(Common.Empty("Windows 기본 상태예요", "주석과 localhost 말고는 적힌 것이 없어요."));
        else
            page.Children.Add(ListBox(Lines(r.HostsEntries.Take(200).Select(e =>
            {
                bool redirect = e.Note == "다른 주소로 연결";
                var names = T(string.Join(" ", e.Names), "BodyStrong", 13).VCenter().Also(t => { t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; });
                var left = H(T($"{e.Line}줄", "Secondary", 12).Also(t => t.Width = 46).VCenter(),
                    new TextBlock { Text = e.Address, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 12.5, Width = 150, VerticalAlignment = VerticalAlignment.Center }.Fg("Sw.Muted2"));
                var row = Row(left, names, Tag(e.Note, redirect ? "caution" : "neutral"), 12);
                row.Margin = new Thickness(18, 8, 18, 8);
                return (FrameworkElement)row;
            }))));
        page.Children.Add(InfoBar("", "점검만 해요. Sweeply는 DNS 설정과 hosts 파일을 바꾸지 않아요. 모르는 항목이 있으면 설치한 보안 · VPN · 광고 차단 프로그램을 먼저 확인해 보세요.", "neutral").M(0, 14, 0, 0));
    }
}

/// <summary>시스템 정보: OS · CPU · 메모리 · 그래픽카드 · 메인보드 · BIOS. 읽기만(복사 단추는 클립보드에만 쓴다).</summary>
public sealed class SysInfoPage : PcPage
{
    private readonly SystemInfoViewModel _vm;

    public SysInfoPage(SystemInfoViewModel vm) : base(vm) { _vm = vm; }

    protected override void Build(StackPanel page)
    {
        var copy = Btn("복사", "", enabled: _vm.Report is not null).Named("시스템 정보 복사");
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(_vm.AsText); copy.Content = "복사했어요"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "복사하지 못했어요"; }
        };
        page.Children.Add(Header("시스템 정보", "이 PC의 사양이에요. 문의 · 업그레이드 전에 확인해 보세요. 읽기만 해요.", Rescan(_vm.LoadAsync, _vm.State != PageState.Scanning), copy));
        if (ReportState.Handled(page, _vm, "시스템 정보를 읽고 있어요…", "레지스트리와 메모리 상태를 읽기만 해요.")) return;
        var s = _vm.Report!;
        var gpu = s.Gpus.FirstOrDefault();
        page.Children.Add(Columns(
        [
            Stat("", "Sw.Info", "Windows", s.OsName.Replace("Windows ", "Win "), s.OsVersion ?? s.OsBuild ?? ""),
            Stat("", "Sw.Accent", "프로세서", $"{s.LogicalProcessors}스레드", s.CpuMhz is { } m ? $"{m / 1000.0:0.0} GHz" : ""),
            Stat("", "Sw.Ok", "메모리", s.RamBytes is { } r ? Sizes.Format(r) : "—", s.RamAvailableBytes is { } a ? $"{Sizes.Format(a)} 남음" : "",
                s.RamBytes is { } rt && s.RamAvailableBytes is { } av && rt > 0 ? 1 - (double)av / rt : null),
            Stat("", "Sw.Warn", "그래픽카드", gpu?.MemoryBytes is { } gm ? Sizes.Format(gm) : $"{s.Gpus.Count}개", gpu is null ? "" : Short(gpu.Name)),
        ], 12, 4).M(0, 0, 0, 16));

        var cards = _vm.Groups.Select(g =>
        {
            var rows = new StackPanel();
            rows.Children.Add(T(g.Group, "BodyStrong", 15).Also(t => t.FontWeight = FontWeights.Bold).M(0, 0, 0, 8));
            foreach (var (label, value) in g.Rows)
            {
                var v = T(value, "Body", 13.5).Also(t => t.TextWrapping = TextWrapping.Wrap);
                var line = Row(T(label, "Secondary", 12.5).Also(t => { t.Width = 104; t.VerticalAlignment = VerticalAlignment.Top; t.Margin = new Thickness(0, 1, 0, 0); }), v, null, 10);
                line.Margin = new Thickness(0, 4, 0, 4);
                rows.Children.Add(line);
            }
            var card = Card(rows, new Thickness(20, 16, 20, 14));
            card.VerticalAlignment = VerticalAlignment.Stretch;
            if (!Dark) card.SetResourceReference(Border.CornerRadiusProperty, "Sw.BigRadius");
            return (FrameworkElement)card;
        }).ToList();
        page.Children.Add(Columns(cards, 14, 2));
    }

    private static string Short(string name) => name.Replace("NVIDIA ", "").Replace("GeForce ", "").Replace("(R)", "").Replace("(TM)", "");
}
