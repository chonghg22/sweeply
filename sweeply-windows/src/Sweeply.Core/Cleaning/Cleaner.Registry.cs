using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Sweeply.Core.Native;

namespace Sweeply.Core;

// 레지스트리 키를 지우는 유일한 곳. 저장소 시험(SafetyRulesTests)이 다른 파일에 레지스트리 지우기 · 쓰기 API가 없는지 확인하고,
// RegistryKey.DeleteSubKey* · DeleteValue · SetValue · CreateSubKey는 BannedSymbols로 빌드에서 막는다.
public sealed partial class Cleaner
{
    /// <summary>
    /// 키들을 하나의 .reg 파일로 백업하고(쓰고 다시 읽어 확인), 백업한 키만 지운다. 백업 경로를 돌려준다(못 쓰면 null — 그때는 아무것도 지우지 않는다).
    /// 각 키는 (1) 허용 목록, (2) 뿌리부터 그 키까지 링크가 없음, (3) 트리 안에 링크가 없음, (4) 지우기 직전 내용이 백업과 같음을 만족해야 한다.
    /// 지우기는 검사한 핸들로(<c>REG_OPTION_OPEN_LINK</c>로 연 핸들에 <c>NtDeleteKey</c>) 아래부터 한다.
    /// </summary>
    private static string? BackupAndDeleteKeys(LeftoverEnvironment env, List<LeftoverItem> keys, string appName, List<LeftoverOutcome> outcomes)
    {
        var ready = new List<(LeftoverItem Item, RegistryLocation Loc, RegistryNative.KeyTree Tree)>();
        var covered = new List<(LeftoverItem Item, string ParentId)>();
        foreach (var item in keys.OrderBy(k => k.Location.Length))
        {
            string? reason = null;
            var loc = LeftoverScanner.ParseRegistry(env.Registry, item.Location);
            if (loc is null) reason = "레지스트리 뿌리 밖";
            else if (RegistryRules.Check(loc) is { } denied) reason = denied;
            else if ((loc.Scope == RegistryScope.Machine) != item.RequiresAdmin) reason = "범위가 맞지 않음";
            else if (ready.FindIndex(r => loc.SubKey.StartsWith(r.Loc.SubKey + "\\", StringComparison.OrdinalIgnoreCase)
                && r.Loc.Hive == loc.Hive) is int parent && parent >= 0)
            {
                covered.Add((item, ready[parent].Item.Id));
                continue;
            }
            RegistryNative.KeyTree? tree = null;
            if (reason is null)
            {
                if (env.Registry.AccessPath(loc!) is not { } access) reason = "사용자 레지스트리를 확인할 수 없음";
                else if (RegistryNative.CheckPath(access.Hive, access.SubKey) is { } bad) reason = bad;
                else
                {
                    using var h = RegistryNative.OpenNoFollow(access.Hive, access.SubKey, out _);
                    tree = h is null ? null : RegistryNative.ReadTree(h, loc!.SubKey, out reason);
                }
                if (tree is null) reason ??= "키를 읽을 수 없음";
            }
            if (reason is not null) outcomes.Add(new LeftoverOutcome(item.Id, item.Display, item.Kind, item.RequiresAdmin, false, reason, 0));
            else ready.Add((item, loc!, tree!));
        }
        if (ready.Count == 0) return null;

        string? backup = RegBackup.Write(env.BackupFolder, appName, ready.Select(r => (r.Loc, r.Tree)).ToList(), out var writeError);
        foreach (var r in ready)
        {
            string? reason = backup is null ? $"백업(.reg)을 쓰지 못해 지우지 않음{(writeError is null ? "" : $": {writeError}")}"
                : RegistryDelete.DeleteTree(env.Registry, r.Loc, r.Tree);
            outcomes.Add(new LeftoverOutcome(r.Item.Id, r.Item.Display, r.Item.Kind, r.Item.RequiresAdmin, reason is null, reason, 0));
        }
        foreach (var (item, parentId) in covered)
        {
            var parent = outcomes.Single(o => o.Id == parentId);
            outcomes.Add(new LeftoverOutcome(item.Id, item.Display, item.Kind, item.RequiresAdmin, parent.Done,
                parent.Done ? "상위 키와 함께 지움" : parent.Reason, 0));
        }
        return backup;
    }

    /// <summary>.reg 파일(Windows Registry Editor 5.00, UTF-16 LE) 쓰기. 같은 이름이 있으면 덮어쓰지 않고 새 이름.</summary>
    internal static class RegBackup
    {
        public static string? Write(string folder, string appName, IReadOnlyList<(RegistryLocation Loc, RegistryNative.KeyTree Tree)> keys, out string? error)
        {
            error = null;
            try
            {
                Directory.CreateDirectory(folder);
                var info = new DirectoryInfo(folder);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) { error = "백업 폴더가 정션 · 링크임"; return null; }
                string safe = new(appName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
                if (safe.Length > 60) safe = safe[..60];
                string stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss");
                if (keys.Any(k => !CanRender(k.Tree))) { error = ".reg로 되돌릴 수 없는 키 또는 값 이름"; return null; }
                string text = Render(appName, keys);
                byte[] bytes = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)];
                for (int n = 1; n < 100; n++)
                {
                    string path = Path.Combine(folder, n == 1 ? $"{stamp} {safe}.reg" : $"{stamp} {safe} ({n}).reg");
                    try
                    {
                        using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            fs.Write(bytes);
                            fs.Flush(flushToDisk: true);
                        }
                        // 다시 읽어 그대로인지 확인한다(백업이 틀리면 지우지 않는다)
                        var back = File.ReadAllBytes(path);
                        if (!back.AsSpan().SequenceEqual(bytes)) { error = "다시 읽은 백업이 다름"; return null; }
                        return path;
                    }
                    catch (IOException) when (File.Exists(path))
                    {
                        // 같은 이름이 있다 — 다음 번호
                    }
                }
                error = "백업 파일 이름을 정할 수 없음";
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error = e.Message;
                return null;
            }
        }

        private static bool CanRender(RegistryNative.KeyTree tree) =>
            tree.Path.IndexOfAny(['\r', '\n', ']']) < 0
            && tree.Values.All(v => v.Name.IndexOfAny(['\r', '\n']) < 0)
            && tree.Children.All(CanRender);

        public static string Render(string appName, IReadOnlyList<(RegistryLocation Loc, RegistryNative.KeyTree Tree)> keys)
        {
            var sb = new StringBuilder();
            sb.Append("Windows Registry Editor Version 5.00\r\n\r\n");
            sb.Append($"; Sweeply 레지스트리 백업 — {appName.Replace('\r', ' ').Replace('\n', ' ')} — {DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n");
            sb.Append("; 이 파일을 두 번 누르고 '예'를 고르면 지운 키가 돌아옵니다.\r\n\r\n");
            foreach (var (loc, tree) in keys) RenderKey(sb, loc.HiveName, tree);
            return sb.ToString();
        }

        private static void RenderKey(StringBuilder sb, string hive, RegistryNative.KeyTree t)
        {
            sb.Append('[').Append(hive).Append('\\').Append(t.Path).Append("]\r\n");
            foreach (var v in t.Values)
            {
                string name = v.Name.Length == 0 ? "@" : "\"" + Escape(v.Name) + "\"";
                sb.Append(name).Append('=').Append(RenderValue(v, name.Length + 1)).Append("\r\n");
            }
            sb.Append("\r\n");
            foreach (var c in t.Children) RenderKey(sb, hive, c);
        }

        private static string RenderValue(RegistryNative.RawValue v, int prefix)
        {
            if (v.Type == 1 && TryPlainString(v.Data, out var s)) return "\"" + Escape(s) + "\"";
            if (v.Type == 4 && v.Data.Length == 4) return "dword:" + BitConverter.ToUInt32(v.Data).ToString("x8");
            string head = v.Type == 3 ? "hex:" : $"hex({v.Type:x}):";
            var sb = new StringBuilder(head);
            int col = prefix + head.Length;
            for (int i = 0; i < v.Data.Length; i++)
            {
                sb.Append(v.Data[i].ToString("x2"));
                col += 2;
                if (i < v.Data.Length - 1)
                {
                    sb.Append(',');
                    col++;
                    if (col > 76)
                    {
                        sb.Append("\\\r\n  ");
                        col = 2;
                    }
                }
            }
            return sb.ToString();
        }

        /// <summary>REG_SZ가 끝의 NUL 하나뿐인 평범한 문자열이면(줄바꿈 · 중간 NUL 없음) 따옴표 꼴로, 아니면 hex(1)로 그대로 쓴다.</summary>
        private static bool TryPlainString(byte[] data, out string s)
        {
            s = "";
            if (data.Length % 2 != 0) return false;
            var text = Encoding.Unicode.GetString(data);
            if (!text.EndsWith('\0')) return false;
            text = text[..^1];
            if (text.IndexOfAny(['\0', '\r', '\n']) >= 0) return false;
            s = text;
            return true;
        }

        private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    /// <summary>레지스트리 키 지우기(검사한 핸들로, 아래부터).</summary>
    private static unsafe partial class RegistryDelete
    {
        private const uint DELETE = 0x00010000;
        private const uint ACCESS = RegistryNative.KEY_READ | DELETE | RegistryNative.KEY_WOW64_64KEY;

        [LibraryImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int RegOpenKeyEx(nint hKey, string lpSubKey, uint ulOptions, uint samDesired, out SafeRegistryHandle phkResult);

        [LibraryImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int RegOpenKeyExRel(SafeRegistryHandle hKey, string lpSubKey, uint ulOptions, uint samDesired, out SafeRegistryHandle phkResult);

        [LibraryImport("ntdll.dll")]
        private static partial int NtDeleteKey(SafeRegistryHandle keyHandle);

        /// <summary>성공하면 null, 아니면 이유. 지우기 직전 트리가 백업과 다르면(그 사이에 바뀜) 지우지 않는다.</summary>
        public static string? DeleteTree(SoftwareRoots roots, RegistryLocation loc, RegistryNative.KeyTree backedUp)
        {
            if (RegistryRules.Check(loc) is { } denied) return denied;
            if (roots.AccessPath(loc) is not { } access) return "사용자 레지스트리를 확인할 수 없음";
            if (RegistryNative.CheckPath(access.Hive, access.SubKey) is { } bad) return bad;
            int rc = RegOpenKeyEx(RegistryNative.HiveHandle(access.Hive), access.SubKey, RegistryNative.REG_OPTION_OPEN_LINK, ACCESS, out var h);
            using (h)
            {
                if (rc != 0) return rc == 5 ? "권한 없음" : rc == 2 ? "키가 없음" : $"키를 열 수 없음(오류 {rc})";
                var now = RegistryNative.ReadTree(h, loc.SubKey, out var failure);
                if (now is null) return failure ?? "키를 읽을 수 없음";
                if (!Same(now, backedUp)) return "백업한 뒤에 키 내용이 바뀌어 지우지 않음";
                var opened = new List<(SafeRegistryHandle Handle, RegistryNative.KeyTree Tree)>();
                try
                {
                    if (OpenForDeletion(h, backedUp, opened) is { } why) return why;
                    opened.Add((h, backedUp));
                    int deleted = 0;
                    foreach (var (handle, tree) in opened)
                    {
                        if (RegistryNative.SubKeyNames(handle) is not { Count: 0 }
                            || RegistryNative.Values(handle) is not { } values || !SameValues(values, tree.Values))
                            return Partial(deleted, "백업한 뒤에 키 내용이 바뀜");
                        int status = NtDeleteKey(handle);
                        if (status < 0) return Partial(deleted, $"키를 지우지 못함(0x{status:X8})");
                        deleted++;
                    }
                    return null;
                }
                finally
                {
                    foreach (var (handle, _) in opened) handle.Dispose();
                }
            }
        }

        private static string Partial(int deleted, string reason) =>
            deleted == 0 ? reason : $"일부 키를 지움 · 백업(.reg)으로 복원할 수 있음: {reason}";

        private static string? OpenForDeletion(SafeRegistryHandle h, RegistryNative.KeyTree tree,
            List<(SafeRegistryHandle Handle, RegistryNative.KeyTree Tree)> opened)
        {
            if (RegistryNative.IsLink(h)) return "레지스트리 링크라 지우지 않음";
            foreach (var child in tree.Children)
            {
                string name = child.Path[(tree.Path.Length + 1)..];
                int rc = RegOpenKeyExRel(h, name, RegistryNative.REG_OPTION_OPEN_LINK, ACCESS, out var c);
                if (rc != 0)
                {
                    c.Dispose();
                    return rc == 5 ? $"하위 키 '{name}'을(를) 지울 권한이 없음" : $"하위 키 '{name}'을(를) 열 수 없음";
                }
                if (OpenForDeletion(c, child, opened) is { } why) { c.Dispose(); return why; }
                opened.Add((c, child));
            }
            return null;
        }

        private static bool Same(RegistryNative.KeyTree a, RegistryNative.KeyTree b)
        {
            if (a.Children.Count != b.Children.Count || !SameValues(a.Values, b.Values)) return false;
            foreach (var c in a.Children)
            {
                var d = b.Children.FirstOrDefault(k => string.Equals(k.Path, c.Path, StringComparison.OrdinalIgnoreCase));
                if (d is null || !Same(c, d)) return false;
            }
            return true;
        }

        private static bool SameValues(List<RegistryNative.RawValue> actual, List<RegistryNative.RawValue> expected)
        {
            if (actual.Count != expected.Count) return false;
            var byName = expected.ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
            return actual.All(v => byName.TryGetValue(v.Name, out var saved) && v.Type == saved.Type
                && v.Data.AsSpan().SequenceEqual(saved.Data));
        }
    }
}
