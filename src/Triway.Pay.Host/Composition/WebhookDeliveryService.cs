using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Host;

internal sealed class WebhookDeliveryService(ITenantDirectory directory, WebhookDeliveryProcessor processor,
    DispatchSettings settings, TimeProvider clock, IOperationalLog log)
    : TenantDispatchService(new TenantDispatchCycle(directory,
        (tenant, limit, token) => processor.RunBatchAsync(tenant.Value, limit, token),
        log, "webhook.dispatch.tenant_failed"), settings, clock, log, "webhook.dispatch.cycle_failed");

internal sealed class DisabledWebhookKeyringProvider : IWebhookKeyringProvider
{
    public Task<IWebhookKeyring?> GetAsync(Guid tenantId, Guid endpointId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IWebhookKeyring?>(null);
}
