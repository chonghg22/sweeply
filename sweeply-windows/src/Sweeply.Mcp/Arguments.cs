using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sweeply.Mcp;

/// <summary>도구 실행 중 모델에게 돌려줄 오류(<c>isError: true</c> 결과가 된다)</summary>
internal sealed class ToolFailure(string message) : Exception(message);

/// <summary>도구 인자 읽기. 모르는 인자 · 틀린 형식은 <see cref="ToolFailure"/>로 알린다(모델이 고쳐서 다시 부를 수 있게).</summary>
internal sealed class Arguments
{
    private readonly Dictionary<string, JsonNode?> _values = new(StringComparer.Ordinal);

    public Arguments(JsonNode? json, params string[] allowed)
    {
        if (json is null) { }
        else if (json is JsonObject o)
        {
            foreach (var (k, v) in o) _values[k] = v;
        }
        else throw new ToolFailure("arguments must be an object");
        var unknown = _values.Keys.Where(k => !allowed.Contains(k)).Order(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
            throw new ToolFailure($"Unknown argument(s): {string.Join(", ", unknown)}. Allowed: {(allowed.Length == 0 ? "(none)" : string.Join(", ", allowed))}.");
    }

    private JsonNode? Present(string key) =>
        _values.TryGetValue(key, out var v) && v is not null && v.GetValueKind() != JsonValueKind.Null ? v : null;

    public string? String(string key, bool required = false, int maxLength = 4096)
    {
        var v = Present(key);
        if (v is null)
        {
            if (required) throw new ToolFailure($"Missing required argument: {key}");
            return null;
        }
        if (v.GetValueKind() != JsonValueKind.String) throw new ToolFailure($"{key} must be a string");
        string s = v.GetValue<string>().Trim();
        if (required && s.Length == 0) throw new ToolFailure($"{key} must not be empty");
        if (s.Length > maxLength) throw new ToolFailure($"{key} is too long");
        return s;
    }

    public int Int(string key, int defaultValue, int min, int max)
    {
        var v = Present(key);
        if (v is null) return defaultValue;
        if (v.GetValueKind() != JsonValueKind.Number || !TryDouble(v, out var d) || Math.Floor(d) != d) throw new ToolFailure($"{key} must be an integer");
        if (d < min || d > max) throw new ToolFailure($"{key} must be between {min} and {max}");
        return (int)d;
    }

    public double Number(string key, double defaultValue, double min, double max)
    {
        var v = Present(key);
        if (v is null) return defaultValue;
        if (v.GetValueKind() != JsonValueKind.Number || !TryDouble(v, out var d) || !double.IsFinite(d)) throw new ToolFailure($"{key} must be a number");
        if (d < min || d > max) throw new ToolFailure($"{key} must be between {Num(min)} and {Num(max)}");
        return d;
    }

    public bool Bool(string key, bool defaultValue)
    {
        var v = Present(key);
        if (v is null) return defaultValue;
        return v.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new ToolFailure($"{key} must be true or false"),
        };
    }

    public List<string> StringArray(string key, bool required, int maxCount)
    {
        var v = Present(key);
        if (v is null)
        {
            if (required) throw new ToolFailure($"Missing required argument: {key}");
            return [];
        }
        if (v is not JsonArray a) throw new ToolFailure($"{key} must be an array of strings");
        var result = new List<string>();
        foreach (var e in a)
        {
            if (e is null || e.GetValueKind() != JsonValueKind.String) throw new ToolFailure($"{key} must contain only strings");
            result.Add(e.GetValue<string>().Trim());
        }
        if (required && result.Count == 0) throw new ToolFailure($"{key} must contain at least one ID");
        if (result.Count > maxCount) throw new ToolFailure($"{key} may contain at most {maxCount} IDs");
        return result;
    }

    public string OneOf(string key, string[] options, string defaultValue)
    {
        var s = String(key);
        if (s is null) return defaultValue;
        if (!options.Contains(s)) throw new ToolFailure($"{key} must be one of: {string.Join(", ", options)}");
        return s;
    }

    private static bool TryDouble(JsonNode v, out double d)
    {
        // 숫자의 JSON 글을 그대로 읽는다(정수 · 실수 · 지수 표기 모두)
        return double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
    }

    public static string Num(double d) => Math.Floor(d) == d ? ((long)d).ToString(CultureInfo.InvariantCulture) : d.ToString(CultureInfo.InvariantCulture);
}
