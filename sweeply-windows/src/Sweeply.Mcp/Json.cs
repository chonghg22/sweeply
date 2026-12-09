using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sweeply.Mcp;

internal static class Json
{
    /// <summary>한글 · 따옴표를 \uXXXX로 바꾸지 않는다(JSON으로는 같다. 사람이 읽기 쉽고 짧다).</summary>
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Text(this JsonNode node) => node.ToJsonString(Compact);
}
