using System.Security.Cryptography;
using Sweeply.Core;

namespace Sweeply.Mcp;

/// <summary>
/// 이 서버 프로세스가 만든 스캔 결과 · 제거 계획. 메모리에만 두고 정해진 시간이 지나면 버린다(맥 <c>ScanStore</c>와 같다).
/// 지우는 도구는 경로를 받지 않는다. 여기 들어 있는 결과의 ID와 그 안의 항목 ID만 받는다.
/// 항목 ID에는 스캔마다 다른 꼬리표(<c>j3@a1b2c3</c>)가 붙어 다른 스캔의 ID는 받지 않는다.
/// </summary>
internal sealed class StoredScan
{
    public enum Kinds { junk, large_files, app_plan }

    public required string Id { get; init; }
    public required string Tag { get; init; }
    public required Kinds Kind { get; init; }
    public JunkScanResult? Junk { get; init; }
    public LargeFileScanResult? Large { get; init; }
    public AppPlan? Plan { get; init; }
    public required DateTimeOffset Created { get; init; }
    public required DateTimeOffset Expires { get; init; }
    /// <summary>서버 항목 ID → Core 항목 ID</summary>
    public required IReadOnlyDictionary<string, string> CoreIds { get; init; }
    /// <summary>Core 항목 ID → 서버 항목 ID</summary>
    public required IReadOnlyDictionary<string, string> ServerIds { get; init; }
    /// <summary>이미 지우거나 옮긴 항목(서버 ID)</summary>
    public HashSet<string> Processed { get; } = [];
}

/// <summary>Windows 앱 제거 계획(지금은 앱 하나 — 공식 언인스톨러 또는 MSIX 제거. 잔여물은 아직 없다).</summary>
internal sealed record AppPlan(AppEntry App);

/// <summary>미리보기 때 만든 실행 허락표. 한 번만 쓰이고, 정해진 시간이 지나면 끝나며, 그 선택 내용에 묶인다.</summary>
internal sealed record ConfirmToken(string Token, string Tool, string ScanId, string[] ItemIds, bool AllowCaution, DateTimeOffset Expires);

internal sealed class ScanStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, StoredScan> _scans = [];
    private readonly Dictionary<string, ConfirmToken> _tokens = [];
    public const int Capacity = 24;

    public StoredScan Add(StoredScan.Kinds kind, string prefix, string itemPrefix, IReadOnlyList<string> coreIds, DateTimeOffset now, TimeSpan lifetime,
        JunkScanResult? junk = null, LargeFileScanResult? large = null, AppPlan? plan = null)
    {
        string random = RandomHex(12);
        string tag = random[..6];
        var toCore = new Dictionary<string, string>(StringComparer.Ordinal);
        var toServer = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < coreIds.Count; i++)
        {
            string serverId = $"{itemPrefix}{i + 1}@{tag}";
            toCore[serverId] = coreIds[i];
            toServer[coreIds[i]] = serverId;
        }
        var scan = new StoredScan
        {
            Id = $"{prefix}_{random}", Tag = tag, Kind = kind, Junk = junk, Large = large, Plan = plan,
            Created = now, Expires = now + lifetime, CoreIds = toCore, ServerIds = toServer,
        };
        lock (_lock)
        {
            Purge(now);
            _scans[scan.Id] = scan;
            if (_scans.Count > Capacity)
            {
                var oldest = _scans.Values.MinBy(s => s.Created)!;
                _scans.Remove(oldest.Id);
            }
        }
        return scan;
    }

    public enum LookupError { None, Unknown, Expired }

    public StoredScan? Find(string id, DateTimeOffset now, out LookupError error)
    {
        lock (_lock)
        {
            if (!_scans.TryGetValue(id, out var scan)) { error = LookupError.Unknown; return null; }
            if (scan.Expires <= now)
            {
                _scans.Remove(id);
                error = LookupError.Expired;
                return null;
            }
            error = LookupError.None;
            return scan;
        }
    }

    public void MarkProcessed(StoredScan scan, IEnumerable<string> ids)
    {
        lock (_lock) scan.Processed.UnionWith(ids);
    }

    public bool IsProcessed(StoredScan scan, string id)
    {
        lock (_lock) return scan.Processed.Contains(id);
    }

    public ConfirmToken IssueToken(string tool, string scanId, IEnumerable<string> itemIds, bool allowCaution, DateTimeOffset now, TimeSpan lifetime)
    {
        var token = new ConfirmToken("ct_" + RandomHex(16), tool, scanId, itemIds.Order(StringComparer.Ordinal).ToArray(), allowCaution, now + lifetime);
        lock (_lock)
        {
            Purge(now);
            _tokens[token.Token] = token;
        }
        return token;
    }

    public enum TokenError { None, Unknown, Expired, Mismatch }

    /// <summary>토큰을 꺼내 바로 없앤다(맞든 틀리든 한 번만 쓰인다). 선택 내용이 다르면 <see cref="TokenError.Mismatch"/>.</summary>
    public TokenError Redeem(string value, string tool, string scanId, IEnumerable<string> itemIds, bool allowCaution, DateTimeOffset now)
    {
        ConfirmToken? token;
        lock (_lock)
        {
            if (!_tokens.Remove(value, out token)) return TokenError.Unknown;
        }
        if (token.Expires <= now) return TokenError.Expired;
        if (token.Tool != tool || token.ScanId != scanId || token.AllowCaution != allowCaution
            || !token.ItemIds.SequenceEqual(itemIds.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            return TokenError.Mismatch;
        return TokenError.None;
    }

    private void Purge(DateTimeOffset now)
    {
        foreach (var k in _scans.Where(kv => kv.Value.Expires <= now).Select(kv => kv.Key).ToList()) _scans.Remove(k);
        foreach (var k in _tokens.Where(kv => kv.Value.Expires <= now).Select(kv => kv.Key).ToList()) _tokens.Remove(k);
    }

    public static string RandomHex(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));
}
