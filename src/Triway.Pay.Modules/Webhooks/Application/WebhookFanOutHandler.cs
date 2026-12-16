using System.Text.Json;
using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.SharedKernel;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Webhooks.Application;

public sealed class WebhookFanOutHandler(IWebhookEndpointStore endpoints, IWebhookDeliveryStore deliveries,
    TimeProvider clock, IOperationalLog log, IReadOnlyList<string> publicEventTypes) : IEventHandler
{
    private readonly IReadOnlyList<string> allowed = WebhookEndpoint.ValidateTypes(publicEventTypes);

    public async Task HandleAsync(IntegrationEvent message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!allowed.Contains(message.Type, StringComparer.Ordinal))
            return;

        using var payload = JsonDocument.Parse(message.Payload);
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            eventId = message.EventId,
            type = message.Type,
            schemaVersion = message.SchemaVersion,
            occurredAt = message.OccurredAtUtc.UtcDateTime,
            aggregateId = message.AggregateId,
            data = payload.RootElement
        });
        var eventId = message.EventId.ToString("D");
        if (body.Length > 256 * 1024)
        {
            log.Error("webhook.fanout.oversized", new Dictionary<string, string> { ["eventId"] = eventId });
            return;
        }

        var subscriptions = await endpoints.ListEnabledForEventAsync(message.TenantId, message.Type, cancellationToken);
        var failures = new List<Exception>();
        foreach (var endpoint in subscriptions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Endpoint criado depois do evento não recebe histórico (um reprocessamento não vaza o passado).
            if (endpoint.TenantId != message.TenantId || !endpoint.Enabled ||
                (message.Type == WebhookEndpointDisabled.EventType && endpoint.Id == message.AggregateId) ||
                endpoint.CreatedAtUtc > message.OccurredAtUtc ||
                !endpoint.EventTypes.Contains(message.Type, StringComparer.Ordinal))
                continue;
            try
            {
                await deliveries.EnqueueIfEnabledAsync(new WebhookDelivery(message.TenantId, eventId, endpoint.Url,
                    body, clock.GetUtcNow(), endpoint.Id), cancellationToken);
            }
            catch (ArgumentException)
            {
                // Rejeição permanente deste endpoint (dado inválido): repetir nunca resolve e travaria
                // todo o outbox do tenant. Pula e registra sem a URL.
                log.Error("webhook.fanout.endpoint_rejected", new Dictionary<string, string> { ["eventId"] = eventId });
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                failures.Add(ex);
            }
        }
        if (failures.Count > 0)
            throw new AggregateException(failures);
    }
}
