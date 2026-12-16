using System.Data;
using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class InboxProcessor(DbContextOptions<PaymentsDbContext> options, TimeProvider clock)
{
    /// <summary>
    /// The caller supplies the tenant authorized by the authenticated delivery. The factory binds the handler's
    /// local effects to the provided context. Acknowledge the delivery only after this method returns.
    /// </summary>
    public async Task<bool> ProcessAsync(TenantId authorizedTenant, string consumer, IntegrationEvent message,
        Func<PaymentsDbContext, IEventHandler> createHandler, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(authorizedTenant.Value, Guid.Empty, nameof(authorizedTenant));
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(createHandler);
        if (message.TenantId != authorizedTenant.Value)
            throw new ArgumentException("The event is outside the authorized tenant.", nameof(message));

        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var processedAt = clock.GetUtcNow().ToUniversalTime();
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO inbox (consumer, event_id, processed_at)
            VALUES ({consumer}, {message.EventId}, {processedAt})
            ON CONFLICT (consumer, event_id) DO NOTHING
            """, cancellationToken);
        if (inserted == 0)
            return false;

        var handler = createHandler(db);
        await handler.HandleAsync(message, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
