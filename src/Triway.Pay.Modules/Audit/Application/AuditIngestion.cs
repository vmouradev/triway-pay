using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Audit.Application;

public sealed class AuditIngestion(IAuditLogStore store, IAuditCommitmentKey key, IntegrationEventCatalog catalog,
    string logId) : IEventHandler
{
    public Task HandleAsync(IntegrationEvent message, CancellationToken cancellationToken) =>
        store.AppendAsync(Pending(message), cancellationToken);

    public Task HandleBatchAsync(IReadOnlyList<IntegrationEvent> messages, CancellationToken cancellationToken) =>
        store.AppendBatchAsync([.. messages.Select(Pending)], cancellationToken);

    private PendingAuditEvent Pending(IntegrationEvent message)
    {
        var validated = new IntegrationEvent(message.EventId, message.Type, message.SchemaVersion, message.TenantId,
            message.AggregateId, message.AggregateVersion, message.OccurredAtUtc, message.CorrelationId,
            message.CausationId, message.Payload, catalog);
        return Map(validated, logId, key);
    }

    public static string TenantPseudonym(Guid tenantId, IAuditCommitmentKey key) =>
        Convert.ToHexStringLower(key.HmacSha256(Canonical.Encode($"Triway.Pay.Audit.Tenant.v1\0{tenantId:N}")));

    public static PendingAuditEvent Map(IntegrationEvent message, string logId, IAuditCommitmentKey key)
    {
        var content = Canonical.Encode($"Triway.Pay.Audit.Content.v1\0{message.TenantId:N}\0{message.EventId:N}\0{message.AggregateId:N}\0{message.AggregateVersion}\0{message.Payload}");
        return new(logId, TenantPseudonym(message.TenantId, key), message.EventId.ToString("N"),
            message.Type, message.SchemaVersion, message.OccurredAtUtc, Convert.ToHexStringLower(key.HmacSha256(content)));
    }
}
