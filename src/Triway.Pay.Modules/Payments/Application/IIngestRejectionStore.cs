using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public interface IIngestRejectionStore
{
    Task RecordAsync(TenantId tenantId, Guid paymentId, string reason, CancellationToken cancellationToken);

    Task<bool> ContainsAsync(TenantId tenantId, Guid paymentId, CancellationToken cancellationToken);
}
