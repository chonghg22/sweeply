namespace Sweeply.Core.PcCare;

/// <summary>켬/끔 · 되돌리기 결과</summary>
public sealed record ChangeOutcome(bool Changed, string? Reason, string? ChangeId = null)
{
    public static ChangeOutcome Refused(string reason) => new(false, reason);
}

/// <summary>
/// 시작 프로그램 켜기 · 끄기(작업 관리자와 같은 StartupApproved 방식) · 되돌리기.
/// 입구는 "스캔 결과 + 항목 ID"뿐이다. 바꾸기 직전에 같은 뿌리를 다시 읽어 그 항목이 그대로인지 확인하고,
/// 원래 값을 되돌리기 기록에 먼저 적은 뒤 바꾼다. Run 값 · 시작 폴더 파일은 바꾸거나 지우지 않는다.
/// 모든 사용자 항목(HKLM · 공용 시작 폴더)과 RunOnce는 바꾸지 않는다.
/// </summary>
public sealed class StartupManager
{
    private readonly ChangeJournal _journal;
    private readonly Func<DateTimeOffset> _now;

    public StartupManager(ChangeJournal journal, Func<DateTimeOffset>? now = null)
    {
        _journal = journal;
        _now = now ?? (() => DateTimeOffset.Now);
    }

    public ChangeOutcome SetEnabled(StartupScanResult scan, string itemId, bool enable)
    {
        if (scan.Item(itemId) is not { } seen) return ChangeOutcome.Refused("스캔 결과에 없는 항목");
        var fresh = new StartupScanner(scan.Roots).Scan().Item(itemId);
        if (fresh is null) return ChangeOutcome.Refused("항목이 사라짐(다시 스캔하세요)");
        if (fresh.Command != seen.Command || fresh.Location != seen.Location) return ChangeOutcome.Refused("항목의 명령이 바뀜(다시 스캔하세요)");
        if (fresh.RequiresAdmin) return ChangeOutcome.Refused("모든 사용자 항목 — 관리자 권한이 필요해 바꾸지 않음");
        if (!fresh.CanToggle) return ChangeOutcome.Refused("켜고 끌 수 없는 항목(한 번만 실행)");
        if (!StartupApprovedValue.ToHex(fresh.ApprovedRaw).Equals(StartupApprovedValue.ToHex(seen.ApprovedRaw), StringComparison.Ordinal))
            return ChangeOutcome.Refused("그 사이 켬/끔 상태가 바뀜(다시 스캔하세요)");
        if (fresh.Enabled == enable) return new ChangeOutcome(false, enable ? "이미 켜져 있음" : "이미 꺼져 있음");
        if (scan.Roots.ApprovedFor(fresh.Source) is not { } target) return ChangeOutcome.Refused("켬/끔 값의 위치를 알 수 없음");

        byte[] after = enable ? StartupApprovedValue.Enabled() : StartupApprovedValue.Disabled(_now());
        return Apply(new ChangeRecord
        {
            Id = ChangeJournal.NewId(),
            At = _now(),
            Kind = ChangeKind.startup,
            Target = fresh.Id,
            Display = fresh.Name,
            Location = target.Root.Hive == Microsoft.Win32.RegistryHive.CurrentUser ? "HKCU\\" + target.ApprovedKey : "HKLM\\" + target.ApprovedKey,
            ValueName = fresh.Name,
            Before = StartupApprovedValue.ToHex(fresh.ApprovedRaw),
            After = StartupApprovedValue.ToHex(after),
        }, target.Root.Hive, target.ApprovedKey, fresh.ApprovedRaw, after);
    }

    /// <summary>
    /// 기록 하나를 원래대로 되돌린다. 지금 값이 그 기록이 쓴 값과 같을 때만(그 사이 다른 곳에서 바꿨으면 건드리지 않음).
    /// 원래 값이 "없음"이었으면 켜짐 값(<c>02…</c>)을 쓴다 — Windows는 둘을 똑같이 켜짐으로 본다(값을 지우지 않는다).
    /// </summary>
    public ChangeOutcome Undo(string changeId, StartupRoots? roots = null)
    {
        Reconcile(roots);
        var record = _journal.Undoable().FirstOrDefault(r => r.Id == changeId);
        if (record is null) return ChangeOutcome.Refused("되돌릴 수 있는 기록이 없음");
        if (record.Kind != ChangeKind.startup) return ChangeOutcome.Refused("시작 프로그램 기록이 아님");
        var scan = new StartupScanner(roots).Scan();
        var item = scan.Item(record.Target);
        if (item is null) return ChangeOutcome.Refused("항목이 사라짐 — 되돌릴 것이 없음");
        // 기록의 값 이름은 대조용으로만 쓰고, 실제로 쓰는 이름은 방금 스캔한 항목의 이름이다
        if (!string.Equals(record.ValueName, item.Name, StringComparison.OrdinalIgnoreCase)) return ChangeOutcome.Refused("기록과 항목 이름이 다름");
        if (item.RequiresAdmin || !item.CanToggle) return ChangeOutcome.Refused("바꿀 수 없는 항목");
        if (scan.Roots.ApprovedFor(item.Source) is not { } target) return ChangeOutcome.Refused("켬/끔 값의 위치를 알 수 없음");
        string location = (target.Root.Hive == Microsoft.Win32.RegistryHive.CurrentUser ? "HKCU\\" : "HKLM\\") + target.ApprovedKey;
        if (!string.Equals(location, record.Location, StringComparison.OrdinalIgnoreCase)) return ChangeOutcome.Refused("기록과 위치가 다름");
        if (StartupApprovedValue.ToHex(item.ApprovedRaw) != record.After) return ChangeOutcome.Refused("그 뒤에 다시 바뀌어 되돌리지 않음");
        byte[] restore;
        try { restore = StartupApprovedValue.FromHex(record.Before) ?? StartupApprovedValue.Enabled(); }
        catch (FormatException) { return ChangeOutcome.Refused("기록이 손상됨(원래 값을 읽을 수 없음)"); }
        return Apply(new ChangeRecord
        {
            Id = ChangeJournal.NewId(),
            At = _now(),
            Kind = ChangeKind.startup,
            Target = record.Target,
            Display = record.Display,
            Location = record.Location,
            ValueName = item.Name,
            Before = record.After,
            After = StartupApprovedValue.ToHex(restore),
            UndoOf = record.Id,
            Note = record.Before == "absent" ? "원래 값이 없었음 — 같은 뜻인 켜짐 값으로 되돌림" : null,
        }, target.Root.Hive, target.ApprovedKey, item.ApprovedRaw, restore);
    }

    /// <summary>
    /// 결과 줄 없이 pending으로 남은 기록을 정리한다: 지금 값이 기록의 After면 done(되돌릴 수 있게), Before면 failed. 정리한 개수.
    /// </summary>
    public int Reconcile(StartupRoots? roots = null)
    {
        var pending = _journal.Pending().Where(r => r.Kind == ChangeKind.startup).ToList();
        if (pending.Count == 0) return 0;
        var scan = new StartupScanner(roots).Scan();
        int n = 0;
        foreach (var r in pending)
        {
            if (scan.Item(r.Target) is not { } item || !string.Equals(r.ValueName, item.Name, StringComparison.OrdinalIgnoreCase)) continue;
            string now = StartupApprovedValue.ToHex(item.ApprovedRaw);
            string? status = now == r.After ? "done" : now == r.Before ? "failed" : null;
            if (status is null) continue;
            try { _journal.Append(r with { Status = status, Note = "결과 줄이 없어 나중에 값을 확인해 정리함" }); n++; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { break; }
        }
        return n;
    }

    private ChangeOutcome Apply(ChangeRecord record, Microsoft.Win32.RegistryHive hive, string key, byte[]? expected, byte[] value)
    {
        try { _journal.Append(record); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ChangeOutcome.Refused($"되돌리기 기록을 쓰지 못해 바꾸지 않음: {e.Message}");
        }
        string? error = StartupSwitch.Write(hive, key, record.ValueName!, expected, value);
        try { _journal.Append(record with { Status = error is null ? "done" : "failed", Note = error ?? record.Note }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 값은 바뀌었고 pending 줄이 남는다 */ }
        return error is null ? new ChangeOutcome(true, null, record.Id) : ChangeOutcome.Refused(error);
    }
}
