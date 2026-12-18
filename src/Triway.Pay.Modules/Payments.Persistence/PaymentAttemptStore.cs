using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Application;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PaymentAttemptStore(DbContextOptions<PaymentsDbContext> options, TimeProvider clock)
    : IPaymentAttemptStore
{
    public async Task<PaymentAttemptSnapshot?> LoadAsync(TenantId tenantId, Guid paymentId,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var db = new PaymentsDbContext(options);
        var row = await db.Database.SqlQuery<SnapshotRow>($"""
            SELECT p.amount_minor AS "AmountMinor", p.currency AS "Currency", p.state AS "State",
                   p.version AS "Version", a.id AS "AttemptId", a.provider_account_id AS "AccountId",
                   a.operation_key AS "OperationKey", a.provider_ref AS "ProviderReference"
            FROM payments p
            LEFT JOIN payment_attempts a ON a.tenant_id = p.tenant_id AND a.payment_id = p.id
                AND a.state IN ('Processing', 'Unknown', 'Pending', 'Authorized')
            WHERE p.tenant_id = {tenantId.Value} AND p.id = {paymentId}
            """).SingleOrDefaultAsync(cancellationToken);
        if (row is null)
            return null;

        var payment = PaymentOrder.Rehydrate(paymentId, tenantId, Money.Create(row.AmountMinor, row.Currency),
            Enum.Parse<PaymentState>(row.State), row.Version, clock);
        var attempt = row.AttemptId is { } attemptId
            ? new PaymentAttempt(attemptId, row.AccountId!.Value, new OperationKey(row.OperationKey!),
                row.ProviderReference is { } reference ? new ProviderReference(reference) : null)
            : null;
        return new(payment, attempt);
    }

    public async Task<bool> TryStartAsync(TenantId tenantId, Guid paymentId, PaymentAttempt attempt,
        PaymentTransition transition, CancellationToken cancellationToken)
    {
        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await UpdatePaymentAsync(db, tenantId, paymentId, transition, cancellationToken))
            return false;

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payment_attempts
                (tenant_id, id, payment_id, provider_account_id, state, operation_key, created_at, updated_at)
            VALUES
                ({tenantId.Value}, {attempt.Id}, {paymentId}, {attempt.ProviderAccountId}, {transition.To.ToString()},
                 {attempt.OperationKey.Value}, {transition.OccurredAtUtc}, {transition.OccurredAtUtc})
            ON CONFLICT (tenant_id, payment_id) WHERE state IN ('Processing', 'Unknown', 'Pending', 'Authorized')
            DO NOTHING
            """, cancellationToken);
        if (inserted == 0)
            return false;

        await InsertTransitionAsync(db, tenantId, paymentId, transition, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> TryRecordOutcomeAsync(TenantId tenantId, Guid paymentId, PaymentAttempt attempt,
        PaymentTransition transition, CancellationToken cancellationToken)
    {
        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await UpdatePaymentAsync(db, tenantId, paymentId, transition, cancellationToken))
            return false;

        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE payment_attempts
            SET state = {transition.To.ToString()}, provider_ref = COALESCE({attempt.Reference?.Value}, provider_ref),
                updated_at = {transition.OccurredAtUtc}
            WHERE tenant_id = {tenantId.Value} AND payment_id = {paymentId} AND id = {attempt.Id}
                AND provider_account_id = {attempt.ProviderAccountId} AND operation_key = {attempt.OperationKey.Value}
                AND state = {transition.From.ToString()}
            """, cancellationToken);
        if (updated == 0)
            return false;

        await InsertTransitionAsync(db, tenantId, paymentId, transition, cancellationToken);
        var outcome = CreateEvent("PaymentOutcomeRecorded", transition.EventId, null);
        if (transition.To is PaymentState.Captured or PaymentState.Unknown)
        {
            var type = transition.To == PaymentState.Captured ? "PaymentCaptured" : "PaymentUnknown";
            var notification = CreateEvent(type, Guid.NewGuid(), transition.EventId.ToString("D"));
            await OutboxWriter.InsertPairAsync(db, outcome, notification, cancellationToken);
        }
        else
            await OutboxWriter.InsertAsync(db, outcome, cancellationToken);

        if (transition.To == PaymentState.Captured)
        {
            var amount = await db.Database.SqlQuery<CaptureAmount>($"""
                SELECT amount_minor AS "AmountMinor", currency AS "Currency"
                FROM payments WHERE tenant_id = {tenantId.Value} AND id = {paymentId}
                """).SingleAsync(cancellationToken);
            var journal = CapturePosting.CreateJournal(tenantId, Guid.NewGuid(), transition.EventId,
                Money.Create(amount.AmountMinor, amount.Currency), transition.OccurredAtUtc);

            // The monolith shares this transaction. Extraction needs a pending posting state,
            // durable event consumption with deduplication, and reconciliation.
            ILedgerPoster poster = new PostgresLedgerPoster(db);
            if (!await poster.TryPostAsync(journal, cancellationToken))
                throw new InvalidOperationException("A new capture transition already has a ledger journal.");
        }

        await transaction.CommitAsync(cancellationToken);
        return true;

        IntegrationEvent CreateEvent(string type, Guid eventId, string? causationId) =>
            new(eventId, type, 1, tenantId.Value, paymentId, transition.Version,
                transition.OccurredAtUtc, null, causationId, "{}");
    }

    public async Task<IReadOnlyList<Guid>> ListStuckPaymentIdsAsync(TenantId tenantId, DateTimeOffset cutoffUtc, int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<Guid>($"""
            SELECT payment_id AS "Value" FROM payment_attempts
            WHERE tenant_id = {tenantId.Value} AND state IN ('Processing', 'Unknown', 'Pending', 'Authorized')
                AND updated_at <= {cutoffUtc}
            ORDER BY updated_at, id
            LIMIT {limit}
            """).ToListAsync(cancellationToken);
    }

    public async Task DeferAsync(TenantId tenantId, Guid paymentId, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var db = new PaymentsDbContext(options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE payment_attempts SET updated_at = {clock.GetUtcNow().ToUniversalTime()}
            WHERE tenant_id = {tenantId.Value} AND payment_id = {paymentId}
                AND state IN ('Processing', 'Unknown', 'Pending', 'Authorized')
            """, cancellationToken);
    }

    internal static async Task<bool> UpdatePaymentAsync(PaymentsDbContext db, TenantId tenantId, Guid paymentId,
        PaymentTransition transition, CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE payments SET state = {transition.To.ToString()}, version = {transition.Version}
            WHERE tenant_id = {tenantId.Value} AND id = {paymentId}
                AND version = {transition.Version - 1} AND state = {transition.From.ToString()}
            """, cancellationToken) == 1;

    internal static Task InsertTransitionAsync(PaymentsDbContext db, TenantId tenantId, Guid paymentId,
        PaymentTransition transition, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payment_transitions
                (tenant_id, payment_id, version, "from", "to", source, reason, occurred_at, event_id)
            VALUES
                ({tenantId.Value}, {paymentId}, {transition.Version}, {transition.From.ToString()},
                 {transition.To.ToString()}, {transition.Source}, {transition.Reason}, {transition.OccurredAtUtc},
                 {transition.EventId})
            """, cancellationToken);

    private sealed record SnapshotRow(long AmountMinor, string Currency, string State, long Version,
        Guid? AttemptId, Guid? AccountId, string? OperationKey, string? ProviderReference);
    private sealed record CaptureAmount(long AmountMinor, string Currency);
}
