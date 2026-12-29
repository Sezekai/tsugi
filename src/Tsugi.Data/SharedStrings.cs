using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tsugi.Data;

/// <summary>
/// Reads lists of words (a post's tags, artists and so on) so that each word is kept once however many posts have it.
/// "1girl" on 300,000 posts is one string, not 300,000 copies: this is most of the memory a big index of posts would take.
/// </summary>
public sealed class SharedStringsConverter : JsonConverter<string[]>
{
    private static readonly ConcurrentDictionary<string, string> Pool = new(StringComparer.Ordinal);

    public static string Share(string s) => s.Length > 120 ? s : Pool.GetOrAdd(s, s);

    public override string[]? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return Array.Empty<string>();
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Expected a list.");
        var list = new List<string>(16);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            if (reader.TokenType == JsonTokenType.String && reader.GetString() is { } s) list.Add(Share(s));
        return list.Count == 0 ? Array.Empty<string>() : list.ToArray();
    }

    public override void Write(Utf8JsonWriter writer, string[] value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var s in value) writer.WriteStringValue(s);
        writer.WriteEndArray();
    }
}
