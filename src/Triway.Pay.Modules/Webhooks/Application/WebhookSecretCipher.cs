using System.Security.Cryptography;
using System.Text;

namespace Triway.Pay.Modules.Webhooks.Application;

public sealed class WebhookSecretException() : Exception("Webhook secret unavailable.");

public sealed record WebhookSecretEnvelope(byte[] Ciphertext, byte[] Nonce, byte[] Tag, byte[] WrappedDek, string KekId)
{
    public override string ToString() => "WebhookSecretEnvelope [REDACTED]";
}

public sealed class WebhookSecretCipher(IKeyEncryptionKey kek)
{
    private static string KekContext(Guid tenantId, Guid endpointId) => $"tenant:{tenantId:N}/endpoint:{endpointId:N}";

    public async Task<WebhookSecretEnvelope> EncryptAsync(Guid tenantId, Guid endpointId, string keyId,
        ReadOnlyMemory<byte> secret, CancellationToken cancellationToken = default)
    {
        if (secret.Length != 32)
            throw new ArgumentException("Invalid secret length.", nameof(secret));
        var aad = AssociatedData(tenantId, endpointId, keyId);
        var dek = RandomNumberGenerator.GetBytes(32);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var ciphertext = new byte[32];
            var tag = new byte[16];
            using (var aes = new AesGcm(dek, tag.Length))
                aes.Encrypt(nonce, secret.Span, ciphertext, tag, aad);
            var wrapped = await kek.WrapAsync(dek, KekContext(tenantId, endpointId), cancellationToken);
            ValidateWrapping(wrapped.KekId, wrapped.Bytes);
            return new(ciphertext, nonce, tag, wrapped.Bytes, wrapped.KekId);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new WebhookSecretException();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    public async Task<WebhookKey> DecryptAsync(Guid tenantId, Guid endpointId, string keyId,
        WebhookSecretEnvelope envelope, CancellationToken cancellationToken = default)
    {
        var aad = AssociatedData(tenantId, endpointId, keyId);
        byte[]? dek = null;
        var secret = new byte[32];
        try
        {
            if (envelope.Ciphertext.Length != 32 || envelope.Nonce.Length != 12 || envelope.Tag.Length != 16)
                throw new WebhookSecretException();
            ValidateWrapping(envelope.KekId, envelope.WrappedDek);
            dek = await kek.UnwrapAsync(envelope.KekId, envelope.WrappedDek, KekContext(tenantId, endpointId),
                cancellationToken);
            if (dek.Length != 32)
                throw new WebhookSecretException();
            using var aes = new AesGcm(dek, 16);
            aes.Decrypt(envelope.Nonce, envelope.Ciphertext, envelope.Tag, secret, aad);
            return new WebhookKey(keyId, secret);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new WebhookSecretException();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            if (dek is not null)
                CryptographicOperations.ZeroMemory(dek);
        }
    }

    private static void ValidateWrapping(string kekId, byte[] wrapped)
    {
        if (string.IsNullOrWhiteSpace(kekId) || Encoding.UTF8.GetByteCount(kekId) > 512 ||
            wrapped.Length is < 33 or > 4096)
            throw new WebhookSecretException();
    }

    private static byte[] AssociatedData(Guid tenantId, Guid endpointId, string keyId)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(endpointId, Guid.Empty);
        if (!WebhookSignatureFormat.IsIdentifier(keyId))
            throw new ArgumentException("Invalid webhook key ID.", nameof(keyId));
        return Encoding.ASCII.GetBytes($"{tenantId:N}{endpointId:N}{keyId}");
    }
}
