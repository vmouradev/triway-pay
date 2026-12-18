using Triway.Pay.Modules.Identity.LocalDev;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Host;

internal sealed class LocalPaymentDispatch(ITenantDirectory directory, IPaymentLister payments,
    PaymentAttemptProcessor processor, TimeProvider clock, IOperationalLog log,
    DispatchSettings settings, int maxParallelism)
    : TenantDispatchService(new TenantDispatchCycle(directory, async (tenant, limit, ct) =>
    {
        if (tenant.Value != LocalAuthenticator.Tenant)
            return;

        for (var page = 0; page < MaxPagesPerCycle; page++)
        {
            var created = await payments.ListAsync(tenant, "Created", null, limit, ct);
            var processed = 0;
            await Parallel.ForEachAsync(created.Page!.Items,
                new ParallelOptions { MaxDegreeOfParallelism = maxParallelism, CancellationToken = ct },
                async (payment, token) =>
                {
                    if (await processor.ProcessAsync(tenant, payment.Id, token) == PaymentAttemptResult.Processed)
                        Interlocked.Increment(ref processed);
                });

            if (created.Page.Items.Count < limit || processed == 0)
                break;
        }

        await processor.RecoverStuckAttemptsAsync(tenant, ct);
    }, log, "payment.dispatch.tenant_failed"), settings,
        clock, log, "payment.dispatch.cycle_failed")
{
    private const int MaxPagesPerCycle = 20;
}
