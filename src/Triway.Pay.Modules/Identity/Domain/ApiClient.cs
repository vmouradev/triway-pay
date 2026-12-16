using System.Collections.Frozen;

namespace Triway.Pay.Modules.Identity.Domain;

public sealed class ApiClient
{
    public ApiClient(TenantId tenantId, Guid clientId, string keyReference, IEnumerable<string> scopes,
        DateTimeOffset? revokedAtUtc = null)
    {
        if (tenantId.Value == Guid.Empty)
            throw new ArgumentException("TenantId não pode ser vazio.", nameof(tenantId));
        if (clientId == Guid.Empty)
            throw new ArgumentException("ClientId não pode ser vazio.", nameof(clientId));
        ArgumentException.ThrowIfNullOrWhiteSpace(keyReference);
        ArgumentNullException.ThrowIfNull(scopes);

        TenantId = tenantId;
        ClientId = clientId;
        KeyRef = keyReference;
        Scopes = scopes.ToFrozenSet(StringComparer.Ordinal);
        RevokedAtUtc = revokedAtUtc?.ToUniversalTime();
    }

    public TenantId TenantId { get; }
    public Guid ClientId { get; }

    /// <summary>Referência opaca à chave. Recebe somente o identificador, sem material da credencial.</summary>
    public string KeyRef { get; }

    public IReadOnlySet<string> Scopes { get; }
    public DateTimeOffset? RevokedAtUtc { get; }
}
