using System.Diagnostics;
using System.IO;
using Sweeply.App.Services;
using Sweeply.Core;

namespace Sweeply.App.ViewModels;

public sealed record TrashPlan(IReadOnlyList<LargeFile> Files, IReadOnlySet<string> FileIds)
{
    public long TotalBytes => Files.Sum(f => f.Size);
}

public sealed class LargeFileViewModel : Observable
{
    private readonly Action _changed;
    private bool _selected;

    internal LargeFileViewModel(LargeFile file, string location, Action changed)
    {
        File = file;
        Location = location;
        _changed = changed;
    }

    public LargeFile File { get; }
    public string Name => File.Name;
    public string Location { get; }
    public string ModifiedText => File.Modified?.LocalDateTime.ToString("yyyy-MM-dd") ?? "";
    public string SizeText => Sizes.Format(File.Size);
    public string Extension => Path.GetExtension(File.Name).ToLowerInvariant();

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value)) _changed();
        }
    }
}

public enum LargeFileSort { Size, Name, Oldest }

/// <summary>
/// 큰 파일 찾기. 프로필 안만 보고(AppData · 숨김 · 정션 · OneDrive · 동기화 폴더 · 다른 드라이브 제외),
/// 고른 파일은 확인 창을 거쳐 휴지통으로 옮긴다.
/// </summary>
public sealed class LargeFilesViewModel : Observable
{
    /// <summary>스캔은 가장 낮은 기준으로 한 번 하고, 기준 크기는 화면에서 거른다.</summary>
    public static readonly (string Label, long Bytes)[] Thresholds =
    [
        ("100 MB 이상", 100 * Sizes.MiB), ("500 MB 이상", 500 * Sizes.MiB), ("1 GB 이상", Sizes.GiB), ("5 GB 이상", 5 * Sizes.GiB),
    ];

    public static readonly (string Label, LargeFileSort Sort)[] Sorts = [("크기 순", LargeFileSort.Size), ("이름 순", LargeFileSort.Name), ("오래된 순", LargeFileSort.Oldest)];

    private readonly ISweeplyEngine _engine;
    private readonly IConfirmService _confirm;
    private PageState _state = PageState.Idle;
    private LargeFileScanResult? _result;
    private List<LargeFileViewModel> _all = [];
    private int _threshold = 1;
    private int _sort;
    private bool _videoOnly;
    private CleanOutcome? _outcome;
    private string? _error;
    private volatile bool _cancel;

    public LargeFilesViewModel(ISweeplyEngine engine, IConfirmService confirm)
    {
        _engine = engine;
        _confirm = confirm;
    }

    public PageState State
    {
        get => _state;
        private set => Set(ref _state, value);
    }

    public LargeFileScanResult? Result => _result;
    public CleanOutcome? Outcome => _outcome;
    public string? Error => _error;
    public string ProfilePath => _engine.ProfilePath;

    public int ThresholdIndex
    {
        get => _threshold;
        set
        {
            if (Set(ref _threshold, Math.Clamp(value, 0, Thresholds.Length - 1))) Refresh();
        }
    }

    public int SortIndex
    {
        get => _sort;
        set
        {
            if (Set(ref _sort, Math.Clamp(value, 0, Sorts.Length - 1))) Refresh();
        }
    }

    /// <summary>동영상만 보기(확장자로만 판단 — 파일 내용은 열지 않는다). 숨은 파일은 고른 것에서도 빠진다.</summary>
    public bool VideoOnly
    {
        get => _videoOnly;
        set
        {
            if (Set(ref _videoOnly, value)) Refresh();
        }
    }

    /// <summary>스캔 결과 중 동영상 파일 수(기준 크기 이상)</summary>
    public int VideoCount => _all.Count(f => f.File.IsVideo && f.File.Size >= Thresholds[_threshold].Bytes);
    public long VideoBytes => _all.Where(f => f.File.IsVideo && f.File.Size >= Thresholds[_threshold].Bytes).Sum(f => f.File.Size);

    private bool Visible(LargeFileViewModel f) => f.File.Size >= Thresholds[_threshold].Bytes && (!_videoOnly || f.File.IsVideo);

    /// <summary>기준 크기 이상(동영상만 보기면 동영상만), 정렬한 목록</summary>
    public IReadOnlyList<LargeFileViewModel> Files { get; private set; } = [];
    /// <summary>고른 파일 중 지금 보이는 것만(필터로 숨긴 파일은 옮기지 않는다)</summary>
    public IEnumerable<LargeFileViewModel> Selected => _all.Where(f => f.IsSelected && Visible(f));
    public int SelectedCount => Selected.Count();
    public long SelectedBytes => Selected.Sum(f => f.File.Size);
    public bool CanMove => State == PageState.Results && SelectedCount > 0;

    /// <summary>프로필이 없는 다른 고정 드라이브(표시용). 시험은 바꿔 끼운다.</summary>
    public Func<IEnumerable<string>> OtherDrives { get; init; } = () => DriveInfo.GetDrives()
        .Where(d => d.DriveType == DriveType.Fixed).Select(d => d.Name.TrimEnd('\\'))
        .Where(n => !string.Equals(n, Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

    /// <summary>건너뛴 곳 요약(클라우드 동기화 폴더 · 정션 · 읽지 못한 폴더 · 다른 드라이브)</summary>
    public string SkippedSummary
    {
        get
        {
            var parts = new List<string> { "OneDrive · 동기화 폴더(지우면 클라우드에서도 지워져요)" };
            // 정션 · 링크는 하나하나 세어 보이지 않고 한 줄로(프로필에는 pnpm 등으로 수백 곳이 흔하다)
            parts.Add("링크 · 정션은 따라가지 않아요");
            int unread = _result?.Unreadable.Count ?? 0;
            if (unread > 0) parts.Add($"읽지 못한 폴더가 있는 곳 {unread}곳");
            var drives = OtherDrives().ToList();
            if (drives.Count > 0) parts.Add($"다른 드라이브({string.Join(" · ", drives)})");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>파일을 휴지통으로 옮긴 뒤 부른다(스마트 스캔의 휴지통 크기가 바뀌었음을 알린다).</summary>
    public event Action? Trashed;

    public async Task ScanAsync()
    {
        if (State is PageState.Scanning or PageState.Working) return;
        _cancel = false;
        _error = null;
        State = PageState.Scanning;
        try
        {
            var result = await Task.Run(() => _engine.ScanLargeFiles(Thresholds[0].Bytes, () => _cancel));
            Load(result);
        }
        catch (OperationCanceledException)
        {
            State = _result is null ? PageState.Idle : PageState.Results;
        }
        catch (Exception e)
        {
            _error = e.Message;
            State = PageState.Failed;
        }
        RaiseAll();
    }

    public void CancelScan() => _cancel = true;

    internal void Load(LargeFileScanResult result)
    {
        _result = result;
        _outcome = null;
        _all = result.Files.Select(f => new LargeFileViewModel(f, Location(f.Path), OnSelectionChanged)).ToList();
        State = PageState.Results;
        Refresh();
    }

    private string Location(string path)
    {
        string profile = _engine.ProfilePath.TrimEnd('\\');
        string dir = Path.GetDirectoryName(path) ?? "";
        string rel = dir.StartsWith(profile, StringComparison.OrdinalIgnoreCase) ? dir[profile.Length..].TrimStart('\\') : dir;
        return Texts.FriendlyFolder(rel);
    }

    private void Refresh()
    {
        var list = _all.Where(Visible);
        list = Sorts[_sort].Sort switch
        {
            LargeFileSort.Name => list.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase),
            LargeFileSort.Oldest => list.OrderBy(f => f.File.Modified ?? DateTimeOffset.MaxValue),
            _ => list.OrderByDescending(f => f.File.Size),
        };
        Files = list.ToList();
        if (State is PageState.Results or PageState.Empty) State = Files.Count == 0 ? PageState.Empty : PageState.Results;
        Raise(nameof(Files));
        Raise(nameof(VideoCount));
        OnSelectionChanged();
    }

    private void OnSelectionChanged()
    {
        Raise(nameof(SelectedCount));
        Raise(nameof(SelectedBytes));
        Raise(nameof(CanMove));
    }

    public void ClearSelection()
    {
        foreach (var f in _all) f.IsSelected = false;
    }

    public TrashPlan BuildPlan()
    {
        var files = Selected.Select(f => f.File).ToList();
        return new TrashPlan(files, files.Select(f => f.Id).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>'휴지통으로 이동…' — 확인 창에서 '휴지통으로 이동'을 눌렀을 때만 옮긴다.</summary>
    public async Task<bool> RequestTrashAsync()
    {
        if (!CanMove || _result is null) return false;
        var plan = BuildPlan();
        if (plan.FileIds.Count == 0) return false;
        if (!await _confirm.ConfirmTrashAsync(plan)) return false;

        var result = _result;
        _cancel = false;
        State = PageState.Working;
        var sw = Stopwatch.StartNew();
        try
        {
            var report = await Task.Run(() => _engine.MoveToRecycleBin(plan.FileIds, result, () => _cancel));
            _outcome = CleanOutcome.From(report, sw.Elapsed);
            State = PageState.Done;
            if (report.ProcessedCount > 0) Trashed?.Invoke();
        }
        catch (Exception e)
        {
            _error = e.Message;
            State = PageState.Failed;
        }
        RaiseAll();
        return true;
    }
}
