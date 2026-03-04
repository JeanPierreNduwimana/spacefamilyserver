using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpaceFamilyServer.Api.Json;

public sealed class DateOnlyJsonConverter : JsonConverter<DateOnly>
{
    private const string Format = "yyyy-MM-dd";

    public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var s = reader.GetString();
        if (string.IsNullOrWhiteSpace(s))
            return default;

        if (DateOnly.TryParseExact(s, Format, out var date))
            return date;

        // Fallback to default parser
        return DateOnly.Parse(s);
    }

    public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString(Format));
    }
}
