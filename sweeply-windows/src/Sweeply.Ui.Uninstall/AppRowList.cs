using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static Sweeply.Ui.Uninstall.Ui;

namespace Sweeply.Ui.Uninstall;

/// <summary>
/// 앱 목록 줄들. 모양은 그대로(Border)이고 키보드 · 화면 읽기만 목록처럼 동작한다:
/// Tab으로 고른 줄에 한 번 들어오고, ↑ ↓ Home End로 옮기며 고르고, Enter · Space로 고른다. 자동화에는 목록 · 목록 항목으로 보인다.
/// </summary>
internal sealed class AppRowList : StackPanel
{
    public IEnumerable<AppRow> Rows => Children.OfType<AppRow>();

    /// <summary>고른 줄 표시만 바꾼다. Tab이 멈추는 줄은 하나(고른 줄, 없으면 첫 줄)다.</summary>
    public void ShowSelected(string? id)
    {
        var rows = Rows.ToList();
        var tabStop = rows.FirstOrDefault(r => r.Id == id) ?? rows.FirstOrDefault();
        foreach (var r in rows)
        {
            r.SetSelected(r.Id == id);
            KeyboardNavigation.SetIsTabStop(r, r == tabStop);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not AppRow row) return;
        var rows = Rows.ToList();
        int i = rows.IndexOf(row);
        if (i < 0) return;
        int to = e.Key switch
        {
            Key.Down => Math.Min(i + 1, rows.Count - 1),
            Key.Up => Math.Max(i - 1, 0),
            Key.Home => 0,
            Key.End => rows.Count - 1,
            Key.Enter or Key.Space => i,
            _ => -1,
        };
        if (to < 0) return;
        e.Handled = true;
        rows[to].Focus();
        rows[to].Pick();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(AppRowList owner) : FrameworkElementAutomationPeer(owner), ISelectionProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;
        protected override string GetClassNameCore() => nameof(AppRowList);
        protected override string GetNameCore() => "앱 목록";
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
        public override object? GetPattern(PatternInterface p) => p == PatternInterface.Selection ? this : base.GetPattern(p);
        public bool CanSelectMultiple => false;
        public bool IsSelectionRequired => false;
        public IRawElementProviderSimple[] GetSelection() =>
            [.. ((AppRowList)Owner).Rows.Where(r => r.IsSelected).Select(r => ProviderFromPeer(CreatePeerForElement(r)))];
    }
}

/// <summary>앱 목록 한 줄. 초점 테두리는 키보드로 옮길 때만 보인다(WPF 기본 FocusVisualStyle).</summary>
internal sealed class AppRow : Border
{
    private readonly Action _pick;

    public AppRow(string id, Action pick)
    {
        Id = id;
        _pick = pick;
        Focusable = true;
        Background = Brushes.Transparent;
        MouseLeftButtonUp += (_, _) => { Focus(); Pick(); };
        Loaded += (_, _) => { if (IsSelected) BringIntoView(); };
    }

    public string Id { get; }
    public bool IsSelected { get; private set; }
    public void Pick() => _pick();

    public void SetSelected(bool on)
    {
        if (on == IsSelected) return;
        IsSelected = on;
        if (!on) { Background = Brushes.Transparent; return; }
        this.Bg("SubtleFillColorSecondaryBrush");
        if (IsLoaded) BringIntoView();
        if (AutomationPeer.ListenerExists(AutomationEvents.SelectionItemPatternOnElementSelected))
            UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(AppRow owner) : FrameworkElementAutomationPeer(owner), ISelectionItemProvider
    {
        private AppRow Row => (AppRow)Owner;
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
        protected override string GetClassNameCore() => nameof(AppRow);
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
        public override object? GetPattern(PatternInterface p) => p == PatternInterface.SelectionItem ? this : base.GetPattern(p);
        public bool IsSelected => Row.IsSelected;
        public IRawElementProviderSimple? SelectionContainer =>
            VisualTreeHelper.GetParent(Row) is AppRowList list ? ProviderFromPeer(CreatePeerForElement(list)) : null;
        public void Select() => Row.Dispatcher.BeginInvoke(Row.Pick);
        public void AddToSelection() => Select();
        public void RemoveFromSelection() => throw new InvalidOperationException("한 번에 하나만 고를 수 있어요");
    }
}
