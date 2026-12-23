using Sweeply.App.Services;
using Sweeply.App.Shell;
using Sweeply.Core;
using Sweeply.Ui.Uninstall;

namespace Sweeply.App.Tests;

/// <summary>앱 제거 정렬은 settings.json에 기억된다(다른 설정은 그대로).</summary>
public class AppSortSettingsTests
{
    private static AppServices Services(ISettingsStore store) => new()
    {
        Engine = new FakeEngine(), Confirm = new FakeConfirm(false), Links = new NoLinks(), SettingsStore = store,
        Updates = new FakeUpdates(null), Uninstall = UninstallEngine.CreateForUser(LeftoverEnvironment.Current),
    };

    [Fact]
    public void ChosenSortIsSavedAndRestored()
    {
        var store = new MemorySettings { Value = new AppSettings { Theme = ThemeChoice.Dark, UpdateCheckEnabled = true } };
        var vm = Services(store).AppRemoval;
        Assert.Equal(AppSortKey.Name, vm.SortKey);
        vm.SetSort(AppSortKey.Size, true);
        Assert.Equal(AppSortKey.Size, store.Value.AppSort);
        Assert.True(store.Value.AppSortDescending);
        Assert.Equal(ThemeChoice.Dark, store.Value.Theme);
        Assert.True(store.Value.UpdateCheckEnabled);

        var again = Services(store).AppRemoval;
        Assert.Equal(AppSortKey.Size, again.SortKey);
        Assert.True(again.SortDescending);
    }

    [Fact]
    public void SortRoundTripsThroughTheJsonFile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sweeply-tests-settings-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new JsonSettingsStore(Path.Combine(dir, "settings.json"));
            store.Save(new AppSettings { AppSort = AppSortKey.InstallDate, AppSortDescending = true });
            Assert.Contains("\"InstallDate\"", File.ReadAllText(Path.Combine(dir, "settings.json")));
            var loaded = store.Load();
            Assert.Equal(AppSortKey.InstallDate, loaded.AppSort);
            Assert.True(loaded.AppSortDescending);
            // 예전 설정 파일(정렬 없음)은 이름 오름
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"Theme\":\"Light\"}");
            Assert.Equal(AppSortKey.Name, store.Load().AppSort);
            Assert.False(store.Load().AppSortDescending);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
