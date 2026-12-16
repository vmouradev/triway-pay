using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Triway.Pay.Modules.Webhooks.Application;

internal static class WebhookSignatureFormat
{
    internal static bool IsIdentifier(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty || value.Length > 128)
            return false;

        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_'))
                return false;
        }

        return true;
    }

    internal static byte[] ComputeDigest(WebhookKey key, string eventId, long timestamp, ReadOnlySpan<byte> body)
    {
        var prefix = string.Create(CultureInfo.InvariantCulture, $"{key.KeyId}.{eventId}.{timestamp}.");
        var message = new byte[checked(prefix.Length + body.Length)];
        Encoding.ASCII.GetBytes(prefix, message);
        body.CopyTo(message.AsSpan(prefix.Length));
        return HMACSHA256.HashData(key.Secret, message);
    }
}
