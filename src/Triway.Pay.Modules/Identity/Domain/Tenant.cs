namespace Triway.Pay.Modules.Identity.Domain;

public enum TenantStatus
{
    Suspended,
    Active
}

public sealed class Tenant
{
    public Tenant(TenantId id, TenantStatus status)
    {
        if (id.Value == Guid.Empty)
            throw new ArgumentException("TenantId não pode ser vazio.", nameof(id));
        if (status is not (TenantStatus.Active or TenantStatus.Suspended))
            throw new ArgumentOutOfRangeException(nameof(status));

        Id = id;
        Status = status;
    }

    public TenantId Id { get; }
    public TenantStatus Status { get; }
}
