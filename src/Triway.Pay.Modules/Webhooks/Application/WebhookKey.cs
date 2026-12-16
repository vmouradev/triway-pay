namespace Triway.Pay.Modules.Webhooks.Application;

public sealed class WebhookKey
{
    private readonly byte[] _secret;

    public WebhookKey(string keyId, byte[] secret)
    {
        if (!WebhookSignatureFormat.IsIdentifier(keyId))
            throw new ArgumentException("Invalid webhook key ID.", nameof(keyId));

        ArgumentNullException.ThrowIfNull(secret);
        if (secret.Length < 32)
            throw new ArgumentException("A webhook key requires at least 32 bytes.", nameof(secret));

        KeyId = keyId;
        _secret = secret.ToArray();
    }

    public string KeyId { get; }
    internal ReadOnlySpan<byte> Secret => _secret;

    public override string ToString() => "WebhookKey { Secret = [REDACTED] }";
}
