using System.Security.Principal;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace Sweeply.Core.PcCare;

/// <summary>예약 작업의 동작 하나</summary>
public sealed record TaskAction(string Kind, string? Path, string? Arguments, string? ClassId);

/// <summary>예약 작업 하나</summary>
public sealed record ScheduledTaskItem
{
    /// <summary>= 작업 경로(<c>\폴더\이름</c>)</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required string Folder { get; init; }
    public required bool Enabled { get; init; }
    /// <summary>unknown · disabled · queued · ready · running</summary>
    public required string State { get; init; }
    public IReadOnlyList<string> Triggers { get; init; } = [];
    public IReadOnlyList<TaskAction> Actions { get; init; } = [];
    /// <summary>첫 실행 파일 동작의 경로(환경 변수 펼침)</summary>
    public string? Executable { get; init; }
    /// <summary>작업 정의의 작성자(RegistrationInfo/Author)</summary>
    public string? Author { get; init; }
    /// <summary>실행 파일의 회사 이름(파일 버전 정보)</summary>
    public string? Publisher { get; init; }
    public string? Description { get; init; }
    /// <summary><c>\Microsoft\</c> 아래 Windows 시스템 작업 — 끄지 않는다</summary>
    public required bool IsSystem { get; init; }
    public bool Hidden { get; init; }
    public DateTimeOffset? LastRun { get; init; }
    public DateTimeOffset? NextRun { get; init; }
    public int? LastResult { get; init; }
    /// <summary>실행 계정(Principal/UserId) · 그룹 · 실행 수준 · 로그온 방식</summary>
    public string? RunAs { get; init; }
    public string? RunAsGroup { get; init; }
    public string? RunLevel { get; init; }
    public string? LogonType { get; init; }
    /// <summary>현재 사용자 계정으로, 최고 권한 없이 실행되는 작업인지(이것만 켜고 끌 수 있다)</summary>
    public bool OwnedByCurrentUser { get; init; }
    public required bool CanToggle { get; init; }
    public string? Note { get; init; }
    /// <summary>바꾸기 직전 비교용(동작 요약)</summary>
    [JsonIgnore] internal string Fingerprint => string.Join("|", Actions.Select(a => $"{a.Kind}:{a.Path}:{a.Arguments}:{a.ClassId}"));
}

public sealed record ScheduledTaskScanResult
{
    public required DateTimeOffset ScannedAt { get; init; }
    public required string Root { get; init; }
    public required IReadOnlyList<ScheduledTaskItem> Tasks { get; init; }
    /// <summary>읽지 못한 폴더(권한 등)</summary>
    public IReadOnlyList<string> Unreadable { get; init; } = [];
    public string? Error { get; init; }
    [JsonIgnore] internal string SystemPrefix { get; init; } = ScheduledTaskScanner.WindowsSystemPrefix;
    public ScheduledTaskItem? Task(string id) => Tasks.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// 작업 스케줄러 목록 읽기(읽기 전용, 숨은 작업 포함). <paramref name="root"/> 폴더 아래를 모두 훑는다.
/// <paramref name="systemPrefix"/> 아래(기본 <c>\Microsoft\</c>)는 시스템 작업으로 구분한다. 시험은 시험 전용 폴더를 뿌리로 넣는다.
/// </summary>
public sealed class ScheduledTaskScanner(string root = "\\", string? systemPrefix = null)
{
    public const string WindowsSystemPrefix = @"\Microsoft\";
    public string Root { get; } = root;
    public string SystemPrefix { get; } = systemPrefix ?? WindowsSystemPrefix;

    public ScheduledTaskScanResult Scan()
    {
        try
        {
            return ComSupport.RunMta(() =>
            {
                var tasks = new List<ScheduledTaskItem>();
                var unreadable = new List<string>();
                var service = TaskSchedulerSession.Connect();
                int hr = service.GetFolder(Root, out var folder);
                if (hr < 0 || folder is null) throw new ComCallException($"작업 폴더 '{Root}'를 열 수 없음(0x{hr:X8})", hr);
                Walk(folder, Root, tasks, unreadable, 0);
                return new ScheduledTaskScanResult
                {
                    ScannedAt = DateTimeOffset.Now, Root = Root, Tasks = tasks, Unreadable = unreadable, SystemPrefix = SystemPrefix,
                };
            });
        }
        catch (ComCallException e)
        {
            return new ScheduledTaskScanResult
            {
                ScannedAt = DateTimeOffset.Now, Root = Root, Tasks = [], Error = e.Message, SystemPrefix = SystemPrefix,
            };
        }
    }

    private void Walk(ITaskFolder folder, string path, List<ScheduledTaskItem> tasks, List<string> unreadable, int depth)
    {
        if (depth > 32) return;
        if (folder.GetTasks(TaskSchedulerCom.TASK_ENUM_HIDDEN, out var coll) is int hr && hr >= 0 && coll is not null)
        {
            coll.GetCount(out int n);
            for (int i = 1; i <= n; i++)
            {
                if (Item(coll, i) is not { } t) continue;
                if (Read(t, path) is { } item) tasks.Add(item);
            }
        }
        else unreadable.Add($"{path} — 작업 목록을 읽을 수 없음(0x{hr:X8})");

        if (folder.GetFolders(0, out var subs) is int hr2 && hr2 >= 0 && subs is not null)
        {
            subs.GetCount(out int n);
            for (int i = 1; i <= n; i++)
            {
                if (Item(subs, i) is not { } sub) continue;
                sub.GetPath(out var subPath);
                Walk(sub, subPath, tasks, unreadable, depth + 1);
            }
        }
        else unreadable.Add($"{path} — 하위 폴더를 읽을 수 없음(0x{hr2:X8})");
    }

    private static unsafe IRegisteredTask? Item(IRegisteredTaskCollection c, int i)
    {
        var v = RawVariant.I4(i);
        return c.GetItem((nint)(&v), out var t) >= 0 ? t : null;
    }

    private static unsafe ITaskFolder? Item(ITaskFolderCollection c, int i)
    {
        var v = RawVariant.I4(i);
        return c.GetItem((nint)(&v), out var f) >= 0 ? f : null;
    }

    internal ScheduledTaskItem? Read(IRegisteredTask t, string folder)
    {
        if (t.GetPath(out var path) < 0) return null;
        t.GetName(out var name);
        t.GetEnabled(out short enabled);
        t.GetState(out int state);
        t.GetLastRunTime(out double lastRun);
        t.GetNextRunTime(out double nextRun);
        int? lastResult = t.GetLastTaskResult(out int lr) >= 0 ? lr : null;
        string? xml = t.GetXml(out var x) >= 0 ? x : null;
        var def = TaskXml.Parse(xml);
        string? exe = def.Actions.FirstOrDefault(a => a.Kind == "exec")?.Path is { } p ? CommandLine.ExecutablePath(Quote(p)) : null;
        bool isSystem = TaskPaths.IsUnder(path, SystemPrefix) || TaskPaths.IsUnder(path, WindowsSystemPrefix);
        var (mine, ownerNote) = TaskOwnership.Check(def.Principal, CurrentUser.Value);
        return new ScheduledTaskItem
        {
            Id = path,
            Name = name,
            Path = path,
            Folder = folder,
            Enabled = enabled != 0,
            State = state switch { 1 => "disabled", 2 => "queued", 3 => "ready", 4 => "running", _ => "unknown" },
            Triggers = def.Triggers,
            Actions = def.Actions,
            Executable = exe,
            Author = def.Author,
            Publisher = exe is not null && File.Exists(exe) ? StartupScanner.Publisher(exe) : null,
            Description = def.Description,
            IsSystem = isSystem,
            Hidden = def.Hidden,
            LastRun = FromOleDate(lastRun),
            NextRun = FromOleDate(nextRun),
            LastResult = lastResult,
            RunAs = def.Principal.UserId,
            RunAsGroup = def.Principal.GroupId,
            RunLevel = def.Principal.RunLevel,
            LogonType = def.Principal.LogonType,
            OwnedByCurrentUser = mine,
            CanToggle = !isSystem && mine,
            Note = isSystem ? "Windows 시스템 작업 — 끄지 않습니다." : ownerNote,
        };
    }

    private static readonly Lazy<SecurityIdentifier?> CurrentUser = new(() =>
    {
        try { using var id = WindowsIdentity.GetCurrent(); return id.User; } catch (System.Security.SecurityException) { return null; }
    });

    private static string Quote(string p) => p.StartsWith('"') ? p : "\"" + p.Trim('"') + "\"";

    private static DateTimeOffset? FromOleDate(double d)
    {
        // 0 = 한 번도 실행 안 함 · 다음 실행 없음. 1899-12-30 근처 값도 '없음'
        if (d <= 1) return null;
        try { return new DateTimeOffset(DateTime.FromOADate(d)); } catch (ArgumentException) { return null; }
    }
}

/// <summary>작업 정의 XML에서 표시용 정보만 뽑는다.</summary>
internal static class TaskXml
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public sealed record Definition(IReadOnlyList<string> Triggers, IReadOnlyList<TaskAction> Actions, string? Author, string? Description, bool Hidden,
        TaskPrincipalInfo Principal);

    private static readonly TaskPrincipalInfo NoPrincipal = new(null, null, null, null);

    public static Definition Parse(string? xml)
    {
        if (string.IsNullOrEmpty(xml)) return new([], [], null, null, false, NoPrincipal);
        XDocument doc;
        try { doc = XDocument.Parse(xml); } catch (System.Xml.XmlException) { return new([], [], null, null, false, NoPrincipal); }
        var task = doc.Root!;
        var reg = task.Element(Ns + "RegistrationInfo");
        var triggers = task.Element(Ns + "Triggers")?.Elements().Select(Describe).ToList() ?? [];
        var actions = task.Element(Ns + "Actions")?.Elements().Select(a => a.Name.LocalName switch
        {
            "Exec" => new TaskAction("exec", a.Element(Ns + "Command")?.Value.Trim(), a.Element(Ns + "Arguments")?.Value.Trim(), null),
            "ComHandler" => new TaskAction("comHandler", null, a.Element(Ns + "Data")?.Value.Trim(), a.Element(Ns + "ClassId")?.Value.Trim()),
            var other => new TaskAction(other, null, null, null),
        }).ToList() ?? [];
        bool hidden = string.Equals(task.Element(Ns + "Settings")?.Element(Ns + "Hidden")?.Value, "true", StringComparison.OrdinalIgnoreCase);
        // 동작이 쓰는 Principal(Actions@Context)을, 없으면 첫 Principal을 본다
        string? context = task.Element(Ns + "Actions")?.Attribute("Context")?.Value;
        var principals = task.Element(Ns + "Principals")?.Elements(Ns + "Principal").ToList() ?? [];
        var pr = principals.FirstOrDefault(x => context is not null && x.Attribute("id")?.Value == context) ?? principals.FirstOrDefault();
        var principal = pr is null ? NoPrincipal : new TaskPrincipalInfo(V(pr, "UserId"), V(pr, "GroupId"), V(pr, "RunLevel"), V(pr, "LogonType"));
        return new(triggers, actions, reg?.Element(Ns + "Author")?.Value.Trim(), reg?.Element(Ns + "Description")?.Value.Trim(), hidden, principal);
    }

    private static string? V(XElement e, string name) => e.Element(Ns + name)?.Value.Trim() is { Length: > 0 } v ? v : null;

    private static string Describe(XElement t)
    {
        string? start = t.Element(Ns + "StartBoundary")?.Value;
        string at = start is not null && DateTime.TryParse(start, out var s) ? $" {s:yyyy-MM-dd HH:mm}부터" : "";
        string text = t.Name.LocalName switch
        {
            "BootTrigger" => "부팅할 때",
            "LogonTrigger" => t.Element(Ns + "UserId") is { } u ? $"로그온할 때({u.Value})" : "로그온할 때(모든 사용자)",
            "IdleTrigger" => "유휴 상태일 때",
            "TimeTrigger" => "한 번" + at,
            "CalendarTrigger" => (t.Element(Ns + "ScheduleByDay") is not null ? "매일"
                : t.Element(Ns + "ScheduleByWeek") is not null ? "매주"
                : t.Element(Ns + "ScheduleByMonth") is not null ? "매월"
                : t.Element(Ns + "ScheduleByMonthDayOfWeek") is not null ? "매월(요일)" : "일정") + at,
            "EventTrigger" => "이벤트가 생길 때",
            "RegistrationTrigger" => "작업을 만들거나 바꿀 때",
            "SessionStateChangeTrigger" => $"세션 상태가 바뀔 때({t.Element(Ns + "StateChange")?.Value})",
            "WnfStateChangeTrigger" => "시스템 상태 알림",
            var other => other,
        };
        if (t.Element(Ns + "Repetition")?.Element(Ns + "Interval")?.Value is { } every) text += $", {every}마다 반복";
        if (string.Equals(t.Element(Ns + "Enabled")?.Value, "false", StringComparison.OrdinalIgnoreCase)) text += " (꺼짐)";
        return text;
    }
}

internal static class TaskSchedulerSession
{
    /// <summary>이 컴퓨터의 작업 스케줄러에 현재 사용자로 연결(MTA 스레드 안에서만 부른다)</summary>
    public static unsafe ITaskService Connect()
    {
        RawVariant.Require64Bit();
        var service = ComSupport.Wrap<ITaskService>(ComSupport.Create(TaskSchedulerCom.CLSID_TaskScheduler, typeof(ITaskService).GUID));
        RawVariant e1 = default, e2 = default, e3 = default, e4 = default; // VT_EMPTY: 로컬 컴퓨터 · 현재 사용자
        ComSupport.Check(service.Connect((nint)(&e1), (nint)(&e2), (nint)(&e3), (nint)(&e4)), "작업 스케줄러 연결");
        return service;
    }
}

/// <summary>작업 정의의 실행 계정(Principal)</summary>
public sealed record TaskPrincipalInfo(string? UserId, string? GroupId, string? RunLevel, string? LogonType);

/// <summary>
/// 켜고 끌 수 있는 작업인지: 실행 계정이 현재 사용자 SID와 같고, 그룹 작업이 아니고, 최고 권한(HighestAvailable)이 아니고,
/// 서비스 계정 로그온이 아닐 때만. 나머지는 '관리자 필요' 또는 '다른 사용자'로 표시하고 바꾸지 않는다(ACL에만 기대지 않는다).
/// </summary>
internal static class TaskOwnership
{
    public static (bool Mine, string? Reason) Check(TaskPrincipalInfo p, SecurityIdentifier? current)
    {
        if (current is null) return (false, "현재 사용자를 확인할 수 없어 바꾸지 않습니다.");
        if (p.GroupId is not null) return (false, "그룹 작업 — 관리자 필요(바꾸지 않습니다).");
        if (p.UserId is null) return (false, "실행 계정을 알 수 없어 바꾸지 않습니다.");
        var sid = Resolve(p.UserId);
        if (sid is null) return (false, "실행 계정을 알 수 없어 바꾸지 않습니다.");
        if (!sid.Equals(current))
        {
            if (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.LocalServiceSid)
                || sid.IsWellKnown(WellKnownSidType.NetworkServiceSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
                return (false, "시스템 계정 작업 — 관리자 필요(바꾸지 않습니다).");
            return (false, "다른 사용자의 작업 — 바꾸지 않습니다.");
        }
        if (string.Equals(p.RunLevel, "HighestAvailable", StringComparison.OrdinalIgnoreCase))
            return (false, "최고 권한으로 실행되는 작업 — 관리자 필요(바꾸지 않습니다).");
        if (p.LogonType is { } lt && (lt.Equals("ServiceAccount", StringComparison.OrdinalIgnoreCase) || lt.Equals("Group", StringComparison.OrdinalIgnoreCase)))
            return (false, "서비스 계정 작업 — 관리자 필요(바꾸지 않습니다).");
        return (true, null);
    }

    internal static SecurityIdentifier? Resolve(string userId)
    {
        try
        {
            if (userId.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return new SecurityIdentifier(userId);
            return (SecurityIdentifier)new NTAccount(userId).Translate(typeof(SecurityIdentifier));
        }
        catch (Exception e) when (e is IdentityNotMappedException or ArgumentException or SystemException) { return null; }
    }
}

/// <summary>작업 경로 검사</summary>
internal static class TaskPaths
{
    /// <summary><c>\</c>로 시작하는 절대 경로이고, 빈 성분 · <c>.</c> · <c>..</c> · <c>/</c>가 없을 때만</summary>
    public static bool IsAbsolute(string? p) =>
        p is { Length: > 1 } && p[0] == '\\' && !p.EndsWith('\\') && !p.Contains('/') && !p.Contains('\0')
        && p[1..].Split('\\').All(seg => seg.Length > 0 && seg is not "." and not ".." && seg.Trim().Length == seg.Length);

    public static bool IsUnder(string path, string prefix) => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 사용자 예약 작업 사용 / 사용 안 함 전환(삭제 없음)과 되돌리기. 입구는 "스캔 결과 + 작업 ID"뿐이다.
/// 시스템 작업(<c>\Microsoft\</c> 아래)과 현재 사용자 소유가 아닌 작업(다른 사용자 · 그룹 · 최고 권한 · 서비스 계정)은 거부한다.
/// 바꾸기 직전에 작업을 다시 열어 <b>실제 경로</b>(대소문자 무시)와 실행 계정을 다시 검사하고, 동작이 스캔 때와 같은지 확인하고,
/// 원래 상태를 되돌리기 기록에 먼저 적는다.
/// </summary>
public sealed class ScheduledTaskManager
{
    private readonly ChangeJournal _journal;

    public ScheduledTaskManager(ChangeJournal journal) { _journal = journal; }

    public ChangeOutcome SetEnabled(ScheduledTaskScanResult scan, string taskId, bool enable)
    {
        if (scan.Task(taskId) is not { } seen) return ChangeOutcome.Refused("스캔 결과에 없는 작업");
        if (!TaskPaths.IsAbsolute(seen.Path)) return ChangeOutcome.Refused("작업 경로가 올바르지 않음");
        if (seen.IsSystem || TaskPaths.IsUnder(seen.Path, scan.SystemPrefix) || TaskPaths.IsUnder(seen.Path, ScheduledTaskScanner.WindowsSystemPrefix))
            return ChangeOutcome.Refused("Windows 시스템 작업은 끄지 않음");
        if (!seen.CanToggle) return ChangeOutcome.Refused(seen.Note ?? "바꿀 수 없는 작업");
        if (!TaskPaths.IsUnder(seen.Path, scan.Root.EndsWith('\\') ? scan.Root : scan.Root + "\\")) return ChangeOutcome.Refused("스캔한 폴더 밖의 작업");
        return Toggle(seen.Path, seen.Name, enable, scan.SystemPrefix, expectedFingerprint: seen.Fingerprint, expectedEnabled: seen.Enabled, undoOf: null);
    }

    /// <summary>
    /// 기록 하나를 되돌린다. 기록은 변조될 수 있으므로 경로는 절대 경로만 받고, 연 작업의 실제 경로 · 실행 계정을 다시 검사한다.
    /// <paramref name="systemPrefix"/>는 시험이 시스템 폴더를 바꿔 끼울 때만 준다(<c>\Microsoft\</c>는 항상 거부).
    /// </summary>
    public ChangeOutcome Undo(string changeId, string? systemPrefix = null)
    {
        Reconcile(systemPrefix);
        var record = _journal.Undoable().FirstOrDefault(r => r.Id == changeId);
        if (record is null) return ChangeOutcome.Refused("되돌릴 수 있는 기록이 없음");
        if (record.Kind != ChangeKind.scheduledTask) return ChangeOutcome.Refused("예약 작업 기록이 아님");
        if (!TaskPaths.IsAbsolute(record.Target)) return ChangeOutcome.Refused("기록의 작업 경로가 올바르지 않음");
        if (TaskPaths.IsUnder(record.Target, ScheduledTaskScanner.WindowsSystemPrefix)) return ChangeOutcome.Refused("Windows 시스템 작업은 바꾸지 않음");
        if (record.Before is not ("enabled" or "disabled") || record.After is not ("enabled" or "disabled") || record.Before == record.After)
            return ChangeOutcome.Refused("기록이 손상됨");
        return Toggle(record.Target, record.Display, record.Before == "enabled", systemPrefix ?? ScheduledTaskScanner.WindowsSystemPrefix,
            expectedFingerprint: null, expectedEnabled: record.After == "enabled", undoOf: record.Id);
    }

    /// <summary>
    /// 결과 줄을 못 쓴(pending으로 남은) 기록을 마저 정리한다: 지금 상태가 기록의 After면 done(되돌릴 수 있게), Before면 failed.
    /// 정리한 개수를 돌려준다.
    /// </summary>
    public int Reconcile(string? systemPrefix = null)
    {
        var pending = _journal.Pending().Where(r => r.Kind == ChangeKind.scheduledTask).ToList();
        if (pending.Count == 0) return 0;
        int fixedCount = 0;
        try
        {
            var states = ComSupport.RunMta(() =>
            {
                var service = TaskSchedulerSession.Connect();
                ComSupport.Check(service.GetFolder("\\", out var root), "작업 폴더 열기");
                var map = new Dictionary<string, bool?>();
                foreach (var r in pending)
                {
                    bool? enabled = null;
                    if (TaskPaths.IsAbsolute(r.Target) && root!.GetTask(r.Target, out var t) >= 0 && t is not null && t.GetEnabled(out short e) >= 0)
                        enabled = e != 0;
                    map[r.Id] = enabled;
                }
                return map;
            });
            foreach (var r in pending)
            {
                if (states[r.Id] is not { } on) continue;
                string now = on ? "enabled" : "disabled";
                string? status = now == r.After ? "done" : now == r.Before ? "failed" : null;
                if (status is null) continue;
                _journal.Append(r with { Status = status, Note = "결과 줄이 없어 나중에 상태를 확인해 정리함" });
                fixedCount++;
            }
        }
        catch (Exception e) when (e is ComCallException or IOException or UnauthorizedAccessException) { }
        return fixedCount;
    }

    private ChangeOutcome Toggle(string path, string display, bool enable, string systemPrefix, string? expectedFingerprint, bool expectedEnabled, string? undoOf)
    {
        if (!TaskPaths.IsAbsolute(path)) return ChangeOutcome.Refused("작업 경로가 올바르지 않음");
        try
        {
            return ComSupport.RunMta(() =>
            {
                var service = TaskSchedulerSession.Connect();
                ComSupport.Check(service.GetFolder("\\", out var root), "작업 폴더 열기");
                int hr = root!.GetTask(path, out var task);
                if (hr < 0 || task is null) return ChangeOutcome.Refused("작업이 사라짐(다시 스캔하세요)");
                var now = new ScheduledTaskScanner("\\", systemPrefix).Read(task, "");
                if (now is null) return ChangeOutcome.Refused("작업을 다시 읽을 수 없음");
                // 연 작업의 실제 경로로 다시 검사한다(상대 경로 · 대소문자 변형 · 기록 변조 대비)
                if (!TaskPaths.IsAbsolute(now.Path) || !string.Equals(now.Path, path, StringComparison.OrdinalIgnoreCase))
                    return ChangeOutcome.Refused("작업 경로가 기록과 다름");
                if (now.IsSystem || TaskPaths.IsUnder(now.Path, ScheduledTaskScanner.WindowsSystemPrefix) || TaskPaths.IsUnder(now.Path, systemPrefix))
                    return ChangeOutcome.Refused("Windows 시스템 작업은 바꾸지 않음");
                if (!now.CanToggle) return ChangeOutcome.Refused(now.Note ?? "바꿀 수 없는 작업");
                if (expectedFingerprint is not null && now.Fingerprint != expectedFingerprint) return ChangeOutcome.Refused("작업 내용이 바뀜(다시 스캔하세요)");
                if (now.Enabled != expectedEnabled)
                    return undoOf is null ? ChangeOutcome.Refused("그 사이 상태가 바뀜(다시 스캔하세요)") : ChangeOutcome.Refused("그 뒤에 다시 바뀌어 되돌리지 않음");
                if (now.Enabled == enable) return new ChangeOutcome(false, enable ? "이미 사용 중" : "이미 사용 안 함");

                var record = new ChangeRecord
                {
                    Id = ChangeJournal.NewId(), At = DateTimeOffset.Now, Kind = ChangeKind.scheduledTask, Target = now.Path, Display = display,
                    Location = now.Path, Before = now.Enabled ? "enabled" : "disabled", After = enable ? "enabled" : "disabled", UndoOf = undoOf,
                };
                try { _journal.Append(record); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return ChangeOutcome.Refused($"되돌리기 기록을 쓰지 못해 바꾸지 않음: {e.Message}");
                }
                hr = task.PutEnabled(enable ? TaskSchedulerCom.VARIANT_TRUE : TaskSchedulerCom.VARIANT_FALSE);
                string? error = hr >= 0 ? null : hr == ComSupport.E_ACCESSDENIED ? "권한 없음(관리자 · 다른 사용자가 만든 작업)" : $"바꿀 수 없음(0x{hr:X8})";
                if (error is null && (root.GetTask(now.Path, out var again) < 0 || again is null || again.GetEnabled(out short e2) < 0 || (e2 != 0) != enable))
                    error = "바꾼 뒤 확인에 실패";
                try { _journal.Append(record with { Status = error is null ? "done" : "failed", Note = error }); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* pending으로 남고 Reconcile이 나중에 정리한다 */ }
                return error is null ? new ChangeOutcome(true, null, record.Id) : ChangeOutcome.Refused(error);
            });
        }
        catch (ComCallException e)
        {
            return ChangeOutcome.Refused(e.Message);
        }
    }
}
