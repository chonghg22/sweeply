using System.ComponentModel;
using Sweeply.App.Services;
using Sweeply.Core;
using Sweeply.Core.Storage;

namespace Sweeply.App.ViewModels;

/// <summary>드릴 화면의 폴더 한 줄</summary>
public sealed record StorageDirRow(string Name, string Path, long Bytes, long Files, StorageCategory Category, string Hint, bool Denied,
    StorageNode? Node, bool IsRest)
{
    public bool CanEnter => Node?.Children is { Count: > 0 };
}

/// <summary>
/// 저장 공간 분석(읽기 전용). 캐시가 있으면 먼저 보여 주고, 오래됐으면 '다시 분석할까요?'만 묻는다.
/// 분류는 스마트 스캔이 끝나면 '정리 가능'을 채우려고 다시 한다(폴더를 다시 걷지 않는다).
/// <b>이 화면은 아무것도 지우지 않는다</b> — 정리는 스마트 스캔 · 앱 제거 · 큰 파일 찾기로 넘긴다.
/// </summary>
public sealed class StorageViewModel : Observable, INavBadge
{
    private readonly IStorageEngine _engine;
    private readonly SmartScanViewModel? _smartScan;
    private readonly Func<DateTimeOffset> _now;
    private PageState _state = PageState.Idle;
    private StorageScan? _scan;
    private StorageReport? _report;
    private StorageProgress? _progress;
    private string? _error;
    private bool _fromCache;
    private bool _stale;
    private volatile bool _cancel;
    private StorageCategory? _expanded;
    private readonly List<(string Name, string Path, StorageNode Node)> _crumbs = [];
    private string? _selectedPath;
    private bool _drilling;
    private bool _cacheTried;

    public StorageViewModel(IStorageEngine engine, SmartScanViewModel? smartScan = null, Func<DateTimeOffset>? now = null)
    {
        _engine = engine;
        _smartScan = smartScan;
        _now = now ?? (() => DateTimeOffset.Now);
        if (_smartScan is not null) _smartScan.PropertyChanged += OnSmartScanChanged;
    }

    /// <summary>사이드바의 NEW 표시</summary>
    public string? Badge => "NEW";

    public PageState State
    {
        get => _state;
        private set => Set(ref _state, value);
    }

    public StorageReport? Report => _report;
    public StorageScan? Scan => _scan;
    public StorageProgress? Progress => _progress;
    public string? Error => _error;
    /// <summary>캐시에서 읽은 결과를 보여 주는 중</summary>
    public bool FromCache => _fromCache;
    /// <summary>하루가 지났거나 여유 공간이 2 GB 넘게 바뀜 → '다시 분석할까요?'</summary>
    public bool IsStale => _stale;
    public string RootLabel => _engine.Root.TrimEnd('\\');

    /// <summary>탐색기 열기 · 앱 제거 · 스마트 스캔 · 큰 파일로 가기(창이 채운다)</summary>
    public Action<string> Navigate { get; set; } = _ => { };
    /// <summary>앱 제거 화면을 열고 이 이름으로 찾는다</summary>
    public Action<string> ShowApp { get; set; } = _ => { };
    /// <summary>경로를 클립보드로(창이 채운다)</summary>
    public Action<string> CopyText { get; set; } = _ => { };

    // ---------- 개요 ----------

    public long UsedBytes => _report?.UsedBytes ?? 0;
    public long TotalBytes => _report?.TotalBytes ?? 0;
    public long FreeBytes => _report?.FreeBytes ?? 0;
    public double UsedPercent => TotalBytes <= 0 ? 0 : 100.0 * UsedBytes / TotalBytes;

    /// <summary>분류(큰 순서, 정리 가능은 맨 뒤). 막대 · 범례 · 목록이 함께 쓴다.</summary>
    public IReadOnlyList<StorageCategorySummary> Categories => _report?.Categories ?? [];

    public string UsedText => $"{Sizes.Format(UsedBytes)} 사용 중";
    public string TotalLine => $"전체 {Sizes.Format(TotalBytes)} · 남은 공간 ";
    public string FreeText => Sizes.Format(FreeBytes);

    /// <summary>"여유가 왜 48.1 GB뿐일까요?" — 넉넉하면 "무엇이 가장 많이 차지할까요?"</summary>
    public string CausesTitle => UsedPercent >= 70 ? $"여유가 왜 {Sizes.Format(FreeBytes)}뿐일까요?" : "무엇이 가장 많이 차지할까요?";
    public IReadOnlyList<StorageCause> Causes => _report?.Causes ?? [];

    /// <summary>"오늘 14:02 분석 · 2분 41초 걸렸어요"</summary>
    public string ScannedLine
    {
        get
        {
            if (_report is null) return "";
            var at = _report.ScannedAt.ToLocalTime();
            var today = _now().ToLocalTime().Date;
            string day = at.Date == today ? "오늘" : at.Date == today.AddDays(-1) ? "어제" : $"{at:M월 d일}";
            string took = Duration(_report.Elapsed);
            return $"{day} {at:HH:mm} 분석 · {took} 걸렸어요{(_report.IsPartial ? " · 부분 결과" : "")}";
        }
    }

    public static string Duration(TimeSpan t) => t.TotalSeconds < 1 ? "1초도 안" : t.TotalMinutes < 1 ? $"{t.TotalSeconds:0}초" : $"{(int)t.TotalMinutes}분 {t.Seconds}초";

    public string ProgressLine => _progress is { } p
        ? $"지금 {Shorten(p.CurrentPath)} · {p.Files:N0}개 파일 · {Sizes.Format(p.Bytes)} 셈"
        : "드라이브 크기를 읽고 있어요";

    /// <summary>센 크기 ÷ 사용량(대략 얼마나 셌는지)</summary>
    public double ProgressFraction => _progress is { } p && _scanUsed > 0 ? Math.Clamp((double)p.Bytes / _scanUsed, 0, 1) : 0;
    private long _scanUsed;

    private static string Shorten(string path) => path.Length <= 60 ? path : path[..28] + "…" + path[^28..];

    public StorageCategory? Expanded
    {
        get => _expanded;
        set => Set(ref _expanded, value);
    }

    public void Toggle(StorageCategory c) => Expanded = Expanded == c ? null : c;

    // ---------- 불러오기 · 분석 ----------

    /// <summary>화면을 처음 열 때: 캐시가 있으면 보여 주고(오래됐으면 묻기만), 없으면 분석을 시작한다.</summary>
    public async Task OpenAsync()
    {
        if (_cacheTried || State is PageState.Scanning) return;
        _cacheTried = true;
        StorageScan? cached = null;
        try { cached = await Task.Run(_engine.LoadCached); } catch (Exception e) when (e is not OutOfMemoryException) { }
        if (cached is null)
        {
            await AnalyzeAsync();
            return;
        }
        long? free = await Task.Run(_engine.CurrentFree);
        await ShowAsync(cached, fromCache: true, free);
    }

    public async Task AnalyzeAsync()
    {
        if (State == PageState.Scanning) return;
        _cancel = false;
        _error = null;
        _progress = null;
        _scanUsed = _scan?.UsedBytes ?? _report?.UsedBytes ?? 0;
        State = PageState.Scanning;
        RaiseAll();
        try
        {
            var scan = await Task.Run(() => _engine.Analyze(p =>
            {
                _progress = p;
                Raise(nameof(Progress));
                Raise(nameof(ProgressLine));
                Raise(nameof(ProgressFraction));
            }, () => _cancel));
            _scanUsed = scan.UsedBytes;
            await ShowAsync(scan, fromCache: false, scan.FreeBytes);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _error = e.Message;
            State = _report is null ? PageState.Failed : PageState.Results;
            RaiseAll();
        }
    }

    /// <summary>분석 취소 — 지금까지 센 것을 '부분 결과'로 보여 준다.</summary>
    public void Cancel() => _cancel = true;

    private async Task ShowAsync(StorageScan scan, bool fromCache, long? currentFree)
    {
        var junk = _smartScan?.Result;
        var report = await Task.Run(() => _engine.Classify(scan, junk));
        _scan = scan;
        _report = report;
        _fromCache = fromCache;
        _stale = fromCache && currentFree is { } f && StorageCache.IsStale(scan, f, _now());
        _expanded ??= report.Categories.FirstOrDefault()?.Id;
        State = PageState.Results;
        if (_drilling) RestoreDrill();
        RaiseAll();
    }

    private void OnSmartScanChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not ("" or nameof(SmartScanViewModel.State))) return;
        if (_scan is null || _smartScan?.Result is null || _report?.HasCleanable == true || State != PageState.Results) return;
        _ = ReclassifyAsync();
    }

    /// <summary>스마트 스캔이 끝났을 때 '정리 가능'을 채운다(폴더를 다시 걷지 않는다)</summary>
    internal async Task ReclassifyAsync()
    {
        if (_scan is null) return;
        var scan = _scan;
        var junk = _smartScan?.Result;
        var report = await Task.Run(() => _engine.Classify(scan, junk));
        if (!ReferenceEquals(scan, _scan)) return;
        _report = report;
        RaiseAll();
    }

    // ---------- 바로 가기(지우지 않고 다른 기능으로) ----------

    public void OpenInExplorer(string? path)
    {
        if (path is not null) _engine.OpenFolder(path);
    }

    /// <summary>앱 · 게임 줄: 앱 제거에서 그 앱을 찾아 보여 준다. Program Files 같은 묶음은 앱 제거 목록만 연다.</summary>
    public void ShowInUninstall(StorageGroup g)
    {
        if (g.Kind == StorageGroupKind.app) ShowApp(g.Name);
        else Navigate("apps");
    }

    public void GoToSmartScan() => Navigate("scan");
    public void GoToApps() => Navigate("apps");
    public void GoToLargeFiles() => Navigate("large");

    public long CleanableBytes => _report?.Category(StorageCategory.cleanable)?.Bytes ?? 0;
    public string SmartScanHint => _report?.HasCleanable == true ? $"안전한 캐시 {Sizes.Format(CleanableBytes)}" : "안전하게 비울 것만 골라요";
    public string AppsHint => _report?.Category(StorageCategory.apps)?.Groups.FirstOrDefault(g => g.Kind == StorageGroupKind.app) is { } a
        ? $"{a.Name} {Sizes.Format(a.Bytes)} · 안 하는 게임이 있다면" : "안 쓰는 앱이 있다면";
    public string LargeFilesHint => _report?.Category(StorageCategory.userFiles) is { Bytes: > 0 } u ? $"내 파일 {Sizes.Format(u.Bytes)} 안에서" : "사용자 폴더 안에서";

    // ---------- 폴더로 들어가기 ----------

    public bool IsDrilling => _drilling;
    public IReadOnlyList<(string Name, string Path)> Breadcrumb => _crumbs.Select(c => (c.Name, c.Path)).ToList();
    public StorageNode? CurrentNode => _crumbs.Count > 0 ? _crumbs[^1].Node : null;
    public string CurrentPath => _crumbs.Count > 0 ? _crumbs[^1].Path : _engine.Root;

    /// <summary>지금 폴더의 하위 폴더(큰 순서) + 작은 폴더 · 파일을 묶은 줄</summary>
    public IReadOnlyList<StorageDirRow> Rows
    {
        get
        {
            if (CurrentNode is not { } node) return [];
            var rows = new List<StorageDirRow>();
            foreach (var c in node.Children ?? [])
            {
                string p = System.IO.Path.Combine(CurrentPath, c.Name);
                var (cat, _, note) = Locate(p);
                rows.Add(new StorageDirRow(c.Name, p, c.Bytes, c.Files, cat, c.Denied ? "읽지 못한 폴더(관리자 권한 필요) · 크기 모름" : Hint(p, c, note), c.Denied, c, false));
            }
            if (node.OwnBytes > 0)
            {
                var (cat, _, _) = Locate(CurrentPath);
                bool root = node == _scan?.Tree;
                rows.Add(new StorageDirRow(root ? "드라이브 바로 아래 파일" : "작은 폴더 · 바로 아래 파일", CurrentPath, node.OwnBytes, 0, cat,
                    root ? "pagefile.sys · hiberfil.sys 같은 시스템 파일 포함" : "1 MB보다 작은 폴더와 이 폴더의 파일을 묶었어요", false, null, true));
            }
            rows.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            return rows;
        }
    }

    public StorageDirRow? Selected => Rows.FirstOrDefault(r => !r.IsRest && string.Equals(r.Path, _selectedPath, StringComparison.OrdinalIgnoreCase))
        ?? Rows.FirstOrDefault(r => !r.IsRest);

    /// <summary>오른쪽 상세 안내(Sweeply가 지우지 않는 폴더면 '어디서 줄이는지')</summary>
    public string? SelectedGuide => Selected is { } s ? Guide(s) : null;

    public string? SelectedCategoryLine => Selected is { } s ? $"{s.Category.Title()} · {Locate(s.Path).Group}" : null;

    public string SelectedShare(StorageDirRow r) => UsedBytes > 0 ? $"{RootLabel} 사용량의 {100.0 * r.Bytes / UsedBytes:0}%" : "";

    /// <summary>가장 큰 하위 폴더</summary>
    public string? BiggestChild(StorageDirRow r) => r.Node?.Children?.FirstOrDefault() is { } c ? $"{c.Name} · {Sizes.Format(c.Bytes)}" : null;

    public static string Ago(DateTimeOffset? t, DateTimeOffset now)
    {
        if (t is not { } v) return "—";
        var d = now - v;
        return d.TotalDays switch
        {
            < 1 => "오늘",
            < 2 => "어제",
            < 7 => $"{(int)d.TotalDays}일 전",
            < 31 => $"{(int)(d.TotalDays / 7)}주 전",
            < 365 => $"{(int)(d.TotalDays / 30)}달 전",
            _ => $"{(int)(d.TotalDays / 365)}년 전",
        };
    }

    public DateTimeOffset Now => _now();

    /// <summary>드릴 시작. 경로가 없으면 드라이브 루트, 있으면 그 폴더까지 따라 들어간다(캐시 트리에서).</summary>
    public void Drill(string? path = null)
    {
        if (_scan is null) return;
        _drilling = true;
        _crumbs.Clear();
        _crumbs.Add((RootLabel, _engine.Root, _scan.Tree));
        if (path is not null && PathSyntax.TryNormalize(path, out var n, out _) && PathSyntax.IsStrictlyUnder(n, _engine.Root))
        {
            foreach (var part in n[_engine.Root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = _crumbs[^1].Node.Child(part);
                if (next?.Children is not { Count: > 0 }) { _selectedPath = System.IO.Path.Combine(_crumbs[^1].Path, part); break; }
                _crumbs.Add((part, System.IO.Path.Combine(_crumbs[^1].Path, part), next));
            }
        }
        RaiseDrill();
    }

    private void RestoreDrill()
    {
        string path = CurrentPath;
        Drill(path == _engine.Root ? null : path);
    }

    /// <summary>하위 폴더로 들어간다(하위 폴더가 없으면 고르기만)</summary>
    public void Enter(StorageDirRow row)
    {
        if (row.IsRest) return;
        if (row.CanEnter)
        {
            _crumbs.Add((row.Name, row.Path, row.Node!));
            _selectedPath = null;
        }
        else _selectedPath = row.Path;
        RaiseDrill();
    }

    public void Select(StorageDirRow row)
    {
        if (row.IsRest) return;
        _selectedPath = row.Path;
        RaiseDrill();
    }

    /// <summary>빵부스러기의 n번째(0 = 드라이브)로</summary>
    public void GoToCrumb(int index)
    {
        if (index < 0 || index >= _crumbs.Count) return;
        string? child = index + 1 < _crumbs.Count ? _crumbs[index + 1].Path : null;
        _crumbs.RemoveRange(index + 1, _crumbs.Count - index - 1);
        _selectedPath = child;
        RaiseDrill();
    }

    public void BackToCategories()
    {
        _drilling = false;
        RaiseDrill();
    }

    private void RaiseDrill()
    {
        Raise(nameof(IsDrilling));
        Raise(nameof(Breadcrumb));
        Raise(nameof(Rows));
        Raise(nameof(Selected));
    }

    private (StorageCategory Category, string Group, string? Note) Locate(string path) =>
        _report?.Context is { } ctx ? StorageClassifier.Locate(ctx, path) : (StorageCategory.userFiles, System.IO.Path.GetFileName(path), null);

    private static string Hint(string path, StorageNode node, string? note)
    {
        string name = System.IO.Path.GetFileName(path);
        if (StorageClassifier.DevFolders.TryGetValue(name, out var dev)) return dev.Detail;
        string? known = name.ToUpperInvariant() switch
        {
            "APPDATA" => "앱 설정 · 캐시 · 로컬 데이터",
            "DOWNLOADS" => "내려받은 파일",
            "DOCUMENTS" => "문서",
            "PICTURES" => "사진",
            "VIDEOS" => "동영상",
            "DESKTOP" => "바탕 화면",
            "NODE_MODULES" => "프로젝트 의존성(npm install로 다시 받아요)",
            _ => null,
        };
        if (known is not null) return known;
        var top = (node.Children ?? []).Take(3).Select(c => c.Name).ToList();
        string files = node.Files > 0 ? $"파일 {node.Files:N0}개" : "";
        return note is not null && !note.Contains('\\') ? note : top.Count > 0 ? string.Join(" · ", top) + (node.Children!.Count > 3 ? " …" : "") : files;
    }

    /// <summary>폴더별 안내: 어디서 줄이는지(이 화면은 지우지 않는다)</summary>
    internal string Guide(StorageDirRow r)
    {
        string name = System.IO.Path.GetFileName(r.Path);
        if (r.Denied) return "Windows나 다른 사용자가 쓰는 폴더라 읽을 수 없어요. 크기는 '알 수 없음'에 들어가요.";
        return name.ToLowerInvariant() switch
        {
            ".android" => "Sweeply가 지우지 않는 폴더예요. 가상 기기는 Android Studio › Device Manager에서 안 쓰는 기기를 지우면 함께 줄어요.",
            ".gradle" => "Sweeply가 지우지 않는 폴더예요. Gradle 캐시는 지워도 다시 받아요 — 스마트 스캔의 '개발 도구 캐시'에서 고를 수 있어요.",
            "node_modules" => "Sweeply가 지우지 않는 폴더예요. 안 쓰는 프로젝트라면 프로젝트 폴더째 정리하고, 필요할 때 npm install로 다시 받아요.",
            "winsxs" => "Windows 구성 요소 저장소예요. 직접 지우면 안 되고, 설정 › 시스템 › 저장소 › 임시 파일의 'Windows 업데이트 정리'로 줄여요.",
            "appdata" => "앱마다 설정 · 로그인 정보가 들어 있어요. 안전한 캐시만 스마트 스캔이 골라 줘요.",
            "downloads" => "큰 파일 찾기에서 오래된 큰 파일을 골라 휴지통으로 옮길 수 있어요.",
            "windowsapps" => "Microsoft Store 앱이에요. 앱 제거에서 지워요.",
            _ => r.Category switch
            {
                StorageCategory.apps => "설치된 앱이에요. 폴더를 직접 지우지 말고 앱 제거에서 지워요.",
                StorageCategory.system => "Windows 파일이에요. 직접 지우지 말고 설정 › 시스템 › 저장소를 쓰세요.",
                StorageCategory.devTools => "Sweeply가 지우지 않는 개발 도구 폴더예요. 그 도구 안에서 정리하세요.",
                StorageCategory.appData => "앱 데이터예요. 안전한 캐시만 스마트 스캔이 골라 줘요.",
                _ => "이 화면은 읽기만 해요. 지우려면 큰 파일 찾기나 탐색기를 쓰세요.",
            },
        };
    }

    public void CopyPath(StorageDirRow r) => CopyText(r.Path);
}
