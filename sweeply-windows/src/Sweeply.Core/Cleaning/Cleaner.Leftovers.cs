namespace Sweeply.Core;

// 앱 남은 흔적 정리: 파일 · 폴더 · 바로가기는 휴지통으로, 레지스트리 키는 .reg로 백업한 뒤 지운다.
public sealed partial class Cleaner
{
    /// <summary>시험 · 도우미: 정리 직전 다시 찾을 때 쓸 설치된 앱 목록(없으면 환경의 레지스트리에서 새로 읽는다)</summary>
    internal Func<AppInventoryResult>? InventoryForLeftovers { get; set; }

    /// <summary>
    /// 남은 흔적 스캔 결과에서 고른 항목을 정리한다. <paramref name="admin"/>이 false면 사용자 항목만(앱 본체, 관리자 권한 없음),
    /// true면 관리자 항목만(UAC 도우미 안에서만 부른다).
    /// <list type="number">
    /// <item>결과 객체를 믿지 않는다: 같은 앱으로 <b>다시 찾고</b>, 다시 찾은 결과에 같은 ID로 있는 항목만 정리한다(위치도 다시 찾은 쪽 것).</item>
    /// <item>앱이 아직 설치돼 있으면 아무것도 하지 않는다.</item>
    /// <item>정리하지 않는 항목(고르지 않음 · 막힘 · 판정 바뀜)을 품은 폴더 · 키는 통째로 정리하지 않는다. 그 안의 고른 항목만 따로 정리한다.</item>
    /// <item>파일 · 폴더는 <see cref="PathGuard"/>로 다시 검사하고 휴지통으로만 옮긴다(영구 삭제로 대신하지 않는다).</item>
    /// <item>레지스트리는 허용 목록 · 링크 검사를 다시 하고, .reg 백업을 쓰고 다시 읽어 확인한 뒤에만, 백업한 내용과 같을 때만 지운다.</item>
    /// </list>
    /// </summary>
    public LeftoverCleanReport CleanLeftovers(IReadOnlySet<string> itemIds, LeftoverScanResult result, bool admin, Func<bool>? isCancelled = null)
    {
        var env = _leftovers ?? throw new InvalidOperationException("남은 흔적 정리는 LeftoverEnvironment로 만든 Cleaner에서만");
        var outcomes = new List<LeftoverOutcome>();
        var permanently = new List<string>();
        string Shown(string id) => result.Item(id)?.Display ?? id;

        var fresh = new LeftoverScanner(env, InventoryForLeftovers).Scan(result.App,
            new LeftoverScanner.Options { IncludeUser = !admin, IncludeAdmin = admin, Measure = true, BrokenApp = result.CleanableAsBroken });
        if (!fresh.CanClean)
        {
            foreach (var id in itemIds.Order(StringComparer.Ordinal))
                outcomes.Add(new LeftoverOutcome(id, Shown(id), result.Item(id)?.Kind ?? LeftoverKind.file, admin, false, "앱이 아직 설치돼 있어 정리하지 않음", 0));
            return new LeftoverCleanReport { Outcomes = outcomes };
        }

        var files = new List<LeftoverItem>();
        var keys = new List<LeftoverItem>();
        foreach (var id in itemIds.Order(StringComparer.Ordinal))
        {
            var known = result.Item(id);
            if (!LeftoverScanner.IdPattern().IsMatch(id))
            {
                outcomes.Add(new LeftoverOutcome(id, "(알 수 없는 항목)", LeftoverKind.file, admin, false, "항목 ID 꼴이 아님", 0));
                continue;
            }
            var item = fresh.Item(id);
            if (item is null)
            {
                bool otherSide = known is not null && known.RequiresAdmin != admin;
                outcomes.Add(new LeftoverOutcome(id, Shown(id), known?.Kind ?? LeftoverKind.file, known?.RequiresAdmin ?? admin, false,
                    otherSide ? (admin ? "관리자 항목이 아님" : "관리자 권한이 필요한 항목") : "다시 찾았을 때 없는 항목(이미 사라졌거나 바뀜)", 0));
                continue;
            }
            if (known is null || item.Kind != known.Kind || item.Confidence != known.Confidence || item.Warning != known.Warning
                || item.Contents != known.Contents)
            {
                // 다른 관리자 계정으로 승인하면 도우미에게는 이 사용자의 앱이 보이지 않아 함께 쓰는 곳의 판정이 늘 다르다
                outcomes.Add(new LeftoverOutcome(id, item.Display, item.Kind, item.RequiresAdmin, false,
                    "확인한 뒤 항목의 판정이 바뀌었어요 · 다시 찾아 확인해 주세요"
                    + (admin ? ". 다른 관리자 계정으로 승인했다면 다시 찾아도 같아요(그 계정에서는 이 사용자의 앱을 확인할 수 없어 함께 쓰는 곳은 그대로 둬요)" : ""), 0));
                continue;
            }
            if (item.Contents == LeftoverItem.UnreadableContents)
            {
                outcomes.Add(new LeftoverOutcome(id, item.Display, item.Kind, item.RequiresAdmin, false, "안에 든 것을 모두 확인하지 못해 통째로 정리하지 않음", 0));
                continue;
            }
            if (item.Blocked is { } blocked)
            {
                outcomes.Add(new LeftoverOutcome(id, item.Display, item.Kind, item.RequiresAdmin, false, blocked, 0));
                continue;
            }
            (item.IsRegistry ? keys : files).Add(item);
        }

        // 통째로 옮기면 정리하지 않을 항목까지 사라지는 상위 폴더 · 키는 뺀다(화면이 이미 막지만 여기서 다시 지킨다).
        // 다시 찾은 결과와 확인할 때의 결과를 모두 본다.
        var accepted = files.Concat(keys).Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var kept = fresh.Items.Where(i => !accepted.Contains(i.Id))
            .Concat(result.Items.Where(i => i.RequiresAdmin == admin && !itemIds.Contains(i.Id))).ToList();
        bool HoldsKept(LeftoverItem item)
        {
            if (kept.FirstOrDefault(item.Holds) is not { } inner) return false;
            outcomes.Add(new LeftoverOutcome(item.Id, item.Display, item.Kind, item.RequiresAdmin, false,
                $"안에 정리하지 않는 항목({inner.Display})이 있어 통째로 정리하지 않음", 0));
            return true;
        }
        files.RemoveAll(HoldsKept);
        keys.RemoveAll(HoldsKept);

        // 파일: 위가 먼저(같은 폴더 안 항목은 이미 옮긴 폴더와 함께 간다)
        var guard = env.FileGuard(admin);
        var moved = new List<string>();
        foreach (var item in files.OrderBy(f => f.Location.Length))
        {
            if (moved.Any(m => PathSyntax.IsSameOrUnder(item.Location, m)))
            {
                outcomes.Add(new LeftoverOutcome(item.Id, item.Display, item.Kind, item.RequiresAdmin, true, "상위 폴더와 함께 옮김", 0));
                continue;
            }
            var r = Remove([item.Location], Mode.MoveToRecycleBin, guard, isCancelled, allowDirectories: true, display: _ => item.Display);
            bool ok = r.ProcessedCount > 0;
            if (ok) moved.Add(item.Location);
            string? reason = r.SkippedItems.FirstOrDefault()?.Reason ?? (r.PermanentlyDeleted.Count > 0 ? "휴지통에 들어가지 않고 영구 삭제됨" : null);
            outcomes.Add(new LeftoverOutcome(item.Id, item.Display, item.Kind, item.RequiresAdmin, ok, reason, ok ? r.TrashedBytes + r.FreedBytes : 0));
            if (r.PermanentlyDeleted.Count > 0) permanently.Add(item.Display);
        }

        string? backup = null;
        if (keys.Count > 0)
        {
            if (isCancelled?.Invoke() == true)
                outcomes.AddRange(keys.Select(k => new LeftoverOutcome(k.Id, k.Display, k.Kind, k.RequiresAdmin, false, "취소됨", 0)));
            else
                backup = BackupAndDeleteKeys(env, keys, result.App.Name, outcomes);
        }
        return new LeftoverCleanReport { Outcomes = outcomes, BackupPath = backup, PermanentlyDeleted = permanently };
    }
}
