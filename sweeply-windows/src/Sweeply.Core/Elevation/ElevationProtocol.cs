using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sweeply.Core.Elevation;

/// <summary>도우미가 연결하자마자 보내는 인사: 도우미 PID와 이번 세션 값(요청이 그대로 돌려줘야 한다).</summary>
public sealed record ElevationHello(int Version, int HelperPid, string Session);

/// <summary>
/// 앱 → 도우미 요청. 경로는 없다: 앱 정보(다시 찾기 질의)와 고른 항목 ID만. 도우미는 이 질의로 관리자 영역을 <b>다시 찾고</b>,
/// 다시 찾은 결과에 같은 ID로 있는 항목만 정리한다.
/// </summary>
public sealed record ElevationRequest
{
    public int Version { get; init; } = ElevationWire.Version;
    public required string Session { get; init; }
    public required AppIdentity App { get; init; }
    public required List<string> ItemIds { get; init; }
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
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ElevationHello))]
[JsonSerializable(typeof(ElevationRequest))]
[JsonSerializable(typeof(ElevationReply))]
internal sealed partial class ElevationJson : JsonSerializerContext;

/// <summary>파이프 위 메시지: 4바이트 길이(리틀 엔디언) + UTF-8 JSON. 1MB를 넘으면 거부.</summary>
public static class ElevationWire
{
    public const int Version = 1;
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
