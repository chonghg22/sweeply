using System.Diagnostics;
using System.IO;
using Sweeply.App.Services;
using Sweeply.Core;

namespace Sweeply.App.ViewModels;

public enum PageState { Idle, Scanning, Results, Empty, Working, Done, Failed }

/// <summary>정리 · 휴지통 이동 결과(완료 화면)</summary>
public sealed record CleanOutcome(
    long FreedBytes, long TrashedBytes, int ProcessedCount,
    IReadOnlyList<CleanReport.Skipped> Skipped, IReadOnlyList<(string Reason, int Count)> SkippedByReason,
    IReadOnlyList<string> PermanentlyDeleted, IReadOnlyList<string> Notes, TimeSpan Duration)
{
    public static CleanOutcome From(CleanReport r, TimeSpan duration) => new(
        r.FreedBytes, r.TrashedBytes, r.ProcessedCount, r.SkippedItems.ToList(),
        r.SkippedItems.GroupBy(s => s.Reason).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, g.Count())).ToList(),
        r.PermanentlyDeleted.ToList(), r.Notes.ToList(), duration);
}

/// <summary>확인 창에 보여 줄 정리 계획(무엇을 · 어디로 · 얼마나)</summary>
public sealed record CleanPlanRow(JunkCategory Category, string Title, int Count, long Bytes, bool HasCaution)
{
    public bool IsRecycleBin => Category == JunkCategory.recycleBin;
}

public sealed record CleanPlan(IReadOnlyList<CleanPlanRow> Rows, IReadOnlySet<string> ItemIds, IReadOnlyList<string> CautionNames)
{
    public long TotalBytes => Rows.Sum(r => r.Bytes);
    public long RecycleBinBytes => Rows.Where(r => r.IsRecycleBin).Sum(r => r.Bytes);
    public long DeleteBytes => TotalBytes - RecycleBinBytes;
    public bool IncludesRecycleBin => Rows.Any(r => r.IsRecycleBin);
    public bool IncludesCaution => CautionNames.Count > 0;
}

public sealed class JunkItemViewModel : Observable
{
    private readonly Action _changed;
    private bool _selected;

    internal JunkItemViewModel(JunkItem item, Action changed)
    {
        Item = item;
        _changed = changed;
        // 0바이트 분류는 결과 화면에서 숨는다 — 보이지 않는 것이 정리 계획에 들어가지 않게 고르지 않는다
        _selected = item.IsSelectedByDefault && item.Size > 0;
    }

    public JunkItem Item { get; }
    public string Name => Item.Name;
    public long Size => Item.Size;
    public string SizeText => Sizes.Format(Item.Size);
    public bool CanSelect => Item.IsRemovable && !IsStale;

    /// <summary>스캔 뒤 바뀐 것을 알고 있는 항목(예: 큰 파일을 휴지통으로 옮긴 뒤의 휴지통) — 다시 스캔할 때까지 고를 수 없다</summary>
    public bool IsStale { get; private set; }

    internal void MarkStale()
    {
        IsStale = true;
        SetQuietly(false);
        Raise(nameof(CanSelect));
        Raise(nameof(IsStale));
    }
    public bool IsCaution => Item.Safety == Safety.caution;
    public bool IsInfoOnly => !Item.IsRemovable;
    public bool IsRecycleBin => Item.Category == JunkCategory.recycleBin;
    public string Detail => string.IsNullOrEmpty(Item.Note) ? Item.DisplayPath : $"{Item.DisplayPath} · {Item.Note}";

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (!CanSelect) value = false;
            if (Set(ref _selected, value)) _changed();
        }
    }

    internal void SetQuietly(bool value)
    {
        if (!CanSelect) value = false;
        Set(ref _selected, value, nameof(IsSelected));
    }
}

public sealed class JunkCategoryViewModel : Observable
{
    private readonly Action _changed;
    private bool _expanded;

    internal JunkCategoryViewModel(JunkCategory category, IEnumerable<JunkItem> items, Action changed)
    {
        Category = category;
        _changed = changed;
        Items = items.Select(i => new JunkItemViewModel(i, OnItemChanged)).ToList();
        _expanded = category == JunkCategory.developerCaches;
    }

    public JunkCategory Category { get; }
    public IReadOnlyList<JunkItemViewModel> Items { get; }
    public string Title => Texts.CategoryTitle(Category);
    public string Subtitle => Texts.CategorySubtitle(Category, Items.Select(i => i.Item).ToList());
    public bool IsInfoOnly => Items.All(i => i.IsInfoOnly);
    public bool HasCaution => Items.Any(i => i.IsCaution);
    public bool CanToggle => Items.Any(i => i.CanSelect);
    public long TotalBytes => Items.Sum(i => i.Size);
    public string TotalText => Sizes.Format(TotalBytes);
    public int SelectedCount => Items.Count(i => i.IsSelected);
    public long SelectedBytes => Items.Where(i => i.IsSelected).Sum(i => i.Size);
    public int SelectableCount => Items.Count(i => i.CanSelect);
    public bool IsMixed => SelectedCount > 0 && SelectedCount < SelectableCount;
    /// <summary>"6개 중 1개 골랐어요"(일부만 골랐을 때) 또는 분류 설명</summary>
    public string SelectionText => IsMixed ? $"{SelectableCount}개 중 {SelectedCount}개 골랐어요" : Subtitle;

    /// <summary>분류 스위치: 켜면 '주의' 항목까지 지울 수 있는 것을 모두 고르고, 끄면 모두 해제한다.</summary>
    public bool IsOn
    {
        get => SelectedCount > 0;
        set
        {
            foreach (var i in Items) i.SetQuietly(value);
            OnItemChanged();
        }
    }

    public bool IsExpanded
    {
        get => _expanded;
        set => Set(ref _expanded, value);
    }

    internal void Refresh() => OnItemChanged();

    private void OnItemChanged()
    {
        Raise(nameof(CanToggle));
        Raise(nameof(IsOn));
        Raise(nameof(SelectedCount));
        Raise(nameof(SelectedBytes));
        Raise(nameof(IsMixed));
        Raise(nameof(SelectionText));
        _changed();
    }
}

/// <summary>
/// 스마트 스캔 화면. 상태: 스캔 중 → 결과(또는 빈 상태) → 확인 창 → 정리 중 → 완료.
/// <b>정리는 확인 창이 '정리하기'를 돌려줄 때만</b> 엔진에 넘긴다.
/// </summary>
public sealed class SmartScanViewModel : Observable, INavBadge
{
    private readonly ISweeplyEngine _engine;
    private readonly IConfirmService _confirm;
    private PageState _state = PageState.Idle;
    private JunkScanResult? _result;
    private CleanOutcome? _outcome;
    private string? _error;
    private TimeSpan _scanDuration;
    private volatile bool _cancel;

    public SmartScanViewModel(ISweeplyEngine engine, IConfirmService confirm)
    {
        _engine = engine;
        _confirm = confirm;
    }

    public PageState State
    {
        get => _state;
        private set
        {
            if (Set(ref _state, value)) Raise(nameof(Badge));
        }
    }

    public JunkScanResult? Result => _result;
    public IReadOnlyList<JunkCategoryViewModel> Categories { get; private set; } = [];
    public CleanOutcome? Outcome => _outcome;
    public string? Error => _error;
    public TimeSpan ScanDuration => _scanDuration;
    public DateTimeOffset? ScannedAt => _result?.ScannedAt;

    public IEnumerable<JunkItemViewModel> AllItems => Categories.SelectMany(c => c.Items);
    public long SelectedBytes => AllItems.Where(i => i.IsSelected).Sum(i => i.Size);
    public int SelectedCount => AllItems.Count(i => i.IsSelected);
    /// <summary>지울 수 있는 것 전체(안내만 제외)</summary>
    public long RemovableBytes => AllItems.Where(i => i.CanSelect).Sum(i => i.Size);
    public long UnselectedBytes => RemovableBytes - SelectedBytes;
    public bool HasCautionSelected => AllItems.Any(i => i.IsSelected && i.IsCaution);
    public bool CanClean => State == PageState.Results && SelectedCount > 0;
    /// <summary>관리자 권한이 없어 읽지 못한 곳(목록만, 읽지도 지우지도 않음)</summary>
    public IReadOnlyList<string> Unreadable => _result?.Unreadable ?? [];

    public string? Badge => State is PageState.Results && SelectedBytes > 0 ? Sizes.Format(SelectedBytes) : null;

    public async Task ScanAsync()
    {
        if (State is PageState.Scanning or PageState.Working) return;
        _cancel = false;
        _error = null;
        State = PageState.Scanning;
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await Task.Run(() => _engine.ScanJunk(() => _cancel));
            _scanDuration = sw.Elapsed;
            Load(result);
        }
        catch (OperationCanceledException)
        {
            State = _result is null ? PageState.Idle : (Categories.Count == 0 ? PageState.Empty : PageState.Results);
        }
        catch (Exception e)
        {
            _error = e.ToString();
            State = PageState.Failed;
        }
        RaiseAll();
    }

    public void CancelScan() => _cancel = true;

    /// <summary>휴지통 내용이 스캔 뒤 바뀌었다(앱이 큰 파일을 휴지통으로 옮김). 휴지통 항목을 끄고 다시 스캔하라고 보여 준다.</summary>
    public bool RecycleBinChanged { get; private set; }

    public void MarkRecycleBinChanged()
    {
        if (State is not (PageState.Results or PageState.Empty)) return;
        var bins = Categories.Where(c => c.Category == JunkCategory.recycleBin).SelectMany(c => c.Items).ToList();
        if (bins.Count == 0) return;
        foreach (var i in bins) i.MarkStale();
        foreach (var c in Categories.Where(c => c.Category == JunkCategory.recycleBin)) c.Refresh();
        RecycleBinChanged = true;
        OnSelectionChanged();
        Raise(nameof(RecycleBinChanged));
    }

    internal void Load(JunkScanResult result)
    {
        _result = result;
        _outcome = null;
        RecycleBinChanged = false;
        Categories = result.Items.GroupBy(i => i.Category)
            .Select(g => new JunkCategoryViewModel(g.Key, g, OnSelectionChanged)).ToList();
        State = Categories.Any(c => c.TotalBytes > 0) ? PageState.Results : PageState.Empty;
        RaiseAll();
    }

    private void OnSelectionChanged()
    {
        Raise(nameof(SelectedBytes));
        Raise(nameof(SelectedCount));
        Raise(nameof(UnselectedBytes));
        Raise(nameof(HasCautionSelected));
        Raise(nameof(CanClean));
        Raise(nameof(Badge));
    }

    /// <summary>지금 고른 것으로 확인 창 내용을 만든다.</summary>
    public CleanPlan BuildPlan()
    {
        var rows = new List<CleanPlanRow>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var caution = new List<string>();
        foreach (var c in Categories)
        {
            var on = c.Items.Where(i => i.IsSelected).ToList();
            if (on.Count == 0) continue;
            rows.Add(new(c.Category, c.Title, on.Count, on.Sum(i => i.Size), on.Any(i => i.IsCaution)));
            foreach (var i in on)
            {
                ids.Add(i.Item.Id);
                if (i.IsCaution && c.Category != JunkCategory.recycleBin) caution.Add(i.Name);
            }
        }
        return new CleanPlan(rows, ids, caution);
    }

    /// <summary>'정리하기…' — 확인 창을 띄우고, 확인했을 때만 정리한다. 정리했으면 true.</summary>
    public async Task<bool> RequestCleanAsync()
    {
        if (!CanClean || _result is null) return false;
        var plan = BuildPlan();
        if (plan.ItemIds.Count == 0) return false;
        if (!await _confirm.ConfirmCleanAsync(plan)) return false;

        var result = _result;
        _cancel = false;
        State = PageState.Working;
        var sw = Stopwatch.StartNew();
        try
        {
            var report = await Task.Run(() => _engine.Clean(plan.ItemIds, result, () => _cancel));
            _outcome = CleanOutcome.From(report, sw.Elapsed);
            State = PageState.Done;
        }
        catch (Exception e)
        {
            _error = e.ToString();
            State = PageState.Failed;
        }
        RaiseAll();
        return true;
    }

    public void CancelWork() => _cancel = true;
}
