using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Application;

/// <summary>Dispatches refunds for a tenant authenticated and authorized by the caller.</summary>
public sealed class RefundDispatcher(IRefundStore store, RefundProcessor processor)
{
    /// <summary>Counts observed outcomes, with up to batchSize submissions and a separate bounded recovery pass.</summary>
    public async Task<IReadOnlyDictionary<RefundProcessResult, int>> DispatchAsync(TenantId tenantId, int batchSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        cancellationToken.ThrowIfCancellationRequested();

        var activity = RefundTelemetry.StartDispatch();
        try
        {
            var refundIds = await store.ListRequestedRefundIdsAsync(tenantId, batchSize, cancellationToken);
            var dispatched = await processor.RunBatchAsync(tenantId, refundIds,
                id => processor.ProcessAsync(tenantId, id, cancellationToken), cancellationToken);
            var recovered = await processor.RecoverAsync(tenantId, batchSize, cancellationToken);

            var counts = new Dictionary<RefundProcessResult, int>();
            foreach (var result in dispatched.Values.Concat(recovered.Values))
                counts[result] = counts.GetValueOrDefault(result) + 1;
            RefundTelemetry.RecordDispatchResults(counts);
            return counts;
        }
        finally
        {
            RefundTelemetry.StopDispatch(activity);
        }
    }
}
