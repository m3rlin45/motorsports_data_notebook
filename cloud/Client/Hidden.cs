using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfernoCloud.Client;

/// <summary>
/// A pass, a code, a link or another secret of a request or an answer: a string in JSON, and never
/// its value where a record that holds it is written out.
/// </summary>
[JsonConverter(typeof(HiddenJson))]
public sealed record Hidden(string Text)
{
    public override string ToString() => "(hidden)";
}

public sealed class HiddenJson : JsonConverter<Hidden>
{
    public override Hidden? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetString() is { } text ? new Hidden(text) : null;

    public override void Write(Utf8JsonWriter writer, Hidden value, JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
}
