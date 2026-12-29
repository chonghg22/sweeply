using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using Sweeply.App.ViewModels;
using Sweeply.App.Views;
using Sweeply.Core;
using Sweeply.Core.Tests;
using Sweeply.TestKit;
using Sweeply.Ui.Uninstall;

namespace Sweeply.App.Tests;

public class ZeroByteJunkTests
{
    [Fact]
    public void CategoriesHiddenForBeingEmptyNeverEnterThePlan()
    {
        using var p = new FakeProfile();
        string target = Path.Combine(p.P("Documents"), "real");
        p.Write(Path.Combine(target, "a.txt"));
        FakeApp.Junction(p.Local(@"D3DSCache\link"), target); // 크기 0: 결과 화면에서 숨는 분류
        p.Write(p.Local(@"CrashDumps\x.dmp"));
        var vm = new SmartScanViewModel(new FakeEngine(), new FakeConfirm(true));
        vm.Load(new JunkScanner(p.Locations).Scan());
        Assert.Contains(vm.Categories, c => c.Category == JunkCategory.shaderCache && c.TotalBytes == 0);
        Assert.Equal(vm.Categories.Where(c => c.TotalBytes > 0 && c.IsOn).Select(c => c.Category), vm.BuildPlan().Rows.Select(r => r.Category));
        Assert.DoesNotContain(vm.BuildPlan().Rows, r => r.Category == JunkCategory.shaderCache);
    }
}

/// <summary>확인 창: 기본 단추는 취소, 키를 길게 눌러 승인되지 않음, 뒤 화면은 막힘(<see cref="UiSmokeTests"/>의 창 흐름 안에서 돈다).</summary>
public partial class UiSmokeTests
{
    private static async Task ConfirmDialogsNeedADeliberateYes()
    {
        await HeldEnterNeverApprovesTheUninstallPage();
        await PageBehindTheUninstallDialogIsBlocked();
        await CancellingReturnsFocusToTheButtonThatAsked();
        await DefaultButtonIsCancel();
    }

    private static async Task<(FakeApp App, UninstallViewModel Vm, Window Window)> OpenLeftovers()
    {
        var app = new FakeApp(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(app.Roots.UserSoftware + @"\Microsoft\Windows\CurrentVersion\Uninstall\" + FakeApp.SyncProductCode);
        var vm = new UninstallViewModel(new LeftoverEngine(app));
        await vm.RefreshAsync();
        vm.Select(vm.Apps.Single(a => a.ProductCode == FakeApp.ProductCode));
        vm.AskUninstall();
        await vm.StartUninstallAsync();
        var w = Show(new AppsUninstallPage(vm));
        await Settle(w);
        return (app, vm, w);
    }

    private static Button Named(DependencyObject root, string prefix) => Find<Button>(root)
        .Last(b => b.IsVisible && UIElementAutomationPeer.CreatePeerForElement(b).GetName().StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>키 누름 하나(실제 입력처럼 Preview 다음에 본 이벤트)</summary>
    private static void Press(UIElement target, Key key, bool repeat)
    {
        foreach (var routed in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
        {
            if (PresentationSource.FromVisual(target) is not { } source) return; // 이미 화면에서 사라진 단추
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = routed };
            typeof(KeyEventArgs).GetMethod("SetRepeat", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(e, [repeat]);
            target.RaiseEvent(e);
            if (e.Handled) return;
        }
    }

    private static async Task HeldEnterNeverApprovesTheUninstallPage()
    {
        var (app, vm, w) = await OpenLeftovers();
        using var _ = app;
        Press(Named(w, "정리하기"), Key.Enter, repeat: false);
        await Settle(w);
        Assert.Equal(UninstallViewModel.Dialog.ConfirmClean, vm.OpenDialog);
        // 창을 연 Enter를 계속 누르고 있어도, 어느 단추에 있든 승인도 취소도 되지 않는다
        var ok = Named(w, "정리하기");
        var cancel = Named(w, "취소");
        foreach (var button in new[] { ok, cancel })
        {
            Press(button, Key.Enter, repeat: false); // 뜬 직후
            Press(button, Key.Enter, repeat: true);
        }
        await Task.Delay(500, CancellationToken.None);
        for (int i = 0; i < 5; i++) Press(ok, Key.Enter, repeat: true); // 0.4초가 지나도 되풀이 입력은 무시
        await Settle(w);
        Assert.Equal(UninstallStage.Leftovers, vm.Stage);
        Assert.Equal(UninstallViewModel.Dialog.ConfirmClean, vm.OpenDialog);
        Assert.False(ok.IsDefault);
        Assert.True(cancel.IsDefault && cancel.IsCancel);
        Press(ok, Key.Enter, repeat: false); // 일부러 '정리하기'로 가서 새로 누르면 정리한다
        await Until(() => vm.Stage == UninstallStage.Done);
        w.Close();
    }

    private static async Task PageBehindTheUninstallDialogIsBlocked()
    {
        var (app, vm, w) = await OpenLeftovers();
        using var _ = app;
        var child = vm.Scan!.Items.Single(i => i.Location == app.Local(@"Lumen Labs\Lumen Notes"));
        await UiaToggle(w, child.Display);
        vm.AskClean();
        await Settle(w);
        var peer = (IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(Named(w, "다시 찾기")).GetPattern(PatternInterface.Invoke);
        Assert.Throws<ElementNotEnabledException>(peer.Invoke);
        Assert.False(Box(w, child.Display).IsEnabled);
        Assert.False(Box(w, child.Display).Focus());
        // 확인 창에서 정리할 항목 이름을 모두 읽을 수 있다
        var names = Find<TextBlock>(w).Select(AutomationProperties.GetHelpText).Where(t => t.Length > 0).SelectMany(t => t.Split('\n')).ToList();
        Assert.Equal(vm.SelectedItems.Select(i => i.Display).Order(), names.Order());
        Assert.DoesNotContain(child.Display, names);

        vm.CloseDialog();
        await Settle(w);
        Assert.True(Box(w, child.Display).IsEnabled);
        vm.AskClean();
        await vm.ConfirmCleanAsync();
        Assert.True(Directory.Exists(child.Location));
        w.Close();
    }

    private static async Task CancellingReturnsFocusToTheButtonThatAsked()
    {
        var (app, vm, w) = await OpenLeftovers();
        using var _ = app;
        w.Activate();
        var go = Named(w, "정리하기");
        go.Focus();
        // 다른 창이 앞에 있어 키보드 초점을 받지 못하는 환경에서는 볼 수 없다
        if (Keyboard.FocusedElement == go)
        {
            Press(go, Key.Enter, repeat: false);
            await Settle(w);
            Assert.Equal("취소", ((Button)Keyboard.FocusedElement).Content);
            vm.CloseDialog();
            await Settle(w);
            Assert.Same(Named(w, "정리하기"), Keyboard.FocusedElement);
        }
        w.Close();
    }

    private static async Task DefaultButtonIsCancel()
    {
        var file = new LargeFile { Id = "a", Name = "a.iso", Path = @"C:\a.iso", Size = 1 };
        foreach (var (dialog, yes) in new (UserControl, string)[]
                 {
                     (new CleanConfirmDialog(new CleanPlan([], new HashSet<string>(), []), _ => { }), "정리하기"),
                     (new TrashConfirmDialog(new TrashPlan([file], new HashSet<string> { "a" }), _ => { }), "휴지통으로 이동"),
                 })
        {
            var w = Show(dialog);
            await Settle(w);
            Assert.True(Named(w, "취소").IsDefault);
            Assert.False(Named(w, yes).IsDefault);
            w.Close();
        }
    }
}
