using System.Text;
using System.Text.Json;

namespace Riftbound.ConformanceTests;

/// <summary>
/// PostgreSQL keeps the keys of a stored object by length and then by their bytes, so a dictionary is read back in another
/// order than it was written in. Lists keep theirs.
/// </summary>
internal static class JsonbObjectOrder
{
    internal static T Stored<T>(T value, JsonSerializerOptions options)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) Write(writer, JsonSerializer.SerializeToElement(value, options));
        return JsonSerializer.Deserialize<T>(stream.ToArray(), options)!;
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject().OrderBy(property => Encoding.UTF8.GetByteCount(property.Name))
                .ThenBy(property => property.Name, StringComparer.Ordinal))
            {
                writer.WritePropertyName(property.Name);
                Write(writer, property.Value);
            }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in value.EnumerateArray()) Write(writer, item);
            writer.WriteEndArray();
        }
        else value.WriteTo(writer);
    }
}
