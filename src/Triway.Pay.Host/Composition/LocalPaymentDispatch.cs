using Triway.Pay.Modules.Identity.LocalDev;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Host;

internal sealed class LocalPaymentDispatch(ITenantDirectory directory, IPaymentLister payments,
    PaymentAttemptProcessor processor, TimeProvider clock, IOperationalLog log)
    : TenantDispatchService(new TenantDispatchCycle(directory, async (tenant, limit, ct) =>
    {
        if (tenant.Value != LocalAuthenticator.Tenant)
            return;

        var created = await payments.ListAsync(tenant, "Created", null, limit, ct);
        foreach (var payment in created.Page!.Items)
            await processor.ProcessAsync(tenant, payment.Id, ct);

        await processor.RecoverStuckAttemptsAsync(tenant, ct);
    }, log, "payment.dispatch.tenant_failed"), new DispatchSettings(TimeSpan.FromSeconds(3), 20),
        clock, log, "payment.dispatch.cycle_failed");
