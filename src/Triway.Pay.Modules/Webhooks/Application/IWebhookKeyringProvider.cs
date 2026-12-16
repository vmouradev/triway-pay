namespace Triway.Pay.Modules.Webhooks.Application;

public interface IWebhookKeyringProvider
{
    Task<IWebhookKeyring?> GetAsync(Guid tenantId, Guid endpointId, CancellationToken cancellationToken = default);
}
