using System.ComponentModel;
using Sweeply.App.Services;

namespace Sweeply.App.ViewModels;

/// <summary>
/// 홈(라이트 = 초안 A 히어로 + 컬러 타일, 다크 = 초안 B 게이지 + 도구 카드)이 함께 쓰는 뷰모델.
/// 스마트 스캔 뷰모델의 결과를 그대로 보여 주고, 디스크 공간만 따로 읽는다. 정리는 스마트 스캔 뷰모델의
/// <see cref="SmartScanViewModel.RequestCleanAsync"/>(확인 창을 거친다)로만 한다.
/// </summary>
public sealed class HomeViewModel : Observable
{
    private readonly IDiskInfo _disk;
    private readonly Func<DateTimeOffset> _now;

    public HomeViewModel(SmartScanViewModel scan, IDiskInfo disk, Func<DateTimeOffset>? now = null)
    {
        Scan = scan;
        _disk = disk;
        _now = now ?? (() => DateTimeOffset.Now);
        Disk = disk.Read();
        scan.PropertyChanged += OnScanChanged;
    }

    public SmartScanViewModel Scan { get; }
    public DiskSnapshot? Disk { get; private set; }

    public PageState State => Scan.State;
    public bool HasResults => State == PageState.Results;
    public long CleanableBytes => HasResults ? Scan.SelectedBytes : 0;
    public int CleanableCount => HasResults ? Scan.SelectedCount : 0;
    public bool CanClean => Scan.CanClean;

    /// <summary>디스크를 85% 넘게 썼다(게이지 · 막대를 주황으로)</summary>
    public bool DiskTight => Disk is { UsedPercent: >= 85 };

    public string DiskLevel => Disk?.UsedPercent switch
    {
        null => "",
        >= 90 => "거의 찼어요",
        >= 75 => "조금 찼어요",
        _ => "넉넉해요",
    };

    /// <summary>초안 A 제목</summary>
    public string Headline => State switch
    {
        PageState.Idle or PageState.Scanning => "PC를 살펴보고 있어요",
        PageState.Working => "정리하고 있어요",
        PageState.Done => "정리를 마쳤어요",
        PageState.Empty => "PC가 깨끗해요",
        PageState.Failed => "스캔하지 못했어요",
        _ => DiskTight || CleanableBytes >= Sizes.GiB ? "PC가 조금 무거워졌어요" : "PC가 가벼운 편이에요",
    };

    /// <summary>제목 아래 한 줄: 언제 스캔했는지 + 스캔은 지우지 않는다</summary>
    public string ScanLine
    {
        get
        {
            const string safe = "스캔은 아무것도 지우지 않아요";
            if (State is PageState.Idle or PageState.Scanning) return $"스캔하고 있어요 · {safe}";
            if (Scan.ScannedAt is not { } at) return safe;
            var local = at.ToLocalTime();
            string day = local.Date == _now().ToLocalTime().Date ? "오늘 " : $"{local:M월 d일} ";
            return $"{day}{local:HH:mm}에 스캔했어요 · {safe}";
        }
    }

    /// <summary>B 제목 아래 줄</summary>
    public string ScanLineShort
    {
        get
        {
            const string safe = "스캔은 아무것도 지우지 않아요";
            if (State is PageState.Idle or PageState.Scanning) return $"스캔하고 있어요 · {safe}";
            if (Scan.ScannedAt is not { } at) return safe;
            var local = at.ToLocalTime();
            string day = local.Date == _now().ToLocalTime().Date ? "오늘 " : $"{local:M월 d일} ";
            return $"마지막 스캔 {day}{local:HH:mm} · {safe}";
        }
    }

    /// <summary>히어로 위 작은 글자</summary>
    public string HeroLabel => State switch
    {
        PageState.Idle or PageState.Scanning => "비울 수 있는 것을 찾고 있어요",
        PageState.Working => "정리하고 있어요",
        PageState.Done => "방금 비웠어요",
        PageState.Empty => "지금 비울 것이 없어요",
        PageState.Failed => "스캔하지 못했어요",
        _ => Scan.HasCautionSelected ? "고른 항목을 비울 수 있어요" : "지금 비울 수 있어요",
    };

    /// <summary>히어로 큰 글자</summary>
    public string HeroValue => State switch
    {
        PageState.Results => Sizes.Format(CleanableBytes),
        PageState.Done => Sizes.Format(Scan.Outcome?.FreedBytes ?? 0),
        PageState.Empty => "0 B",
        PageState.Failed => "—",
        _ => "…",
    };

    public string HeroDetail => State switch
    {
        PageState.Idle or PageState.Scanning => "임시 파일 · 캐시 · 휴지통의 크기를 재고 있어요. 아무것도 지우지 않아요.",
        PageState.Working => $"고른 항목 {Scan.SelectedCount}개 · 사용 중인 파일은 건너뛰어요",
        PageState.Done => Scan.Outcome is { } o ? $"항목 {o.ProcessedCount:N0}개를 지웠어요 · 건너뛴 것 {o.Skipped.Count:N0}개" : "",
        PageState.Empty => "임시 파일 · 캐시가 거의 없어요. 며칠 뒤에 다시 스캔해 보세요.",
        PageState.Failed => Scan.Error ?? "알 수 없는 오류",
        _ => CleanableCount == 0 ? "고른 항목이 없어요 · 스마트 스캔에서 골라 주세요"
            : Scan.HasCautionSelected ? $"고른 항목 {CleanableCount}개 · 주의 항목이 들어 있어요"
            : $"안전한 항목 {CleanableCount}개 · 지워도 저절로 다시 만들어지는 것만 골랐어요",
    };

    /// <summary>정리하면 남는 공간(결과가 있을 때만)</summary>
    public long? FreeAfterClean => Disk is { } d && HasResults ? d.FreeBytes + CleanableBytes : null;

    /// <summary>디스크 공간을 다시 읽는다(정리 · 휴지통 이동 뒤, 홈을 다시 열 때)</summary>
    public void Refresh()
    {
        Disk = _disk.Read();
        RaiseAll();
    }

    private void OnScanChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "" or nameof(SmartScanViewModel.State) && Scan.State is PageState.Done or PageState.Results or PageState.Empty)
            Disk = _disk.Read();
        RaiseAll();
    }
}
