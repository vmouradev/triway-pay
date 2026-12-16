namespace Triway.Pay.Modules.Identity.Domain;

public sealed class PlatformTenant
{
    public PlatformTenant(Guid id)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        Id = new(id);
    }

    public TenantId Id { get; }
}
