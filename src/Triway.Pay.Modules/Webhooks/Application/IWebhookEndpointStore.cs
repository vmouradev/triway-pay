using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Webhooks.Application;

public interface IWebhookEndpointStore
{
    /// <summary>Caller must authorize the tenant and validate the destination with DestinationPolicy.</summary>
    Task<int> CountAsync(Guid tenantId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WebhookEndpoint>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);
    Task<WebhookEndpoint?> FindAsync(Guid tenantId, Guid endpointId, CancellationToken cancellationToken = default);
    Task<WebhookEndpoint?> EnableAsync(Guid tenantId, Guid endpointId, CancellationToken ct);
    Task<bool> TryAddAsync(WebhookEndpoint endpoint, int limit, CancellationToken cancellationToken = default);
    Task AddAsync(WebhookEndpoint endpoint, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WebhookEndpoint>> ListEnabledForEventAsync(Guid tenantId, string eventType,
        CancellationToken cancellationToken = default);
}
