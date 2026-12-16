using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Application;

public sealed class RefundDispatchCycle(
    ITenantDirectory directory,
    Func<TenantId, int, CancellationToken, Task> dispatch,
    IOperationalLog log,
    int pageSize = 100)
    : TenantDispatchCycle(directory, dispatch, log, "refund.dispatch.tenant_failed", pageSize);

public class TenantDispatchCycle(
    ITenantDirectory directory,
    Func<TenantId, int, CancellationToken, Task> dispatch,
    IOperationalLog log,
    string tenantFailureEvent,
    int pageSize = 100)
{
    private int running;

    public async Task RunAsync(int batchSize, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        ct.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref running, 1) != 0)
            return;

        try
        {
            TenantId? after = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var page = await directory.ListActiveTenantIdsAsync(after, pageSize, ct);
                foreach (var tenant in page)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        await dispatch(tenant, batchSize, ct);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        log.TryError(tenantFailureEvent, ex,
                            new Dictionary<string, string> { ["tenantId"] = tenant.Value.ToString("D") });
                    }
                }

                if (page.Count < pageSize)
                    return;
                after = page[^1];
            }
        }
        finally
        {
            Volatile.Write(ref running, 0);
        }
    }
}
