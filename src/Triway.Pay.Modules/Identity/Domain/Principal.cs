namespace Triway.Pay.Modules.Identity.Domain;

public sealed class Principal
{
    private Principal(TenantId tenantId, Guid clientId)
    {
        if (tenantId.Value == Guid.Empty)
            throw new ArgumentException("TenantId não pode ser vazio.", nameof(tenantId));
        if (clientId == Guid.Empty)
            throw new ArgumentException("ClientId não pode ser vazio.", nameof(clientId));

        TenantId = tenantId;
        ClientId = clientId;
    }

    public TenantId TenantId { get; }
    public Guid ClientId { get; }

    /// <summary>Recebe o tenant e o cliente resolvidos pela camada de autenticação.</summary>
    public static Principal FromAuthenticatedIdentity(TenantId tenantId, Guid clientId) =>
        new(tenantId, clientId);
}
