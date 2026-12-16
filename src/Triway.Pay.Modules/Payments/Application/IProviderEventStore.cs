using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public interface IProviderEventStore
{
    /// <summary>Returns the matching payment only on first acceptance of a verified provider event.</summary>
    Task<Guid?> AcceptAsync(string provider, Guid eventId, TenantId tenant, Guid accountId,
        string operationKey, CancellationToken ct);

    Task ReleaseAsync(string provider, Guid eventId, CancellationToken ct);
}
