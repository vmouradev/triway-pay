using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public sealed record RefundSnapshot(Refund Refund, Guid ProviderAccountId,
    ProviderReference CaptureReference, OperationKey OperationKey);

public interface IRefundStore : IRefundRequester
{
    Task<RefundSnapshot?> LoadAsync(TenantId tenantId, Guid refundId, CancellationToken cancellationToken);

    Task<bool> TryStartAsync(TenantId tenantId, Guid refundId, RefundTransition transition,
        CancellationToken cancellationToken);

    /// <summary>Records an outcome at the expected version, with any payment change and outbox event.</summary>
    Task<bool> TryRecordOutcomeAsync(TenantId tenantId, Guid refundId, Guid paymentId, RefundTransition transition,
        ProviderReference? reference, CancellationToken cancellationToken);

    /// <summary>Lists at most the limit of requested refunds, ordered by creation time and ID.</summary>
    Task<IReadOnlyList<Guid>> ListRequestedRefundIdsAsync(TenantId tenantId, int limit,
        CancellationToken cancellationToken);

    /// <summary>Moves a refund that made no progress to the back of both work queues, without changing its state.</summary>
    Task DeferAsync(TenantId tenantId, Guid refundId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Guid>> ListStuckRefundIdsAsync(TenantId tenantId, DateTimeOffset cutoffUtc, int limit,
        CancellationToken cancellationToken);
}
