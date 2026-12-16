using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Webhooks.Application;

public sealed class DeliveryManagement(IDeliveryManagementStore store, IOperationalLog? log = null) : IDeliveryManagement
{
    public async Task<DeliveryListResult> ListAsync(Guid tenant, Guid endpoint, string? state, string? cursor,
        int? limit, CancellationToken ct)
    {
        var size = limit ?? DeliveryPageSize.Default;
        if (size is < 1 or > DeliveryPageSize.Maximum)
            return DeliveryListResult.InvalidRequest;

        WebhookDeliveryState? filter = null;
        if (state != null)
        {
            if (!Enum.TryParse<WebhookDeliveryState>(state, ignoreCase: false, out var parsed)
                || !Enum.IsDefined(parsed) || parsed.ToString() != state)
                return DeliveryListResult.InvalidRequest;
            filter = parsed;
        }

        var scope = new DeliveryCursor(tenant, endpoint, filter);
        var after = scope.Decode(cursor);
        if (cursor != null && after == null)
            return DeliveryListResult.InvalidRequest;

        var rows = await store.ListAsync(tenant, endpoint, filter, after, size + 1, ct);
        if (rows == null)
            return DeliveryListResult.NotFound;

        var next = rows.Count > size ? scope.Encode(rows[size - 1]) : null;
        return DeliveryListResult.Listed(new(rows.Take(size).ToArray(), next));
    }

    public async Task<RedeliveryResult> RedeliverAsync(Guid tenant, Guid endpoint, Guid delivery, CancellationToken ct)
    {
        var result = await store.RedeliverAsync(tenant, endpoint, delivery, ct);
        if (result.Outcome == RedeliveryOutcome.Accepted)
            log?.TryError("webhook.delivery.redelivered", null, new Dictionary<string, string>
            {
                ["tenantId"] = tenant.ToString(),
                ["endpointId"] = endpoint.ToString(),
                ["deliveryId"] = delivery.ToString()
            });
        return result;
    }
}
