using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sweeply.Core.Elevation;

/// <summary>도우미가 연결하자마자 보내는 인사: 도우미 PID와 이번 세션 값(요청이 그대로 돌려줘야 한다).</summary>
public sealed record ElevationHello(int Version, int HelperPid, string Session);

/// <summary>도우미가 할 일 종류. 요청마다 하나만 처리하고 끝난다.</summary>
public static class ElevationOps
{
    /// <summary>관리자 영역 남은 흔적 정리(항목 ID만)</summary>
    public const string Clean = "clean";
    /// <summary>모든 사용자 설치 앱의 공식 제거 프로그램 실행(앱 정보만 — 명령은 도우미가 레지스트리에서 다시 읽어 만든다)</summary>
    public const string Uninstall = "uninstall";
}

/// <summary>
/// 앱 → 도우미 요청. 경로 · 명령은 없다: 할 일(<see cref="Op"/>), 앱 정보(다시 찾기 질의), 고른 항목 ID만.
/// <list type="bullet">
/// <item><c>clean</c>: 도우미가 이 질의로 관리자 영역을 <b>다시 찾고</b>, 다시 찾은 결과에 같은 ID로 있고 판정이 화면에서 본 것
///   (<see cref="Seen"/>)과 같은 항목만 정리한다.</item>
/// <item><c>uninstall</c>: 도우미가 <c>HKLM\…\Uninstall\&lt;KeyName&gt;</c>을 그 자리에서 다시 읽고, 이름 · 게시자가 같을 때만
///   제거 명령을 직접 만들어(MSI는 <c>msiexec /x {GUID}</c>) 셸 없이 실행한다. 항목 ID는 받지 않는다.</item>
/// </list>
/// </summary>
public sealed record ElevationRequest
{
    public int Version { get; init; } = ElevationWire.Version;
    public required string Session { get; init; }
    public string Op { get; init; } = ElevationOps.Clean;
    public required AppIdentity App { get; init; }
    public List<string>? ItemIds { get; init; }
    /// <summary>
    /// clean 전용: 고른 항목마다 사용자가 확인할 때 화면에서 본 판정. 도우미는 다시 찾은 판정이 이것과 다르면 그 항목을 건너뛴다.
    /// 거부하는 데만 쓴다(꾸며 내도 도우미의 다른 검사가 약해지지 않는다). 항목마다 꼭 하나씩 있어야 한다.
    /// </summary>
    public List<SeenItem>? Seen { get; init; }
    /// <summary>
    /// clean 전용: 제거 프로그램이 없거나 고장 난 앱(아직 목록에 있음)의 흔적 정리. 도우미가 그 앱 키의 제거 프로그램이
    /// 정말 없는지 다시 확인한 경우에만 "아직 설치됨" 거부의 예외로 받아 준다.
    /// </summary>
    public bool BrokenApp { get; init; }
}

/// <summary>확인할 때 화면에 보인 항목의 판정(위치는 없음 — 항목 ID만)</summary>
public sealed record SeenItem(string Id, LeftoverKind Kind, LeftoverConfidence Confidence, string? Warning, string? Contents = null)
{
    /// <summary>확인할 때의 스캔 결과에서 고른 항목들의 판정</summary>
    public static List<SeenItem> From(LeftoverScanResult result, IEnumerable<string> ids) =>
        ids.Select(result.Item).OfType<LeftoverItem>().Select(i => new SeenItem(i.Id, i.Kind, i.Confidence, i.Warning, i.Contents)).ToList();
}

public sealed record ElevationReply
{
    public int Version { get; init; } = ElevationWire.Version;
    /// <summary>요청을 받아들였는지(거부면 아무것도 바꾸지 않았다)</summary>
    public required bool Accepted { get; init; }
    public string? Error { get; init; }
    public List<LeftoverOutcome> Outcomes { get; init; } = [];
    public string? BackupPath { get; init; }
    public List<string> PermanentlyDeleted { get; init; } = [];
    /// <summary>uninstall: <c>started</c>(실행 직후 — 답이 하나 더 온다) · <c>finished</c>(제거 프로그램이 자식까지 끝남)</summary>
    public string? Stage { get; init; }
    /// <summary>uninstall: 띄운 제거 프로그램 PID(창 앞으로)</summary>
    public int? Pid { get; init; }
    /// <summary>uninstall: 실제로 실행한 명령(표시용)</summary>
    public string? Display { get; init; }
    /// <summary>uninstall: QuietUninstallString만 있어 창 없이 진행되는 제거</summary>
    public bool Quiet { get; init; }
    /// <summary>uninstall: 제거 프로그램의 종료 코드</summary>
    public int? ExitCode { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ElevationHello))]
[JsonSerializable(typeof(ElevationRequest))]
[JsonSerializable(typeof(ElevationReply))]
internal sealed partial class ElevationJson : JsonSerializerContext;

/// <summary>파이프 위 메시지: 4바이트 길이(리틀 엔디언) + UTF-8 JSON. 1MB를 넘으면 거부.</summary>
public static class ElevationWire
{
    public const int Version = 3;
    public const int MaxMessage = 1 << 20;
    public const string PipePrefix = "sweeply-elevate-";

    /// <summary>파이프 이름 꼴: <c>sweeply-elevate-</c> + 소문자 16진수 32자(128비트 난수)</summary>
    public static bool IsValidPipeName(string name) =>
        name.Length == PipePrefix.Length + 32 && name.StartsWith(PipePrefix, StringComparison.Ordinal)
        && name[PipePrefix.Length..].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static string NewPipeName() => PipePrefix + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
    public static string NewSession() => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    public static Task WriteAsync(Stream s, ElevationHello m, CancellationToken c) => WriteRaw(s, JsonSerializer.SerializeToUtf8Bytes(m, ElevationJson.Default.ElevationHello), c);
    public static Task WriteAsync(Stream s, ElevationRequest m, CancellationToken c) => WriteRaw(s, JsonSerializer.SerializeToUtf8Bytes(m, ElevationJson.Default.ElevationRequest), c);
    public static Task WriteAsync(Stream s, ElevationReply m, CancellationToken c) => WriteRaw(s, JsonSerializer.SerializeToUtf8Bytes(m, ElevationJson.Default.ElevationReply), c);

    public static async Task<ElevationHello?> ReadHelloAsync(Stream s, CancellationToken c) =>
        Parse(await ReadRaw(s, c).ConfigureAwait(false), ElevationJson.Default.ElevationHello);
    public static async Task<ElevationRequest?> ReadRequestAsync(Stream s, CancellationToken c) =>
        Parse(await ReadRaw(s, c).ConfigureAwait(false), ElevationJson.Default.ElevationRequest);
    public static async Task<ElevationReply?> ReadReplyAsync(Stream s, CancellationToken c) =>
        Parse(await ReadRaw(s, c).ConfigureAwait(false), ElevationJson.Default.ElevationReply);

    public static ElevationRequest? ParseRequest(byte[] utf8) => Parse(utf8, ElevationJson.Default.ElevationRequest);
    public static byte[] Serialize(ElevationRequest m) => JsonSerializer.SerializeToUtf8Bytes(m, ElevationJson.Default.ElevationRequest);

    private static T? Parse<T>(byte[]? data, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) where T : class
    {
        if (data is null) return null;
        try { return JsonSerializer.Deserialize(data, info); }
        catch (JsonException) { return null; }
    }

    private static async Task WriteRaw(Stream s, byte[] payload, CancellationToken c)
    {
        if (payload.Length > MaxMessage) throw new InvalidDataException("메시지가 너무 큼");
        var head = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(head, payload.Length);
        await s.WriteAsync(head, c).ConfigureAwait(false);
        await s.WriteAsync(payload, c).ConfigureAwait(false);
        await s.FlushAsync(c).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadRaw(Stream s, CancellationToken c)
    {
        var head = new byte[4];
        if (!await ReadExactly(s, head, c).ConfigureAwait(false)) return null;
        int len = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (len <= 0 || len > MaxMessage) return null;
        var data = new byte[len];
        return await ReadExactly(s, data, c).ConfigureAwait(false) ? data : null;
    }

    private static async Task<bool> ReadExactly(Stream s, byte[] buf, CancellationToken c)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(read), c).ConfigureAwait(false);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }
}
