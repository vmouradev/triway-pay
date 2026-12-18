using System.Security.Cryptography;
using System.Text;
using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class DevelopmentKeyEncryptionKey : IKeyEncryptionKey, IDisposable
{
    private readonly string _id;
    private readonly byte[] _key;
    private bool _disposed;

    public DevelopmentKeyEncryptionKey(string environmentName)
        : this(environmentName, RandomNumberGenerator.GetBytes(32), Guid.NewGuid().ToString("N"))
    {
    }

    public DevelopmentKeyEncryptionKey(string environmentName, ReadOnlySpan<byte> material, string id)
    {
        if (environmentName is not ("Development" or "Testing"))
            throw new InvalidOperationException("Development key unavailable.");
        if (material.Length != 32)
            throw new ArgumentException("Key must be 32 bytes.", nameof(material));
        ArgumentException.ThrowIfNullOrEmpty(id);
        _key = material.ToArray();
        _id = id;
    }

    public Task<WrappedDataKey> WrapAsync(ReadOnlyMemory<byte> dek, string context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (dek.Length != 32)
            throw new WebhookSecretException();
        var wrapped = new byte[60];
        var nonce = wrapped.AsSpan(0, 12);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, dek.Span, wrapped.AsSpan(12, 32), wrapped.AsSpan(44), Aad(context));
        return Task.FromResult(new WrappedDataKey(_id, wrapped));
    }

    public Task<byte[]> UnwrapAsync(string kekId, ReadOnlyMemory<byte> wrappedDek, string context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (kekId != _id || wrappedDek.Length != 60)
            throw new WebhookSecretException();
        var wrapped = wrappedDek.Span;
        var dek = new byte[32];
        using var aes = new AesGcm(_key, 16);
        try
        {
            aes.Decrypt(wrapped[..12], wrapped.Slice(12, 32), wrapped[44..], dek, Aad(context));
            return Task.FromResult(dek);
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(dek);
            throw new WebhookSecretException();
        }
    }

    private byte[] Aad(string context)
    {
        ArgumentException.ThrowIfNullOrEmpty(context);
        return Encoding.UTF8.GetBytes(_id + "|" + context);
    }

    public void Dispose()
    {
        _disposed = true;
        CryptographicOperations.ZeroMemory(_key);
    }
}
