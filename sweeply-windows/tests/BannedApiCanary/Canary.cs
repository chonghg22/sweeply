namespace BannedApiCanary;

// 일부러 금지 API를 부른다. CI는 아래 호출마다 RS0030이 나는지 확인한다.
public static class Canary
{
    public static void Delete(string path) => System.IO.File.Delete(path);
    public static void DeleteTree(string path) => System.IO.Directory.Delete(path, true);
    public static object WinRtDelete(Windows.Storage.StorageFile f) => f.DeleteAsync();
    public static object WinRtFolderDelete(Windows.Storage.StorageFolder f) => f.DeleteAsync();
    public static void RegistryDelete(Microsoft.Win32.RegistryKey k) => k.DeleteSubKeyTree("x");
    public static void RegistryWrite(Microsoft.Win32.RegistryKey k) => k.SetValue("x", 1);
    public static object RemovePackage(Windows.Management.Deployment.PackageManager pm) => pm.RemovePackageAsync("x");
}
