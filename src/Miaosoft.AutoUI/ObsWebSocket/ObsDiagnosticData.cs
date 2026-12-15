using System.Text.Json;

namespace Miaosoft.AutoUI.Obs;

internal static class ObsDiagnosticData
{
    private static readonly string[] SecretNames =
    [
        "password",
        "secret",
        "token",
        "cookie",
        "authorization",
        "auth",
        "authentication",
        "bearer",
        "credential",
        "apikey",
        "accesskey",
        "privatekey"
    ];

    internal static JsonElement? Capture(object? value)
    {
        if (value is null) return null;
        return Sanitize(JsonSerializer.SerializeToElement(value, ObsProtocolJson.Options));
    }

    internal static JsonElement? Sanitize(JsonElement value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            WriteSanitized(writer, value);
        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static void WriteSanitized(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    if (IsSecret(property.Name))
                        writer.WriteStringValue("[REDACTED]");
                    else
                        WriteSanitized(writer, property.Value);
                }
                writer.WriteEndObject();
                return;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                    WriteSanitized(writer, item);
                writer.WriteEndArray();
                return;
            default:
                value.WriteTo(writer);
                return;
        }
    }

    private static bool IsSecret(string name)
    {
        var normalized = name.Replace("-", "", StringComparison.Ordinal)
            .Replace("_", "", StringComparison.Ordinal);
        return SecretNames.Any(secret =>
            normalized.Equals(secret, StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(secret, StringComparison.OrdinalIgnoreCase));
    }
}
