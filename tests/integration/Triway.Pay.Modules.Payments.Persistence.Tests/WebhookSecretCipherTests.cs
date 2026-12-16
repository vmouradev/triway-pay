using System.Security.Cryptography;
using System.Text.Json;
using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class WebhookSecretCipherTests
{
    private readonly Guid tenant = Guid.NewGuid();
    private readonly Guid endpoint = Guid.NewGuid();
    private readonly byte[] secret = RandomNumberGenerator.GetBytes(32);

    [Fact]
    public async Task WrappedDataKeyIsBoundToTenantAndEndpointContext()
    {
        using var kek = new DevelopmentKeyEncryptionKey("Development");
        var envelope = await new WebhookSecretCipher(kek).EncryptAsync(tenant, endpoint, "a", secret);

        await Assert.ThrowsAsync<WebhookSecretException>(() => kek.UnwrapAsync(envelope.KekId, envelope.WrappedDek,
            $"tenant:{Guid.NewGuid():N}/endpoint:{endpoint:N}"));
        await Assert.ThrowsAsync<WebhookSecretException>(() => kek.UnwrapAsync(envelope.KekId, envelope.WrappedDek,
            $"tenant:{tenant:N}/endpoint:{Guid.NewGuid():N}"));
        Assert.Equal(32, (await kek.UnwrapAsync(envelope.KekId, envelope.WrappedDek,
            $"tenant:{tenant:N}/endpoint:{endpoint:N}")).Length);
    }

    [Fact]
    public async Task RoundTripUsesFreshNonceAndDataKey()
    {
        using var kek = new DevelopmentKeyEncryptionKey("Development");
        var cipher = new WebhookSecretCipher(kek);
        var first = await cipher.EncryptAsync(tenant, endpoint, "a", secret);
        var second = await cipher.EncryptAsync(tenant, endpoint, "b", secret);
        Assert.Equal(12, first.Nonce.Length);
        Assert.Equal(16, first.Tag.Length);
        Assert.False(first.Nonce.SequenceEqual(second.Nonce));
        var context = $"tenant:{tenant:N}/endpoint:{endpoint:N}";
        var dek = await kek.UnwrapAsync(first.KekId, first.WrappedDek, context);
        Assert.Equal(32, dek.Length);
        var secondDek = await kek.UnwrapAsync(second.KekId, second.WrappedDek, context);
        Assert.False(dek.SequenceEqual(secondDek));
        var key = await cipher.DecryptAsync(tenant, endpoint, "a", first);
        Assert.True(JsonSerializer.Serialize(key) == """{"KeyId":"a"}""");
        Assert.True(first.ToString() == "WebhookSecretEnvelope [REDACTED]");
        await Assert.ThrowsAsync<ArgumentException>(() => cipher.EncryptAsync(tenant, endpoint, "a", new byte[31]));
        await Assert.ThrowsAsync<WebhookSecretException>(() =>
            cipher.DecryptAsync(tenant, endpoint, "a", first with { Nonce = new byte[11] }));
    }

    [Theory]
    [InlineData("tenant")]
    [InlineData("endpoint")]
    [InlineData("kid")]
    [InlineData("ciphertext")]
    [InlineData("nonce")]
    [InlineData("tag")]
    [InlineData("wrapped")]
    [InlineData("kek")]
    public async Task TamperingFailsWithoutDetails(string field)
    {
        using var kek = new DevelopmentKeyEncryptionKey("Development");
        var cipher = new WebhookSecretCipher(kek);
        var envelope = await cipher.EncryptAsync(tenant, endpoint, "a", secret);
        switch (field)
        {
            case "ciphertext": envelope.Ciphertext[0] ^= 1; break;
            case "tag": envelope.Tag[0] ^= 1; break;
            case "nonce": envelope.Nonce[0] ^= 1; break;
            case "wrapped": envelope.WrappedDek[0] ^= 1; break;
            case "kek": envelope = envelope with { KekId = "unknown" }; break;
        }
        var error = await Assert.ThrowsAsync<WebhookSecretException>(() => cipher.DecryptAsync(
            field == "tenant" ? Guid.NewGuid() : tenant, field == "endpoint" ? Guid.NewGuid() : endpoint,
            field == "kid" ? "b" : "a", envelope));
        Assert.Null(error.InnerException);
        Assert.True(error.Message == "Webhook secret unavailable.");
    }

    [Fact]
    public void DevelopmentOnly() =>
        Assert.Throws<InvalidOperationException>(() => new DevelopmentKeyEncryptionKey("Production"));
}
