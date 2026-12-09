using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Sweeply.App.ViewModels;

/// <summary>INotifyPropertyChanged 바탕. 뷰모델은 WPF 형식을 쓰지 않는다(시험에서 창 없이 돈다).</summary>
public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name!);
        return true;
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>모든 속성이 바뀌었다고 알린다(바인딩 전체 새로 고침)</summary>
    protected void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>왼쪽 탐색 항목 오른쪽의 작은 글자(예: 스마트 스캔의 비울 수 있는 양)</summary>
public interface INavBadge : INotifyPropertyChanged
{
    string? Badge { get; }
}

public static class Sizes
{
    private const double KB = 1024, MB = KB * 1024, GB = MB * 1024, TB = GB * 1024;

    /// <summary>탐색기와 같은 1024 단위(예: 6.6 GB, 612 MB)</summary>
    public static string Format(long bytes) => bytes switch
    {
        >= (long)TB => $"{bytes / TB:0.0} TB",
        >= (long)GB => $"{bytes / GB:0.0} GB",
        >= (long)MB => $"{bytes / MB:0} MB",
        >= (long)KB => $"{bytes / KB:0} KB",
        _ => $"{bytes} B",
    };

    public const long MiB = 1024L * 1024;
    public const long GiB = MiB * 1024;
}
