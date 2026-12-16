using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Triway.Pay.Modules.Audit;

internal static class Canonical
{
    internal const int Version = 1;
    private const int MaxTextLength = 256;
    private const int MaxDocumentBytes = 8192;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        MaxDepth = 2
    };

    internal static byte[] Encode(FormattableString body) =>
        Utf8.GetBytes(body.ToString(CultureInfo.InvariantCulture));

    internal static string Timestamp(DateTimeOffset value)
    {
        if (value.Offset != TimeSpan.Zero)
            throw new ArgumentException("UTC required.");
        return value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
    }

    internal static string Quote(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxTextLength)
            throw new ArgumentException("Invalid text length.");
        var result = new StringBuilder("\"");
        foreach (char c in text)
            result.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\b' => "\\b",
                '\t' => "\\t",
                '\n' => "\\n",
                '\f' => "\\f",
                '\r' => "\\r",
                < ' ' => $"\\u{(int)c:x4}",
                _ => c.ToString()
            });
        return result.Append('"').ToString();
    }

    internal static T? Read<T>(ReadOnlySpan<byte> bytes, Func<T, byte[]> encode) where T : class
    {
        if (bytes.Length is 0 or > MaxDocumentBytes)
            return null;
        try
        {
            var value = JsonSerializer.Deserialize<T>(bytes, Options);
            return value != null && bytes.SequenceEqual(encode(value)) ? value : null;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
