using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Webhooks.Application;

public interface IWebhookDeliveryStore
{
    // The caller supplies the authorized tenant. Replays return the original ID and preserve the first body.
    Task<Guid> EnqueueAsync(WebhookDelivery delivery, CancellationToken cancellationToken = default);

    // Fan-out can hold a stale subscription. Skip inactive endpoints and duplicate deliveries.
    Task EnqueueIfEnabledAsync(WebhookDelivery delivery, CancellationToken cancellationToken);

    // Reserve up to limit due items, one at a time. Run the callback outside the reservation transaction.
    // Count only transitions persisted under a valid lease, independently of caller cancellation.
    Task<int> ProcessDueAsync(Guid tenantId, DateTimeOffset cutoffUtc, int limit,
        Func<WebhookDelivery, CancellationToken, Task> process, CancellationToken cancellationToken = default);
}
