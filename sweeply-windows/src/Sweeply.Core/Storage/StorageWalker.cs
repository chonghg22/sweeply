using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using Sweeply.Core.Native;

namespace Sweeply.Core.Storage;

/// <summary>
/// 드라이브(또는 시험용 폴더)를 걸어 폴더 트리를 만든다. <b>읽기만 한다.</b>
/// <list type="bullet">
/// <item>폴더 목록은 <c>NtQueryDirectoryFile</c>로 읽는다. 파일은 열지 않고 디렉터리 항목의 '디스크에서 차지하는 크기'(할당 크기)를 쓴다.
///   클라우드 전용 파일은 할당 크기가 0이라 내려받지 않고 0으로 센다.</item>
/// <item>reparse point(정션 · 심볼릭 링크 · 마운트 지점 · 클라우드 폴더)인 폴더는 들어가지 않는다. 폴더는 <c>FILE_FLAG_OPEN_REPARSE_POINT</c>로 열어
///   목록과 여는 사이에 링크로 바뀌어도 따라가지 않는다. 다른 볼륨은 마운트 지점(reparse point)으로만 이어지므로 들어가지 않는다.</item>
/// <item>접근 거부된 폴더는 건너뛰고 개수 · 경로(표본)만 남긴다. 그 크기는 사용량에서 빼는 방식으로 '알 수 없음'에 들어간다.</item>
/// <item>하드 링크(WinSxS 등)는 파일 ID로 한 번만 센다.</item>
/// </list>
/// </summary>
public sealed class StorageWalker
{
    public sealed record Options
    {
        /// <summary>0이면 자동(SSD 4개, HDD 1개)</summary>
        public int Threads { get; init; }
        /// <summary>백그라운드 I/O 우선순위로 걷는다(게임 · 작업을 방해하지 않게)</summary>
        public bool LowPriority { get; init; } = true;
        /// <summary>이보다 작은 하위 폴더는 부모에 합친다(루트 바로 아래는 모두 남긴다)</summary>
        public long KeepThreshold { get; init; } = 1L << 20;
        public Func<bool>? IsCancelled { get; init; }
        /// <summary>이 시간을 넘기면 지금까지 센 것으로 끝낸다(부분 결과)</summary>
        public TimeSpan? TimeLimit { get; init; }
        /// <summary>진행 상황(약 0.25초마다, 걷는 스레드에서 부른다)</summary>
        public Action<StorageProgress>? Progress { get; init; }
        /// <summary>시험: 볼륨 크기 대신 쓸 값(전체, 여유)</summary>
        public (long Total, long Free)? VolumeOverride { get; init; }
        /// <summary>
        /// 목록은 못 읽어도 안의 폴더는 읽히는 곳(예: <c>Program Files\WindowsApps</c> 안의 스토어 앱 패키지 폴더).
        /// 걸은 뒤 이 경로가 읽지 못한 폴더 아래에 있으면 따로 걸어 트리에 붙인다.
        /// </summary>
        public IReadOnlyList<string> RescuePaths { get; init; } = [];
    }

    private const int BufferSize = 64 * 1024;
    private const int MaxSamples = 200;
    private const int ParallelDepth = 3;

    private readonly Options _o;
    private readonly Stopwatch _clock = new();
    private long _files, _dirs, _bytes, _dupBytes, _lastReport;
    private int _unreadable, _links;
    private readonly List<string> _unreadableSamples = [];
    private readonly List<StorageLink> _linkSamples = [];
    private volatile string _current = "";
    private volatile bool _stopped;
    private volatile bool _noFileIds;
    private readonly FileIdSet _seen = new();
    private int _threads;

    public StorageWalker(Options? options = null) => _o = options ?? new Options();

    /// <summary>드라이브 루트(예: <c>C:\</c>) 또는 시험용 폴더를 걷는다.</summary>
    public StorageScan Scan(string root)
    {
        if (!PathSyntax.TryNormalize(root, out var full, out var rej))
            throw new ArgumentException($"분석할 위치가 올바르지 않음: {rej.Describe()}", nameof(root));
        string ext = PathSyntax.ToExtended(full);

        long total, free;
        string label = "", fs = "";
        if (_o.VolumeOverride is { } v) (total, free) = v;
        else
        {
            string volRoot = Path.GetPathRoot(full) ?? full;
            if (!StorageNative.GetDiskFreeSpaceEx(volRoot, out _, out var t, out var f))
                throw new IOException($"드라이브 공간을 읽지 못함: {volRoot}");
            total = (long)t;
            free = (long)f;
            if (StorageNative.VolumeInfo(volRoot) is { } vi) (label, fs) = (vi.Label, vi.FileSystem);
        }

        bool? hdd = full.Length >= 2 && full[1] == ':' && _o.VolumeOverride is null ? StorageNative.IncursSeekPenalty(full[0]) : null;
        _threads = _o.Threads > 0 ? _o.Threads : hdd == true ? 1 : Math.Clamp(Environment.ProcessorCount, 1, 4);

        _clock.Start();
        var rootFiles = new List<StorageRootFile>();
        StorageNode tree;
        using (BackgroundScope.Enter(_o.LowPriority))
        {
            var top = Stat(full);
            if (top is { IsReparse: true })
                tree = new StorageNode { Name = full, LinkCount = 1 };
            else
                tree = WalkDirectory(ext, full, full, 0, rootFiles);
            foreach (var p in _o.RescuePaths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (ShouldStop()) break;
                Rescue(tree, full, p);
            }
        }
        _clock.Stop();
        tree.Name = full;

        return new StorageScan
        {
            Root = full,
            Label = label,
            FileSystem = fs,
            TotalBytes = total,
            FreeBytes = free,
            ScannedAt = DateTimeOffset.Now,
            Elapsed = _clock.Elapsed,
            IsPartial = _stopped,
            FileCount = _files,
            DirectoryCount = _dirs,
            Tree = tree,
            RootFiles = rootFiles,
            UnreadableCount = _unreadable,
            Unreadable = [.. _unreadableSamples],
            LinkCount = _links,
            Links = [.. _linkSamples],
            HardLinkDuplicateBytes = _dupBytes,
            Threads = _threads,
            Hdd = hdd,
            RescuedCount = _rescued,
        };
    }

    private readonly record struct TopInfo(bool IsReparse);

    private static TopInfo? Stat(string full)
    {
        if (full.Length <= 3) return new TopInfo(false);
        return Win32.TryGetEntryInfo(PathSyntax.ToExtended(full), out uint attrs, out _, out _)
            ? new TopInfo((attrs & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            : null;
    }

    private bool ShouldStop()
    {
        if (_stopped) return true;
        if (_o.IsCancelled?.Invoke() == true || (_o.TimeLimit is { } limit && _clock.Elapsed > limit))
        {
            _stopped = true;
            return true;
        }
        return false;
    }

    private void Report()
    {
        if (_o.Progress is null) return;
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref _lastReport);
        if (now - last < 250 || Interlocked.CompareExchange(ref _lastReport, now, last) != last) return;
        _o.Progress(new StorageProgress(_current, Interlocked.Read(ref _files), Interlocked.Read(ref _dirs), Interlocked.Read(ref _bytes), _clock.Elapsed));
    }

    private readonly record struct SubDir(string Name);

    /// <summary>폴더 하나를 걷는다(하위 폴더까지). 읽지 못하면 Denied 노드.</summary>
    private StorageNode WalkDirectory(string extPath, string displayPath, string name, int depth, List<StorageRootFile>? rootFiles)
    {
        var node = new StorageNode { Name = name };
        Interlocked.Increment(ref _dirs);
        if (ShouldStop()) return node;
        _current = displayPath;
        Report();

        var subdirs = new List<SubDir>();
        long bytes = 0, files = 0, newest = 0;
        using (var h = StorageNative.OpenDirectoryForListing(extPath, out int error))
        {
            if (h.IsInvalid)
            {
                if (error == StorageNative.ERROR_ACCESS_DENIED) MarkDenied(node, displayPath);
                return node;
            }
            byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                bool first = true;
                while (true)
                {
                    int cls = _noFileIds ? StorageNative.FileDirectoryInformation : StorageNative.FileIdBothDirectoryInformation;
                    uint status;
                    StorageNative.IO_STATUS_BLOCK io;
                    unsafe
                    {
                        fixed (byte* p = buffer)
                            status = StorageNative.NtQueryDirectoryFile(h, 0, 0, 0, out io, p, BufferSize, cls, false, 0, first);
                    }
                    if (status is StorageNative.STATUS_INVALID_INFO_CLASS or StorageNative.STATUS_NOT_SUPPORTED or StorageNative.STATUS_INVALID_PARAMETER
                        && cls == StorageNative.FileIdBothDirectoryInformation)
                    {
                        _noFileIds = true; // FAT 등: 파일 ID 없이 다시
                        continue;
                    }
                    first = false;
                    if (status is StorageNative.STATUS_NO_MORE_FILES or StorageNative.STATUS_NO_SUCH_FILE) break;
                    if (status == StorageNative.STATUS_ACCESS_DENIED)
                    {
                        MarkDenied(node, displayPath);
                        break;
                    }
                    if ((int)status < 0) break; // 그 밖의 오류: 읽은 데까지만
                    Parse(buffer.AsSpan(0, (int)Math.Min(io.Information, BufferSize)), cls, displayPath, subdirs, rootFiles, ref bytes, ref files, ref newest);
                    if (ShouldStop()) break;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        Interlocked.Add(ref _files, files);
        Interlocked.Add(ref _bytes, bytes);

        node.Bytes = bytes;
        node.Files = files;
        node.LastWrite = newest;
        if (subdirs.Count == 0 || _stopped) return node;

        var children = new StorageNode[subdirs.Count];
        string Sep(string p) => p.EndsWith('\\') ? p : p + "\\";
        if (depth < ParallelDepth && _threads > 1 && subdirs.Count > 1)
        {
            Parallel.For(0, subdirs.Count, new ParallelOptions { MaxDegreeOfParallelism = _threads }, i =>
            {
                using var _ = BackgroundScope.Enter(_o.LowPriority);
                children[i] = WalkDirectory(Sep(extPath) + subdirs[i].Name, Sep(displayPath) + subdirs[i].Name, subdirs[i].Name, depth + 1, null);
            });
        }
        else
        {
            for (int i = 0; i < subdirs.Count; i++)
                children[i] = WalkDirectory(Sep(extPath) + subdirs[i].Name, Sep(displayPath) + subdirs[i].Name, subdirs[i].Name, depth + 1, null);
        }

        List<StorageNode>? kept = null;
        foreach (var c in children)
        {
            if (c is null) continue;
            node.Bytes += c.Bytes;
            node.Files += c.Files;
            node.DeniedCount += c.DeniedCount;
            node.LinkCount += c.LinkCount;
            if (c.LastWrite > node.LastWrite) node.LastWrite = c.LastWrite;
            // 루트 바로 아래는 크기와 상관없이 모두 남긴다(루트 폴더를 빠짐없이 보여 주려고). 읽지 못한 폴더도 남긴다.
            if (depth == 0 || c.Bytes >= _o.KeepThreshold || c.Denied) (kept ??= []).Add(c);
        }
        kept?.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        node.Children = kept;
        return node;
    }

    /// <summary>읽지 못한 폴더 아래의 읽히는 폴더를 걸어 붙인다(중간 폴더는 이름만 있는 노드로 만든다)</summary>
    private void Rescue(StorageNode tree, string root, string path)
    {
        if (!PathSyntax.TryNormalize(path, out var n, out _) || !PathSyntax.IsStrictlyUnder(n, root)) return;
        var parts = n[(root.EndsWith('\\') ? root.Length : root.Length + 1)..].Split('\\');
        var chain = new List<StorageNode> { tree };
        var node = tree;
        bool underDenied = false;
        for (int i = 0; i < parts.Length; i++)
        {
            var next = node.Child(parts[i]);
            if (next is null)
            {
                if (!underDenied) return; // 읽은 폴더 아래에 없으면 작은 폴더로 합쳐졌거나 링크다 — 다시 세지 않는다
                if (i < parts.Length - 1)
                {
                    next = new StorageNode { Name = parts[i] };
                    (node.Children ??= []).Add(next);
                }
                else break;
            }
            else if (i == parts.Length - 1) return; // 이미 있음
            node = next;
            chain.Add(node);
            if (node.Denied) underDenied = true;
        }
        if (!underDenied) return;
        // 경로의 어느 부분도 링크면 따라가지 않는다
        string probe = root;
        foreach (var part in parts)
        {
            probe = Path.Combine(probe, part);
            if (Win32.TryGetEntryInfo(PathSyntax.ToExtended(probe), out uint attrs, out _, out _) && (attrs & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0) return;
        }
        var walked = WalkDirectory(PathSyntax.ToExtended(n), n, parts[^1], ParallelDepth, null);
        if (walked.Denied) return;
        (node.Children ??= []).Add(walked);
        node.Children.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        foreach (var up in chain)
        {
            up.Bytes += walked.Bytes;
            up.Files += walked.Files;
            up.LinkCount += walked.LinkCount;
            up.DeniedCount += walked.DeniedCount;
            if (walked.LastWrite > up.LastWrite) up.LastWrite = walked.LastWrite;
            up.Children?.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        }
        Interlocked.Increment(ref _rescued);
    }

    private int _rescued;

    private void MarkDenied(StorageNode node, string displayPath)
    {
        node.Denied = true;
        node.DeniedCount = 1;
        Interlocked.Increment(ref _unreadable);
        lock (_unreadableSamples)
            if (_unreadableSamples.Count < MaxSamples) _unreadableSamples.Add(displayPath);
    }

    private void Parse(ReadOnlySpan<byte> buf, int cls, string displayPath, List<SubDir> subdirs, List<StorageRootFile>? rootFiles,
        ref long bytes, ref long files, ref long newest)
    {
        int nameOffset = cls == StorageNative.FileIdBothDirectoryInformation ? 104 : 64;
        int offset = 0;
        while (offset + nameOffset <= buf.Length)
        {
            var e = buf[offset..];
            uint next = BinaryPrimitives.ReadUInt32LittleEndian(e);
            long lastWrite = BinaryPrimitives.ReadInt64LittleEndian(e[24..]);
            long length = BinaryPrimitives.ReadInt64LittleEndian(e[40..]);
            long alloc = BinaryPrimitives.ReadInt64LittleEndian(e[48..]);
            uint attrs = BinaryPrimitives.ReadUInt32LittleEndian(e[56..]);
            int nameLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[60..]);
            if (nameOffset + nameLen > e.Length) break;
            var nameSpan = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(e.Slice(nameOffset, nameLen));

            bool isDots = nameSpan is "." or "..";
            if (!isDots)
            {
                if ((attrs & Win32.FILE_ATTRIBUTE_DIRECTORY) != 0)
                {
                    if ((attrs & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                    {
                        // EaSize 자리에 reparse tag가 온다(FILE_ID_BOTH_DIR_INFORMATION · FILE_FULL_DIR_INFORMATION). FILE_DIRECTORY_INFORMATION은 없다.
                        uint tag = cls == StorageNative.FileIdBothDirectoryInformation ? BinaryPrimitives.ReadUInt32LittleEndian(e[64..]) : 0;
                        RecordLink(displayPath, nameSpan.ToString(), tag);
                    }
                    else subdirs.Add(new SubDir(nameSpan.ToString()));
                }
                else
                {
                    long size = Math.Max(0, alloc);
                    bool counted = true;
                    if (cls == StorageNative.FileIdBothDirectoryInformation)
                    {
                        long fileId = BinaryPrimitives.ReadInt64LittleEndian(e[96..]);
                        if (fileId != 0 && !_seen.Add(fileId))
                        {
                            counted = false;
                            Interlocked.Add(ref _dupBytes, size);
                        }
                    }
                    if (counted)
                    {
                        bytes += size;
                        files++;
                        if (lastWrite > newest) newest = lastWrite;
                    }
                    rootFiles?.Add(new StorageRootFile(nameSpan.ToString(), size, length));
                }
            }
            if (next == 0) break;
            offset += (int)next;
        }
    }

    private void RecordLink(string parent, string name, uint tag)
    {
        Interlocked.Increment(ref _links);
        string kind = tag switch
        {
            Win32.IO_REPARSE_TAG_MOUNT_POINT => "정션 · 마운트 지점",
            Win32.IO_REPARSE_TAG_SYMLINK => "심볼릭 링크",
            _ when Win32.IsCloudTag(tag) => "클라우드 동기화 폴더",
            0 => "링크",
            _ => $"reparse point(0x{tag:X8})",
        };
        lock (_linkSamples)
            if (_linkSamples.Count < MaxSamples) _linkSamples.Add(new StorageLink(parent.EndsWith('\\') ? parent + name : parent + "\\" + name, kind));
    }

    /// <summary>파일 ID 집합(하드 링크를 한 번만 세려고). 잠금을 나눠 여러 스레드가 쓴다.</summary>
    private sealed class FileIdSet
    {
        private readonly HashSet<long>[] _shards = Enumerable.Range(0, 64).Select(_ => new HashSet<long>()).ToArray();

        public bool Add(long id)
        {
            var s = _shards[(int)((ulong)id * 0x9E3779B97F4A7C15UL >> 58)];
            lock (s) return s.Add(id);
        }
    }

    /// <summary>스레드를 백그라운드 모드로(겹쳐 들어가도 한 번만 켜고 끈다)</summary>
    private readonly struct BackgroundScope : IDisposable
    {
        [ThreadStatic] private static int t_depth;
        private readonly bool _owner;

        private BackgroundScope(bool owner) => _owner = owner;

        public static BackgroundScope Enter(bool enabled)
        {
            if (!enabled) return new BackgroundScope(false);
            if (t_depth++ > 0) return new BackgroundScope(true);
            StorageNative.BeginBackground();
            return new BackgroundScope(true);
        }

        public void Dispose()
        {
            if (!_owner) return;
            if (--t_depth == 0) StorageNative.EndBackground();
        }
    }
}
