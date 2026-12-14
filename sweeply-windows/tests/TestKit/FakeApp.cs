using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Sweeply.Core;

namespace Sweeply.TestKit;

/// <summary>
/// 가짜 앱 "Lumen Notes"(게시자 Lumen Labs)를 임시 폴더의 가짜 프로필과 <c>HKCU\Software\SweeplyTests\&lt;id&gt;</c> 아래 시험 키에 "설치"한다.
/// 실제 프로필 · 실제 Software 키는 건드리지 않는다. 시험과 화면 미리보기가 같이 쓴다.
/// <list type="bullet">
/// <item>정확히 일치: <c>%APPDATA%\Lumen Labs\Lumen Notes</c>, <c>%LOCALAPPDATA%\Lumen Labs\Lumen Notes</c>(게시자 폴더도 이 앱 것만),
///   <c>%LOCALAPPDATA%\Programs\Lumen Notes</c>(설치 폴더, 제거 뒤 plugins가 남음), <c>LocalLow\Lumen Labs\Lumen Notes</c>,
///   <c>%TEMP%\LumenNotes-Setup-{제품 코드}</c>, 시작 메뉴 · 바탕 화면 바로가기, <c>Software\Lumen Labs\Lumen Notes</c>, <c>Classes\lumennotes</c>.</item>
/// <item>이름만 비슷: <c>%LOCALAPPDATA%\LumenUpdater</c>, <c>Software\LumenNotesCrashReporter</c>.</item>
/// <item>함께 쓰는 곳: <c>%APPDATA%\Lumen Labs</c>(같은 게시자의 Lumen Sync가 설치돼 있음), <c>Software\Lumen Labs</c>.</item>
/// <item>다른 앱: Lumen Sync(같은 게시자, 아직 설치됨) — 그 폴더 · 키는 절대 후보가 되면 안 된다.</item>
/// <item>관리자 영역(가짜): <c>Program Files\Lumen Notes</c>, <c>ProgramData\Lumen Labs\Lumen Notes</c>, 모든 사용자 <c>Software\Lumen Labs\Lumen Notes</c>.</item>
/// <item>함정: 앱 데이터 폴더 안의 정션 → 바깥 폴더(따라가면 안 됨), 바깥 표식 파일 · 문서 폴더 표식.</item>
/// </list>
/// </summary>
public sealed class FakeApp : IDisposable
{
    public const string DisplayName = "Lumen Notes 4.2.1";
    public const string Publisher = "Lumen Labs, Inc.";
    public const string ProductCode = "{7A3C0D52-1B9E-4F7A-9C11-5E3D2A6BE21F}";
    public const string SyncProductCode = "{0B5E8E1C-2F3D-4A6B-8C7D-9E0F1A2B3C4D}";

    public string Base { get; }
    public string Profile { get; }
    public string Outside { get; }
    public string ProgramFiles { get; }
    public string ProgramData { get; }
    public string RegRoot { get; }
    public string? MachineRegRoot { get; }
    public SoftwareRoots Roots { get; }
    public UserLocations Locations { get; }
    public LeftoverEnvironment Env { get; }
    public string InstallDir { get; }
    public string MainExe { get; }
    public string UninstallKey { get; }
    public string Local(string rel) => Path.Combine(Profile, "AppData", "Local", rel);
    public string Roaming(string rel) => Path.Combine(Profile, "AppData", "Roaming", rel);
    public string P(string rel) => Path.Combine(Profile, rel);

    /// <param name="uninstaller">가짜 제거 프로그램(Sweeply.FakeUninstaller.exe) 경로</param>
    /// <param name="uninstallArgs">더 붙일 인자(<c>--wait 5</c>, <c>--relaunch</c>, <c>--cancel</c>)</param>
    /// <param name="realHklm">모든 사용자 키를 실제 HKLM 아래 시험 키(<c>HKLM\SOFTWARE\SweeplyTests\…</c>)에 만든다(CI 관리자 러너 전용)</param>
    public FakeApp(string uninstaller, string uninstallArgs = "", bool realHklm = false)
    {
        string id = Guid.NewGuid().ToString("N")[..8];
        Base = Path.Combine(Path.GetTempPath(), "sweeply-tests-" + id);
        Profile = Dir("Users", "홍 길동 test");
        Outside = Dir("outside");
        ProgramFiles = Dir("Program Files");
        ProgramData = Dir("ProgramData");
        foreach (var d in new[] { @"AppData\Local\Temp", @"AppData\Roaming", @"AppData\LocalLow", "Documents", "Desktop", "Downloads", "OneDrive",
                     @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs" })
            Directory.CreateDirectory(Path.Combine(Profile, d));
        RegRoot = @"Software\SweeplyTests\" + id;
        MachineRegRoot = realHklm ? @"SOFTWARE\SweeplyTests\" + id : null;
        Roots = new SoftwareRoots
        {
            UserHive = RegistryHive.CurrentUser,
            UserSoftware = RegRoot + @"\Software",
            MachineHive = realHklm ? RegistryHive.LocalMachine : RegistryHive.CurrentUser,
            MachineSoftware = realHklm ? MachineRegRoot + @"\SOFTWARE" : RegRoot + @"\MachineSOFTWARE",
        };
        Locations = UserLocations.Fake(Profile);
        Env = LeftoverEnvironment.Create(Locations, Roots, ProgramFiles, null, ProgramData,
            Roaming(@"Microsoft\Windows\Start Menu\Programs"), Dir("CommonStartMenu"), P("Desktop"), Dir("PublicDesktop"));

        // ---- 파일 ----
        InstallDir = Local(@"Programs\Lumen Notes");
        MainExe = Write(Path.Combine(InstallDir, "Lumen Notes.exe"), new string('x', 4096));
        Write(Path.Combine(InstallDir, @"plugins\markdown.dll"), new string('p', 8192));
        Write(Roaming(@"Lumen Labs\Lumen Notes\settings.json"), "{\"theme\":\"dark\"}");
        Write(Roaming(@"Lumen Labs\Lumen Sync\sync.json"), "{}");               // 다른 앱(설치됨)
        Write(Roaming(@"Lumen Labs\Shared\license.dat"), "shared");               // 게시자 공용
        Write(Local(@"Lumen Labs\Lumen Notes\Cache\data_0"), new string('c', 20000));
        Write(Local(@"Lumen Labs\Lumen Notes\GPUCache\data_1"), new string('g', 3000));
        Write(P(@"AppData\LocalLow\Lumen Labs\Lumen Notes\log.txt"), "log");
        Write(Local($@"Temp\LumenNotes-Setup-{ProductCode.Trim('{', '}')}\setup.log"), "setup");
        Write(Local(@"LumenUpdater\updater.ini"), "u");                           // 이름만 비슷
        MakeShortcut(Roaming(@"Microsoft\Windows\Start Menu\Programs\Lumen Notes.lnk"), MainExe);
        MakeShortcut(P(@"Desktop\Lumen Notes.lnk"), MainExe);
        Write(P(@"Desktop\내 문서.txt"), "keep");                                  // 바탕 화면의 사용자 파일
        Write(P(@"Documents\keep.txt"), "keep");
        Write(P(@"OneDrive\Lumen Notes\note.md"), "cloud");                        // 동기화 폴더 — 절대 후보가 아님
        Write(Path.Combine(Outside, "marker.txt"), "outside");
        // 앱 캐시 폴더 안의 정션 → 바깥(따라가면 안 된다)
        Junction(Local(@"Lumen Labs\Lumen Notes\Library"), Outside);
        // 관리자 영역(가짜)
        Write(Path.Combine(ProgramFiles, @"Lumen Notes\plugins\spell.dll"), new string('s', 6000));
        Write(Path.Combine(ProgramData, @"Lumen Labs\Lumen Notes\machine.dat"), "m");
        // 다른 앱 Lumen Sync 설치 폴더
        Write(Local(@"Programs\Lumen Sync\Lumen Sync.exe"), "sync");

        // ---- 레지스트리 ----
        UninstallKey = Roots.UserSoftware + @"\Microsoft\Windows\CurrentVersion\Uninstall\" + ProductCode;
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", DisplayName);
            k.SetValue("DisplayVersion", "4.2.1");
            k.SetValue("Publisher", Publisher);
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("EstimatedSize", 574 * 1024, RegistryValueKind.DWord);
            k.SetValue("InstallDate", "20250302");
            k.SetValue("UninstallString", $"\"{uninstaller}\" --key \"{UninstallKey}\" --main \"{MainExe}\" {uninstallArgs}".Trim());
        }
        using (var k = Registry.CurrentUser.CreateSubKey(Roots.UserSoftware + @"\Microsoft\Windows\CurrentVersion\Uninstall\" + SyncProductCode))
        {
            k.SetValue("DisplayName", "Lumen Sync");
            k.SetValue("Publisher", Publisher);
            k.SetValue("InstallLocation", Local(@"Programs\Lumen Sync"));
            k.SetValue("UninstallString", $"\"{Local(@"Programs\Lumen Sync\Lumen Sync.exe")}\" --uninstall");
        }
        using (var k = Registry.CurrentUser.CreateSubKey(Roots.UserSoftware + @"\Lumen Labs\Lumen Notes"))
        {
            k.SetValue("Theme", "dark");
            k.SetValue("WindowSize", new byte[] { 1, 2, 3, 4, 250 }, RegistryValueKind.Binary);
            k.SetValue("Launches", 42, RegistryValueKind.DWord);
            k.SetValue("Big", 1L << 40, RegistryValueKind.QWord);
            k.SetValue("Paths", new[] { "a", "b \"quoted\" \\ back" }, RegistryValueKind.MultiString);
            k.SetValue("Home", "%USERPROFILE%\\notes", RegistryValueKind.ExpandString);
            k.SetValue("", "기본값 한글");
            using var r = k.CreateSubKey(@"Recent\Files");
            r.SetValue("0", @"C:\notes\a.md");
        }
        using (var k = Registry.CurrentUser.CreateSubKey(Roots.UserSoftware + @"\Lumen Labs\Lumen Sync")) k.SetValue("Account", "me");
        using (var k = Registry.CurrentUser.CreateSubKey(Roots.UserSoftware + @"\LumenNotesCrashReporter")) k.SetValue("Enabled", 1);
        using (var k = Registry.CurrentUser.CreateSubKey(Roots.UserSoftware + @"\Classes\lumennotes\shell\open\command"))
            k.SetValue("", $"\"{MainExe}\" \"%1\"");
        using (var k = Registry.CurrentUser.CreateSubKey(Roots.UserSoftware + @"\Microsoft\Windows\CurrentVersion\Run")) k.SetValue("Keep", "x");
        var machineHive = realHklm ? Registry.LocalMachine : Registry.CurrentUser;
        using (var k = machineHive.CreateSubKey(Roots.MachineSoftware + @"\Lumen Labs\Lumen Notes")) k.SetValue("InstallDir", Path.Combine(ProgramFiles, "Lumen Notes"));
        using (var k = machineHive.CreateSubKey(Roots.MachineSoftware + @"\Microsoft\Windows\NT")) k.SetValue("Keep", "x");
    }

    public AppEntry Entry() => AppInventory.Scan(Roots, includeMsix: false).Apps.Single(a => a.ProductCode == ProductCode);

    // ---- 모든 사용자 설치 가짜 앱(가짜 HKLM 뿌리 = HKCU\Software\SweeplyTests\<id>\MachineSOFTWARE) ----

    public const string StudioName = "Lumen Studio 2.0";
    public const string StudioCode = "{5C2B7E40-3D1A-4E8B-9F21-7A6C5D4E3B2A}";
    public string? StudioInstallDir { get; private set; }
    public string? StudioExe { get; private set; }
    /// <summary>가짜 HKLM의 Uninstall 키(HKCU 아래 시험 키 경로)</summary>
    public string? StudioUninstallKey { get; private set; }

    /// <summary>
    /// "Lumen Studio"를 가짜 Program Files · 가짜 HKLM 뿌리에 "모든 사용자 설치"한다(실제 HKLM · Program Files는 건드리지 않는다).
    /// 남는 흔적: Program Files\Lumen Studio\plugins, ProgramData\Lumen Labs\Lumen Studio, 모든 사용자 시작 메뉴 바로가기,
    /// 모든 사용자 Software\Lumen Labs\Lumen Studio, 사용자 %APPDATA%\Lumen Labs\Lumen Studio.
    /// </summary>
    public AppEntry AddMachineApp(string uninstaller, string extraArgs = "", string? uninstallString = null)
    {
        StudioInstallDir = Path.Combine(ProgramFiles, "Lumen Studio");
        StudioExe = Write(Path.Combine(StudioInstallDir, "Lumen Studio.exe"), new string('x', 8192));
        Write(Path.Combine(StudioInstallDir, @"plugins\render.dll"), new string('r', 50000));
        Write(Path.Combine(ProgramData, @"Lumen Labs\Lumen Studio\cache.bin"), new string('c', 30000));
        Write(Roaming(@"Lumen Labs\Lumen Studio\prefs.json"), "{}");
        MakeShortcut(Path.Combine(Env.Roots.First(r => r.Kind == LeftoverRootKind.Shortcuts && r.RequiresAdmin).Path, "Lumen Studio.lnk"), StudioExe);
        StudioUninstallKey = Roots.MachineSoftware + @"\Microsoft\Windows\CurrentVersion\Uninstall\" + StudioCode;
        var machineHive = MachineRegRoot is null ? Registry.CurrentUser : Registry.LocalMachine;
        using (var k = machineHive.CreateSubKey(StudioUninstallKey))
        {
            k.SetValue("DisplayName", StudioName);
            k.SetValue("DisplayVersion", "2.0.3");
            k.SetValue("Publisher", Publisher);
            k.SetValue("InstallLocation", StudioInstallDir);
            k.SetValue("InstallDate", "20240611");
            k.SetValue("EstimatedSize", 2048 * 1024, RegistryValueKind.DWord);
            k.SetValue("UninstallString", uninstallString ?? $"\"{uninstaller}\" --key \"{StudioUninstallKey}\" --main \"{StudioExe}\" {extraArgs}".Trim());
        }
        using (var k = machineHive.CreateSubKey(Roots.MachineSoftware + @"\Lumen Labs\Lumen Studio")) k.SetValue("Edition", "pro");
        return AppInventory.Scan(Roots, includeMsix: false).Apps.Single(a => a.Name == StudioName);
    }

    /// <summary>가짜 앱용 관리자 명령 규칙: 가짜 제거 프로그램 폴더를 허용 위치로, 권한 검사는 통과(임시 폴더는 사용자 소유라서)</summary>
    public static Sweeply.Core.Elevation.MachineUninstallPolicy TestPolicy(string uninstaller) => Sweeply.Core.Elevation.MachineUninstallPolicy.Machine with
    {
        TrustedRoots = [Path.GetDirectoryName(uninstaller)!],
        WritableByNonAdmin = _ => null,
        NeverInstallRoots = [],
        UserWritableRoots = [],
        // 같은 핸들 고정(바꿔치기 방지)은 그대로, 권한 검사만 끈다(임시 폴더는 사용자 소유)
        Pin = p => Sweeply.Core.Elevation.PinnedExecutable.Open(p, checkAcl: false),
        ChildTemp = () => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sweeply-tests-child-temp")).FullName,
    };

    /// <summary>가짜 제거 프로그램 대신 직접 "제거"(본체 파일 + Uninstall 키)</summary>
    public void SimulateUninstall()
    {
        File.Delete(MainExe);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
    }

    public bool KeyExists(RegistryHive hive, string subKey)
    {
        using var b = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var k = b.OpenSubKey(subKey);
        return k is not null;
    }

    private string Dir(params string[] parts)
    {
        var p = Path.Combine([Base, .. parts]);
        Directory.CreateDirectory(p);
        return p;
    }

    private static string Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public static void MakeShortcut(string path, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var link = (IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;
        try
        {
            link.SetPath(target);
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(nint pszFile, int cch, nint pfd, uint fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription(nint pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory(nint pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments(nint pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation(nint pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(nint hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
    }

    public static void Junction(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var psi = new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("정션을 만들지 못함");
    }

    public void Dispose()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(RegRoot, throwOnMissingSubKey: false); } catch (Exception) { }
        if (MachineRegRoot is not null)
            try { Registry.LocalMachine.DeleteSubKeyTree(MachineRegRoot, throwOnMissingSubKey: false); } catch (Exception) { }
        using (var t = Registry.CurrentUser.OpenSubKey(@"Software\SweeplyTests"))
            if (t is not null && t.SubKeyCount == 0 && t.ValueCount == 0)
                try { Registry.CurrentUser.DeleteSubKey(@"Software\SweeplyTests", false); } catch (Exception) { }
        SafeDeleteTree(Base);
    }

    /// <summary>임시 폴더의 <c>sweeply-tests-</c> 안만 지운다. 정션 · 링크는 링크만 지운다.</summary>
    public static void SafeDeleteTree(string path)
    {
        string full = Path.GetFullPath(path);
        if (!full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !full.Contains("sweeply-tests-"))
            throw new InvalidOperationException("임시 폴더 밖을 지우려 함: " + full);
        try
        {
            var info = new DirectoryInfo(full);
            if (!info.Exists) return;
            Unlink(info);
            foreach (var f in info.EnumerateFiles("*", SearchOption.AllDirectories)) f.Attributes = FileAttributes.Normal;
            info.Delete(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Unlink(DirectoryInfo dir)
    {
        foreach (var e in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }))
        {
            if ((e.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                if (e is DirectoryInfo d) d.Delete(false); else e.Delete();
                continue;
            }
            if (e is DirectoryInfo sub) Unlink(sub);
        }
    }

    /// <summary>sweeply-windows 폴더(Sweeply.slnx가 있는 곳)</summary>
    public static string WindowsDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Sweeply.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("sweeply-windows 폴더를 찾지 못함");
    }

    /// <summary>같은 빌드 구성으로 만든 다른 프로젝트의 exe(예: tests/Sweeply.FakeUninstaller)</summary>
    public static string BuiltExe(string projectRelDir, string exeName)
    {
        // AppContext.BaseDirectory = <프로젝트>\bin\<구성>\<TFM>\
        var b = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd('\\'));
        string tfm = b.Name, config = b.Parent!.Name;
        string path = Path.Combine(WindowsDir(), projectRelDir, "bin", config, tfm, exeName);
        if (!File.Exists(path)) throw new FileNotFoundException("빌드된 exe가 없음(솔루션을 먼저 빌드)", path);
        return path;
    }
}
