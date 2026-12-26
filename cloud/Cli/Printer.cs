using System.Text.Json;

namespace InfernoCloud.Cli;

/// <summary>Any JSON answer as text for people: a line for each value, indented under its name.</summary>
public static class Printer
{
    public static void Print(TextWriter to, JsonElement value, string indent = "")
    {
        (string Name, JsonElement Value)[] parts = value.ValueKind switch
        {
            JsonValueKind.Object => [.. value.EnumerateObject().Select(each => ($"{Clean(each.Name)}:", each.Value))],
            JsonValueKind.Array => [.. value.EnumerateArray().Select(each => ("-", each))],
            _ => [("", value)],
        };
        foreach (var (name, part) in parts)
        {
            var text = part.ValueKind switch
            {
                JsonValueKind.Object when part.EnumerateObject().Any() => null,
                JsonValueKind.Array when part.GetArrayLength() > 0 => null,
                JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Null => " none",
                JsonValueKind.String => $" {Clean(part.GetString()!)}",
                _ => $" {part.GetRawText()}",
            };
            to.WriteLine($"{indent}{name}{text}");
            if (text is null)
            {
                Print(to, part, $"{indent}  ");
            }
        }
    }

    /// <summary>Without the control characters, which a terminal would obey.</summary>
    public static string Clean(string text) => string.Concat(text.Select(each => char.IsControl(each) ? '?' : each));
}
