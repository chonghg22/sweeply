using System.Windows.Input;

namespace Sweeply.Ui.Uninstall;

/// <summary>확인 창이 떠 있을 때 무시할 키. 본 창의 확인 창과 앱 제거 화면의 확인 창이 같은 규칙을 쓴다.</summary>
public static class DialogKeys
{
    /// <summary>확인 창이 뜬 뒤 이 시간 안의 Enter · Space는 무시한다(창을 연 키가 그대로 확인 창의 단추를 누르지 않게)</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(400);

    /// <summary>길게 눌러 되풀이되는 Enter · Space와 창이 뜬 직후의 Enter · Space</summary>
    public static bool ShouldSwallow(Key key, bool isRepeat, TimeSpan sinceOpened) =>
        key is Key.Enter or Key.Space && (isRepeat || sinceOpened < Grace);
}
