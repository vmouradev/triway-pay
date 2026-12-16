using System.Security.Cryptography;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Webhooks.Application;

public interface IWebhookSecretStore
{
    Task<IssuedWebhookSecret> CreateAsync(Guid tenantId, Guid endpointId, CancellationToken cancellationToken = default);
    Task<IssuedWebhookSecret> RotateAsync(Guid tenantId, Guid endpointId, CancellationToken cancellationToken = default);
    Task<WebhookKey[]> ListValidKeysAsync(Guid tenantId, Guid endpointId, CancellationToken cancellationToken = default);
    Task<bool> HasValidKeyAsync(Guid tenantId, Guid endpointId, string? keyId, CancellationToken cancellationToken = default);
    Task<RetireSecretOutcome> RetireAsync(Guid tenantId, Guid endpointId, string keyId,
        RetirementRequest mode, CancellationToken cancellationToken = default);
}

public sealed class IssuedWebhookSecret(string keyId, byte[] secret) : IDisposable
{
    private byte[]? _secret = secret;
    public string KeyId { get; } = keyId;

    public byte[] TakeSecret() => Interlocked.Exchange(ref _secret, null)
        ?? throw new InvalidOperationException("Secret already consumed.");

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _secret, null) is { } remaining)
            CryptographicOperations.ZeroMemory(remaining);
    }

    public override string ToString() => "IssuedWebhookSecret [REDACTED]";
}
