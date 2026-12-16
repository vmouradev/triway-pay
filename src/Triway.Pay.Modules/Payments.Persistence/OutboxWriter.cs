using Microsoft.EntityFrameworkCore;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Persistence;

internal static class OutboxWriter
{
    internal static Task InsertAsync(PaymentsDbContext db, IntegrationEvent message, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO outbox
                (event_id, tenant_id, type, version, aggregate_id, aggregate_version, correlation_id, causation_id,
                 payload, created_at, next_attempt_at)
            VALUES
                ({message.EventId}, {message.TenantId}, {message.Type}, {message.SchemaVersion},
                 {message.AggregateId}, {message.AggregateVersion}, {message.CorrelationId}, {message.CausationId},
                 CAST({message.Payload} AS jsonb), {message.OccurredAtUtc}, {message.OccurredAtUtc})
            """, cancellationToken);
}
