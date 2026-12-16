using System.Globalization;

namespace Triway.Pay.Modules.Webhooks.Application;

public sealed class WebhookSigner(IWebhookKeyring keyring, TimeProvider clock)
{
    public const string HeaderName = "Triway-Signature";

    public string Sign(string eventId, ReadOnlySpan<byte> body)
    {
        if (!WebhookSignatureFormat.IsIdentifier(eventId))
            throw new ArgumentException("Invalid webhook event ID.", nameof(eventId));

        var key = keyring.GetCurrentSigningKey();
        var timestamp = clock.GetUtcNow().ToUnixTimeSeconds();
        var digest = WebhookSignatureFormat.ComputeDigest(key, eventId, timestamp, body);
        return string.Create(CultureInfo.InvariantCulture, $"t={timestamp},kid={key.KeyId},v1={Convert.ToHexStringLower(digest)}");
    }
}
