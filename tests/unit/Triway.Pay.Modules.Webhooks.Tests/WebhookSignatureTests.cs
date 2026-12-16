using System.Security.Cryptography;
using System.Text;
using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.Modules.Webhooks.Tests;

public sealed class WebhookSignatureTests
{
    private const string EventId = "event-1";
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
    private static readonly byte[] Body = [0x7b, 0x00, 0xff, 0x2e, 0x7d];
    private readonly byte[] _secret = RandomNumberGenerator.GetBytes(32);
    private readonly Clock _clock = new(Now);

    [Fact]
    public void HeaderMatchesIndependentHmacOfWireBytes()
    {
        var keys = new Keyring(new WebhookKey("key-1", _secret));
        using var hmac = new HMACSHA256(_secret);
        var message = Encoding.ASCII.GetBytes("key-1.event-1.1700000000.").Concat(Body).ToArray();
        var expected = Convert.ToHexStringLower(hmac.ComputeHash(message));

        var header = new WebhookSigner(keys, _clock).Sign(EventId, Body);

        Assert.Equal("Triway-Signature", WebhookSigner.HeaderName);
        Assert.Equal("t=1700000000,kid=key-1,v1=" + expected, header);
        Assert.Equal(WebhookVerificationResult.Valid, new WebhookVerifier(keys, _clock).Verify(EventId, Body, header));
    }

    [Theory]
    [InlineData("body")]
    [InlineData("eventId")]
    [InlineData("keyId")]
    [InlineData("timestamp")]
    public void ChangingOneByteInvalidatesTheSignature(string field)
    {
        var keys = new Keyring(new WebhookKey("key-1", _secret))
        {
            Previous = new WebhookKey("key-2", _secret)
        };
        var header = new WebhookSigner(keys, _clock).Sign(EventId, Body);
        var body = Body.ToArray();
        var eventId = EventId;

        switch (field)
        {
            case "body": body[1] ^= 1; break;
            case "eventId": eventId = "event-2"; break;
            case "keyId": header = header.Replace("kid=key-1", "kid=key-2", StringComparison.Ordinal); break;
            case "timestamp": header = header.Replace("t=1700000000", "t=1700000001", StringComparison.Ordinal); break;
        }

        Assert.Equal(WebhookVerificationResult.InvalidSignature, new WebhookVerifier(keys, _clock).Verify(eventId, body, header));
    }

    [Theory]
    [InlineData(-301, WebhookVerificationResult.Expired)]
    [InlineData(-300, WebhookVerificationResult.Valid)]
    [InlineData(300, WebhookVerificationResult.Valid)]
    [InlineData(301, WebhookVerificationResult.Expired)]
    public void DefaultWindowChecksPastAndFuture(int clockOffset, WebhookVerificationResult expected)
    {
        var keys = new Keyring(new WebhookKey("key-1", _secret));
        var header = new WebhookSigner(keys, _clock).Sign(EventId, Body);
        _clock.UtcNow = Now.AddSeconds(clockOffset);

        Assert.Equal(expected, new WebhookVerifier(keys, _clock).Verify(EventId, Body, header));
    }

    [Fact]
    public void WindowCanBeConfigured()
    {
        var keys = new Keyring(new WebhookKey("key-1", _secret));
        var header = new WebhookSigner(keys, _clock).Sign(EventId, Body);
        _clock.UtcNow = Now.AddSeconds(11);

        Assert.Equal(WebhookVerificationResult.Expired,
            new WebhookVerifier(keys, _clock, TimeSpan.FromSeconds(10)).Verify(EventId, Body, header));
    }

    [Fact]
    public void RotationAcceptsPreviousKeyUntilTheKeyringRemovesIt()
    {
        var keys = new Keyring(new WebhookKey("key-1", _secret));
        var signer = new WebhookSigner(keys, _clock);
        var verifier = new WebhookVerifier(keys, _clock);
        var previous = signer.Sign(EventId, Body);

        keys.Previous = keys.Current;
        keys.Current = new WebhookKey("key-2", RandomNumberGenerator.GetBytes(32));
        var current = signer.Sign(EventId, Body);
        Assert.Contains(",kid=key-2,", current, StringComparison.Ordinal);
        Assert.Equal(WebhookVerificationResult.Valid, verifier.Verify(EventId, Body, current));
        Assert.Equal(WebhookVerificationResult.Valid, verifier.Verify(EventId, Body, previous));

        keys.Previous = null;
        Assert.Equal(WebhookVerificationResult.UnknownKey, verifier.Verify(EventId, Body, previous));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("t=words,kid=key-1,v1=")]
    [InlineData("t=9223372036854775808,kid=key-1,v1=")]
    [InlineData("t=01700000000,kid=key-1,v1=")]
    [InlineData("t=1700000000,kid=key.1,v1=")]
    [InlineData("t=1700000000,kid=key-1,kid=key-1,v1=")]
    public void BadHeaderReturnsMalformed(string? headerPrefix)
    {
        var keys = new Keyring(new WebhookKey("key-1", _secret));
        var header = string.IsNullOrEmpty(headerPrefix) ? headerPrefix : headerPrefix + new string('a', 64);

        Assert.Equal(WebhookVerificationResult.Malformed, new WebhookVerifier(keys, _clock).Verify(EventId, Body, header));
    }

    [Theory]
    [InlineData('g', 64)]
    [InlineData('A', 64)]
    [InlineData('a', 63)]
    public void InvalidDigestReturnsMalformed(char digit, int count)
    {
        var keys = new Keyring(new WebhookKey("key-1", _secret));
        var header = "t=1700000000,kid=key-1,v1=" + new string(digit, count);

        Assert.Equal(WebhookVerificationResult.Malformed, new WebhookVerifier(keys, _clock).Verify(EventId, Body, header));
    }

    [Fact]
    public void RejectsAmbiguousIdentifiersAndShortSecrets()
    {
        Assert.Throws<ArgumentException>(() => new WebhookKey("key-1", RandomNumberGenerator.GetBytes(31)));
        Assert.Throws<ArgumentException>(() => new WebhookKey("key.1", _secret));
        var keys = new Keyring(new WebhookKey("key-1", _secret));
        var signer = new WebhookSigner(keys, _clock);
        var header = signer.Sign(EventId, Body);

        Assert.Throws<ArgumentException>(() => signer.Sign("event.1", Body));
        Assert.Equal(WebhookVerificationResult.Malformed, new WebhookVerifier(keys, _clock).Verify("event.1", Body, header));
    }

    [Fact]
    public void KeyHasAnExplicitRedactedStringRepresentation()
    {
        Assert.Equal("WebhookKey { Secret = [REDACTED] }", new WebhookKey("key-1", _secret).ToString());
    }

    private sealed class Keyring(WebhookKey key) : IWebhookKeyring
    {
        public WebhookKey Current { get; set; } = key;
        public WebhookKey? Previous { get; set; }
        public WebhookKey GetCurrentSigningKey() => Current;
        public WebhookKey? FindVerificationKey(string keyId) =>
            Current.KeyId == keyId ? Current : Previous?.KeyId == keyId ? Previous : null;
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
