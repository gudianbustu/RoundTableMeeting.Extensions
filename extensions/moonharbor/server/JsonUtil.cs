using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Moonharbor;

/// <summary>统一的 JSON 选项与严格的输入读取。</summary>
public static class JsonUtil
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        WriteIndented = false
    };

    public static JsonElement ToElement(object? value) => value is null ? default : JsonSerializer.SerializeToElement(value, Options);

    public static string ToJson(object? value) => JsonSerializer.Serialize(value, Options);

    public static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static JsonElement Require(JsonElement input, string name)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            throw new ArgumentException($"invalid_input: 缺少参数 {name}。");
        return value;
    }

    public static Guid RequireGuid(JsonElement input, string name)
    {
        var value = Require(input, name);
        if (value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var guid)) return guid;
        throw new ArgumentException($"invalid_input: 参数 {name} 必须是 UUID。");
    }

    public static int RequireInt(JsonElement input, string name)
    {
        var value = Require(input, name);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        throw new ArgumentException($"invalid_input: 参数 {name} 必须是整数。");
    }

    public static string RequireString(JsonElement input, string name)
    {
        var value = Require(input, name);
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text) return text;
        throw new ArgumentException($"invalid_input: 参数 {name} 必须是非空字符串。");
    }

    public static bool Has(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

    public static int[] RequireIntArray(JsonElement input, string name)
    {
        var value = Require(input, name);
        if (value.ValueKind != JsonValueKind.Array) throw new ArgumentException($"invalid_input: 参数 {name} 必须是整数数组。");
        var items = new List<int>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var number))
                throw new ArgumentException($"invalid_input: 参数 {name} 只能包含整数。");
            items.Add(number);
        }
        return [.. items];
    }

    /// <summary>构造 JSON Schema 对象。</summary>
    public static JsonElement Schema(string description, object properties, string[] required) =>
        ToElement(new { type = "object", description, properties, required });

    public static object Str(string description, string? format = null) => format is null ? new { type = "string", description } : new { type = "string", description, format };

    public static object Int(string description) => new { type = "integer", description };

    public static object Arr(string description) => new { type = "array", description, items = new { type = "integer" } };
}
