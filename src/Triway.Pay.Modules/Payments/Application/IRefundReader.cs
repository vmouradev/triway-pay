using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public sealed record RefundStatus(Guid Id, TenantId TenantId, RefundState State);

public interface IRefundReader
{
    Task<RefundStatus?> FindAsync(TenantId tenantId, Guid refundId, CancellationToken cancellationToken);
}
