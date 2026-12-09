using System.Text.Json.Nodes;
using Sweeply.Core;

namespace Sweeply.Mcp;

/// <summary>
/// 지우는 도구 세 개의 공통 흐름(맥과 같다): 검사 → 미리보기(토큰) → 토큰 확인 → <b>확인 창</b> → <see cref="Cleaner"/>로 실행.
/// 경로는 받지 않는다. 이 프로세스의 스캔 ID와 그 안의 항목 ID만 받고, 실제 경로 검사는 Cleaner · PathGuard가 다시 한다.
/// </summary>
internal sealed partial class ToolKit
{
    private sealed record Entry(string ServerId, string CoreId, string Name, string Line, string Path, long Size, string Grade, string? Note, bool IsRecycleBin = false);

    private sealed record RemovalSpec(string Tool, string ScanKey, string IdsKey, StoredScan.Kinds Kind, string RescanTool,
        string ActionTitle, string ConfirmLabel, bool Permanent, string[] FixedWarnings);

    private ToolOutput CleanJunk(Arguments args, CallContext context)
    {
        var spec = new RemovalSpec("clean_junk", "scan_id", "item_ids", StoredScan.Kinds.junk, "scan_junk", "정크 정리", "지우기", true,
            ["Deleted items are removed permanently. They do not go to the Recycle Bin and cannot be restored."]);
        return PerformRemoval(spec, args, context,
            (scan, coreIds) => coreIds.Select(id =>
            {
                var item = scan.Junk!.Item(id) ?? throw new ToolFailure("Item disappeared from the scan.");
                string title = item.Category.Title();
                bool recycleBin = item.Category == JunkCategory.recycleBin;
                string name = recycleBin || string.Equals(item.Name, title, StringComparison.Ordinal) ? item.Name : $"{title} · {item.Name}";
                return new Entry(scan.ServerIds[id], id, item.Name, ConfirmationRequest.CleanLine(name), item.DisplayPath, item.Size,
                    JunkGrade(item), item.Note ?? item.Category.Summary(), recycleBin);
            }).ToList(),
            (scan, coreIds) => Env.Cleaner.Clean(coreIds.ToHashSet(StringComparer.Ordinal), scan.Junk!, context.IsCancelled));
    }

    private ToolOutput MoveFiles(Arguments args, CallContext context)
    {
        var spec = new RemovalSpec("move_files_to_trash", "scan_id", "file_ids", StoredScan.Kinds.large_files, "find_large_files",
            "큰 파일 휴지통 이동", "휴지통으로 옮기기", false,
            ["Files go to the Recycle Bin. The user can restore them until the Recycle Bin is emptied; space is freed only after emptying it. Files the Recycle Bin cannot take are skipped, never deleted permanently."]);
        return PerformRemoval(spec, args, context,
            (scan, coreIds) => coreIds.Select(id =>
            {
                var f = scan.Large!.File(id) ?? throw new ToolFailure("File disappeared from the scan.");
                return new Entry(scan.ServerIds[id], id, f.Name, ConfirmationRequest.PathLine(f.Id), f.Id, f.Size, "trash", null);
            }).ToList(),
            (scan, coreIds) => Env.Cleaner.MoveToRecycleBin(coreIds.ToHashSet(StringComparer.Ordinal), scan.Large!, context.IsCancelled));
    }

    /// <summary>
    /// Windows 앱 제거 엔진(공식 언인스톨러 실행 · MSIX 제거)이 들어올 때까지 지원하지 않는다. 인자 모양만 보고 늘 거부한다 —
    /// 토큰도 만들지 않고, 확인 창도 띄우지 않고, 아무것도 지우지 않는다.
    /// </summary>
    private static ToolOutput UninstallApp(Arguments args)
    {
        args.String("plan_id", required: true, maxLength: 200);
        args.StringArray("item_ids", required: true, maxCount: 500);
        args.Bool("allow_caution", false);
        args.String("confirm_token", maxLength: 200);
        return new(new JsonObject
        {
            ["status"] = "refused",
            ["summary"] = "uninstall_app is not available on Windows yet. Nothing was removed. Tell the user to uninstall the app from Settings > Apps (or from Sweeply's Apps page when it is available).",
        }, IsError: true);
    }

    private ToolOutput PerformRemoval(RemovalSpec spec, Arguments args, CallContext context,
        Func<StoredScan, List<string>, List<Entry>> makeEntries, Func<StoredScan, List<string>, CleanReport> execute)
    {
        string scanId = args.String(spec.ScanKey, required: true, maxLength: 200)!;
        var requested = args.StringArray(spec.IdsKey, required: true, maxCount: spec.Kind == StoredScan.Kinds.junk ? 2000 : 1000);
        bool allowCaution = spec.Kind != StoredScan.Kinds.large_files && args.Bool("allow_caution", false);
        string? tokenValue = args.String("confirm_token", maxLength: 200);

        // 1. 이 프로세스가 만든 결과인지
        var scan = Store.Find(scanId, Env.Now(), out _)
            ?? throw new ToolFailure($"Unknown or expired {spec.ScanKey}. Results are kept for {(int)Env.ScanLifetime.TotalMinutes} minutes in this server process only. Call {spec.RescanTool} again.");
        if (scan.Kind != spec.Kind)
            throw new ToolFailure($"{spec.ScanKey} {scanId} is a {scan.Kind} result; {spec.Tool} needs a result from {spec.RescanTool}.");

        // 2. 항목 ID가 모두 이 결과의 것인지(경로 · 다른 스캔의 ID · 이미 처리한 ID 거부)
        var ids = requested.Distinct(StringComparer.Ordinal).ToList();
        var problems = new List<string>();
        var coreIds = new List<string>();
        foreach (var id in ids)
        {
            if (scan.CoreIds.TryGetValue(id, out var coreId))
            {
                if (Store.IsProcessed(scan, id)) problems.Add($"{id}: already processed; scan again");
                else coreIds.Add(coreId);
            }
            else if (id.LastIndexOf('@') is var at and >= 0 && id[(at + 1)..] != scan.Tag) problems.Add($"{id}: belongs to a different scan");
            else problems.Add($"{id}: not in this result");
        }
        if (problems.Count > 0)
            throw new ToolFailure("Rejected, nothing was removed. " + string.Join("; ", problems.Take(10))
                                  + (problems.Count > 10 ? $"; and {problems.Count - 10} more" : "") + ".");
        var entries = makeEntries(scan, coreIds);

        // 3. 등급 규칙
        var infoOnly = entries.Where(e => e.Grade == "info_only").ToList();
        if (infoOnly.Count > 0)
            throw new ToolFailure("Rejected, nothing was removed. These items are info_only and cannot be removed with Sweeply: "
                                  + string.Join(", ", infoOnly.Select(e => $"{e.ServerId} ({e.Name})")) + ".");
        var caution = entries.Where(e => e.Grade == "caution").OrderByDescending(e => e.IsRecycleBin).ToList();
        if (caution.Count > 0 && !allowCaution)
            throw new ToolFailure("Rejected, nothing was removed. These items are graded caution and need allow_caution: true, which you should set only if the user explicitly asked for them: "
                                  + string.Join(", ", caution.Take(20).Select(e => $"{e.ServerId} ({e.Name})")) + ".");

        long total = entries.Sum(e => e.Size);
        var warnings = spec.FixedWarnings.Concat(caution.Select(e => $"{e.Name}: {e.Note ?? "graded caution"}")).ToList();

        // 4. 토큰이 없으면 미리보기만
        if (tokenValue is null)
        {
            var token = Store.IssueToken(spec.Tool, scan.Id, ids, allowCaution, Env.Now(), Env.TokenLifetime);
            return Preview(spec, scan, ids, allowCaution, entries, total, warnings, token);
        }

        // 5. 토큰 확인(한 번만 쓰인다)
        if (CooldownReason() is { } wait) throw new ToolFailure(wait);
        switch (Store.Redeem(tokenValue, spec.Tool, scan.Id, ids, allowCaution, Env.Now()))
        {
            case ScanStore.TokenError.None: break;
            case ScanStore.TokenError.Mismatch:
                throw new ToolFailure($"confirm_token does not match this selection (it was issued for a different {spec.ScanKey}, item list or allow_caution). The token is now used up. Nothing was removed. Call {spec.Tool} without confirm_token for a new preview and show it to the user.");
            default:
                throw new ToolFailure($"confirm_token is unknown, expired or already used. Nothing was removed. Call {spec.Tool} without confirm_token for a new preview and show it to the user.");
        }
        if (context.IsCancelled()) return Cancelled("request_cancelled");

        // 6. 사람이 이 PC의 확인 창에서 눌러야 한다(비대화형 세션이면 확인자가 띄우지 않고 거부한다)
        var request = new ConfirmationRequest
        {
            ClientName = ConfirmationRequest.DisplayName(context.ClientName),
            ActionTitle = spec.ActionTitle,
            ConfirmLabel = spec.ConfirmLabel,
            Permanent = spec.Permanent,
            Lines = entries.OrderByDescending(e => e.IsRecycleBin).Select(e => (e.Line, Format.Bytes(e.Size))).ToList(),
            ItemCount = entries.Count,
            TotalBytes = total,
            Warnings = caution.Select(e => ConfirmationRequest.CleanLine($"{e.Name}: 주의 항목이에요. {e.Note}", 120)).ToList(),
            Timeout = Env.ConfirmationTimeout,
        };
        ConfirmationResult answer;
        try { answer = Env.Confirmer.Confirm(request); }
        catch (Exception e) { answer = ConfirmationResult.Unavailable($"확인 창 오류({e.GetType().Name})"); }
        switch (answer.Outcome)
        {
            case ConfirmationOutcome.Approved:
                break;
            case ConfirmationOutcome.Cancelled:
                NoteCancelled();
                return Cancelled("user_cancelled");
            case ConfirmationOutcome.TimedOut:
                NoteCancelled();
                return Cancelled("timed_out");
            default:
                return new(new JsonObject
                {
                    ["status"] = "refused",
                    ["summary"] = $"Nothing was removed: the confirmation dialog could not be shown on this PC ({answer.Reason ?? "unknown reason"}). Sweeply only removes files after the user confirms on screen, so removal is refused in sessions without a visible screen (services, SSH, disconnected remote sessions, a locked screen).",
                    ["reason"] = "confirmation_unavailable",
                }, IsError: true);
        }
        // 확인하는 동안 요청이 취소됐으면 하지 않는다
        if (context.IsCancelled()) return Cancelled("request_cancelled");

        // 7. 실행(모든 경로는 Cleaner · PathGuard를 거친다)
        var report = execute(scan, coreIds);
        Store.MarkProcessed(scan, ids);
        return Done(spec, report, entries.Count);
    }

    private string? CooldownReason()
    {
        lock (_lock)
        {
            if (_lastCancelledAt is not { } last) return null;
            var wait = Env.CancelCooldown - (Env.Now() - last);
            if (wait <= TimeSpan.Zero) return null;
            return $"The user just cancelled a confirmation dialog. Nothing was removed. Do not retry on your own; ask the user first (try again in {(int)Math.Ceiling(wait.TotalSeconds)} seconds if they want to).";
        }
    }

    private void NoteCancelled()
    {
        lock (_lock) _lastCancelledAt = Env.Now();
    }

    private ToolOutput Preview(RemovalSpec spec, StoredScan scan, List<string> ids, bool allowCaution, List<Entry> entries, long total,
        List<string> warnings, ConfirmToken token)
    {
        string verb = spec.Permanent ? "permanently deleted" : "moved to the Recycle Bin";
        var echo = new JsonObject { [spec.ScanKey] = scan.Id, [spec.IdsKey] = Strings(ids) };
        if (spec.Kind != StoredScan.Kinds.large_files) echo["allow_caution"] = allowCaution;
        echo["confirm_token"] = token.Token;
        var o = new JsonObject
        {
            ["status"] = "preview",
            ["summary"] = $"Preview only — nothing has been removed yet. {entries.Count} items, {Format.Bytes(total)} in total, would be {verb}. "
                          + $"Show this to the user and ask for consent before calling {spec.Tool} again with confirm_token.",
            ["action"] = spec.Permanent ? "delete_permanently" : "move_to_recycle_bin",
            ["item_count"] = entries.Count,
        };
        Bytes(o, "total", total);
        o["items"] = new JsonArray(entries.Take(200).Select(e =>
        {
            var item = new JsonObject { ["id"] = e.ServerId, ["name"] = e.Name, ["path"] = e.Path, ["size_bytes"] = e.Size, ["size"] = Format.Bytes(e.Size) };
            if (e.Grade != "trash") item["grade"] = e.Grade;
            if (e.Note is not null) item["what_you_lose"] = e.Note;
            return (JsonNode?)item;
        }).ToArray());
        o["warnings"] = Strings(warnings);
        o["confirm_token"] = token.Token;
        o["token_expires_in_seconds"] = (int)Env.TokenLifetime.TotalSeconds;
        o["next_step"] = $"If the user agrees, call {spec.Tool} with exactly these arguments. A Windows dialog will then ask the user on screen; nothing is removed unless they click \"{spec.ConfirmLabel}\". Cancel is the default and the dialog cancels itself after {(int)Env.ConfirmationTimeout.TotalSeconds} seconds.";
        o["confirm_call_arguments"] = echo;
        return new(o);
    }

    private static ToolOutput Cancelled(string reason) => new(new JsonObject
    {
        ["status"] = "cancelled",
        ["summary"] = reason switch
        {
            "timed_out" => "The user did not answer the confirmation dialog in time, so it was cancelled. Nothing was removed. Do not retry unless the user asks.",
            "request_cancelled" => "The request was cancelled. Nothing was removed.",
            _ => "The user cancelled in the confirmation dialog. Nothing was removed. Do not retry unless the user asks.",
        },
        ["reason"] = reason,
    });

    private static ToolOutput Done(RemovalSpec spec, CleanReport report, int selected)
    {
        string summary = spec.Permanent
            ? $"Cleaned {selected} selected items: deleted {report.ProcessedCount} files and folders, freeing {Format.Bytes(report.FreedBytes)}."
            : $"Moved {report.ProcessedCount - report.PermanentlyDeleted.Count} of {selected} selected files ({Format.Bytes(report.TrashedBytes)}) to the Recycle Bin. Space is freed when the Recycle Bin is emptied.";
        if (report.SkippedItems.Count > 0) summary += $" Skipped {report.SkippedItems.Count} (see skipped for reasons).";
        if (report.PermanentlyDeleted.Count > 0) summary += $" Warning: {report.PermanentlyDeleted.Count} file(s) did not go to the Recycle Bin and were deleted permanently (see permanently_deleted).";
        if (report.Notes.Count > 0) summary += " Also: " + string.Join(" ", report.Notes);
        var o = new JsonObject
        {
            ["status"] = "done",
            ["summary"] = summary,
            ["selected_count"] = selected,
            ["processed_count"] = report.ProcessedCount,
        };
        Bytes(o, "freed", report.FreedBytes);
        Bytes(o, "trashed", report.TrashedBytes);
        o["skipped_count"] = report.SkippedItems.Count;
        o["skipped"] = new JsonArray(report.SkippedItems.Take(100).Select(s => (JsonNode?)new JsonObject { ["path"] = s.Path, ["reason"] = s.Reason }).ToArray());
        o["permanently_deleted"] = Strings(report.PermanentlyDeleted);
        return new(o);
    }
}
