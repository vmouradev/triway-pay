using System.Globalization;
using System.Security.Cryptography;

namespace Triway.Pay.Modules.Webhooks.Application;

public enum WebhookVerificationResult
{
    Valid,
    Malformed,
    UnknownKey,
    Expired,
    InvalidSignature
}

public sealed class WebhookVerifier
{
    private readonly IWebhookKeyring _keyring;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _tolerance;

    public WebhookVerifier(IWebhookKeyring keyring, TimeProvider clock, TimeSpan? tolerance = null)
    {
        _keyring = keyring;
        _clock = clock;
        _tolerance = tolerance ?? TimeSpan.FromMinutes(5);
        ArgumentOutOfRangeException.ThrowIfLessThan(_tolerance, TimeSpan.Zero, nameof(tolerance));
    }

    public WebhookVerificationResult Verify(string eventId, ReadOnlySpan<byte> body, string? header)
    {
        Span<byte> receivedDigest = stackalloc byte[HMACSHA256.HashSizeInBytes];
        if (!WebhookSignatureFormat.IsIdentifier(eventId) ||
            !TryParseHeader(header.AsSpan(), receivedDigest, out var timestamp, out var keyId))
            return WebhookVerificationResult.Malformed;

        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        var offsetTicks = Math.Abs((decimal)now - timestamp) * TimeSpan.TicksPerSecond;
        if (offsetTicks > _tolerance.Ticks)
            return WebhookVerificationResult.Expired;

        var key = _keyring.FindVerificationKey(keyId.ToString());
        if (key is null || !keyId.Equals(key.KeyId, StringComparison.Ordinal))
            return WebhookVerificationResult.UnknownKey;

        var expectedDigest = WebhookSignatureFormat.ComputeDigest(key, eventId, timestamp, body);
        return CryptographicOperations.FixedTimeEquals(expectedDigest, receivedDigest)
            ? WebhookVerificationResult.Valid
            : WebhookVerificationResult.InvalidSignature;
    }

    public static bool IsValidHeaderFormat(string eventId, string header) =>
        WebhookSignatureFormat.IsIdentifier(eventId) &&
        TryParseHeader(header, stackalloc byte[HMACSHA256.HashSizeInBytes], out _, out _);

    private static bool TryParseHeader(ReadOnlySpan<char> header, Span<byte> digest, out long timestamp,
        out ReadOnlySpan<char> keyId)
    {
        timestamp = default;
        keyId = default;
        Span<Range> fields = stackalloc Range[4];
        if (header.Split(fields, ',') != 3)
            return false;

        var timeField = header[fields[0]];
        var keyField = header[fields[1]];
        var digestField = header[fields[2]];
        if (!timeField.StartsWith("t=", StringComparison.Ordinal) ||
            !keyField.StartsWith("kid=", StringComparison.Ordinal) ||
            !digestField.StartsWith("v1=", StringComparison.Ordinal))
            return false;

        var time = timeField[2..];
        keyId = keyField[4..];
        var hex = digestField[3..];
        if (!long.TryParse(time, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out timestamp) ||
            !time.SequenceEqual(timestamp.ToString(CultureInfo.InvariantCulture)) ||
            !WebhookSignatureFormat.IsIdentifier(keyId) || hex.Length != digest.Length * 2 ||
            hex.ContainsAnyExcept("0123456789abcdef"))
            return false;

        return Convert.FromHexString(hex, digest, out _, out _) == System.Buffers.OperationStatus.Done;
    }
}
