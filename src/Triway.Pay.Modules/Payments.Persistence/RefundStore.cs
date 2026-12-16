using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class RefundStore : IRefundStore, IRefundReader
{
    private const string RequestOperation = "refunds.create";
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly string[] ReservedStates = Enum.GetValues<RefundState>()
        .Where(Refund.IsReserved).Select(state => state.ToString()).ToArray();

    private readonly DbContextOptions<PaymentsDbContext> options;
    private readonly TimeProvider clock;
    private readonly TimeSpan retention;

    public RefundStore(DbContextOptions<PaymentsDbContext> options, TimeProvider clock, TimeSpan retention)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        this.options = options;
        this.clock = clock;
        this.retention = retention;
    }

    public async Task<RefundRequestResult> RequestAsync(TenantId tenantId, Guid paymentId, Money amount,
        string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        var refund = new Refund(Guid.NewGuid(), tenantId, paymentId, amount, clock);
        var requested = refund.History[0];
        var keyDigest = SHA256.HashData(Utf8.GetBytes(idempotencyKey));
        var requestDigest = HashRequest(paymentId, amount);
        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO refund_idempotency_records
                (tenant_id, operation, key_digest, request_digest, response_ref, expires_at)
            VALUES
                ({tenantId.Value}, {RequestOperation}, {keyDigest}, {requestDigest}, {refund.Id},
                 {requested.OccurredAtUtc + retention})
            ON CONFLICT (tenant_id, operation, key_digest) DO NOTHING
            """, cancellationToken);
        if (inserted == 0)
        {
            var previous = await db.Database.SqlQuery<IdempotencyRow>($"""
                SELECT request_digest AS "RequestDigest", response_ref AS "ResponseRef"
                FROM refund_idempotency_records
                WHERE tenant_id = {tenantId.Value} AND operation = {RequestOperation} AND key_digest = {keyDigest}
                """).SingleAsync(cancellationToken);

            if (previous.RequestDigest.AsSpan().SequenceEqual(requestDigest))
                return new(RefundRequestOutcome.Accepted, previous.ResponseRef);

            var paymentExists = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM payments WHERE tenant_id = {tenantId.Value} AND id = {paymentId}
                """).AnyAsync(cancellationToken);
            return new(paymentExists ? RefundRequestOutcome.Conflict : RefundRequestOutcome.PaymentNotFound);
        }

        var payment = await LockPaymentAsync(db, tenantId, paymentId, cancellationToken);
        if (payment is null)
            return new(RefundRequestOutcome.PaymentNotFound);
        if (!Refund.IsPaymentEligible(payment.State))
            return new(RefundRequestOutcome.PaymentNotEligible);

        // Read reservations in a new statement after acquiring the lock so it sees the preceding holder's commit.
        var reserved = await SumAsync(db, tenantId, paymentId, ReservedStates, cancellationToken);
        if (!Refund.CanReserve(payment.State, payment.Amount, Money.Create(reserved, payment.Amount.Currency), amount))
            return new(RefundRequestOutcome.InsufficientBalance);

        var capture = await db.Database.SqlQuery<CaptureRow>($"""
            SELECT provider_account_id AS "AccountId", provider_ref AS "Reference"
            FROM payment_attempts
            WHERE tenant_id = {tenantId.Value} AND payment_id = {paymentId} AND state = 'Captured'
            """).SingleOrDefaultAsync(cancellationToken);
        if (capture is null || string.IsNullOrWhiteSpace(capture.Reference))
            return new(RefundRequestOutcome.CaptureReferenceUnavailable);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO refunds
                (tenant_id, id, payment_id, amount_minor, currency, state, provider_account_id, capture_ref,
                 operation_key, version, created_at, updated_at)
            VALUES
                ({tenantId.Value}, {refund.Id}, {paymentId}, {amount.AmountMinor}, {amount.Currency}, 'Requested',
                 {capture.AccountId}, {capture.Reference}, {$"refund-{refund.Id:N}"}, {refund.Version},
                 {requested.OccurredAtUtc}, {requested.OccurredAtUtc})
            """, cancellationToken);
        await InsertTransitionAsync(db, tenantId, refund.Id, requested, cancellationToken);
        await WriteEventAsync(db, tenantId, refund.Id, requested, "RefundRequested", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(RefundRequestOutcome.Accepted, refund.Id);
    }

    public async Task<RefundStatus?> FindAsync(TenantId tenantId, Guid refundId, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var db = new PaymentsDbContext(options);
        var state = await db.Database.SqlQuery<string>($"""
            SELECT state AS "Value" FROM refunds WHERE tenant_id = {tenantId.Value} AND id = {refundId}
            """).SingleOrDefaultAsync(cancellationToken);
        return state is null ? null : new(refundId, tenantId, Enum.Parse<RefundState>(state));
    }

    public async Task<RefundSnapshot?> LoadAsync(TenantId tenantId, Guid refundId, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var db = new PaymentsDbContext(options);
        var row = await db.Database.SqlQuery<SnapshotRow>($"""
            SELECT payment_id AS "PaymentId", amount_minor AS "AmountMinor", currency AS "Currency", state AS "State",
                   version AS "Version", provider_account_id AS "AccountId", capture_ref AS "CaptureReference",
                   operation_key AS "OperationKey"
            FROM refunds WHERE tenant_id = {tenantId.Value} AND id = {refundId}
            """).SingleOrDefaultAsync(cancellationToken);
        if (row is null)
            return null;

        var refund = Refund.Rehydrate(refundId, tenantId, row.PaymentId, Money.Create(row.AmountMinor, row.Currency),
            Enum.Parse<RefundState>(row.State), row.Version, clock);
        return new(refund, row.AccountId, new(row.CaptureReference), new(row.OperationKey));
    }

    public async Task<bool> TryStartAsync(TenantId tenantId, Guid refundId, RefundTransition transition,
        CancellationToken cancellationToken)
    {
        if (transition is not { From: RefundState.Requested, To: RefundState.Processing })
            throw new ArgumentException("Invalid refund start transition.", nameof(transition));

        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await UpdateRefundAsync(db, tenantId, refundId, null, transition, null, cancellationToken))
            return false;

        await InsertTransitionAsync(db, tenantId, refundId, transition, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> TryRecordOutcomeAsync(TenantId tenantId, Guid refundId, Guid paymentId,
        RefundTransition transition, ProviderReference? reference, CancellationToken cancellationToken)
    {
        if (transition.From is not (RefundState.Processing or RefundState.Pending or RefundState.Unknown)
            || transition.To is not (RefundState.Pending or RefundState.Unknown or RefundState.Confirmed or RefundState.Failed)
            || transition.From == transition.To)
            throw new ArgumentException("Invalid refund outcome transition.", nameof(transition));

        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var payment = await LockPaymentAsync(db, tenantId, paymentId, cancellationToken);
        if (payment is null || !await UpdateRefundAsync(db, tenantId, refundId, paymentId, transition,
                reference, cancellationToken))
            return false;

        await InsertTransitionAsync(db, tenantId, refundId, transition, cancellationToken);
        if (transition.To == RefundState.Confirmed)
        {
            await RecordConfirmedPaymentStateAsync(db, payment, cancellationToken);
            await WriteEventAsync(db, tenantId, refundId, transition, "RefundConfirmed", cancellationToken);
            await PostRefundJournalAsync(db, tenantId, refundId, transition, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<Guid>> ListRequestedRefundIdsAsync(TenantId tenantId, int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM refunds
            WHERE tenant_id = {tenantId.Value} AND state = 'Requested'
            ORDER BY updated_at, id
            LIMIT {limit}
            """).ToListAsync(cancellationToken);
    }

    public async Task DeferAsync(TenantId tenantId, Guid refundId, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        var now = clock.GetUtcNow().ToUniversalTime();
        await using var db = new PaymentsDbContext(options);
        // Só o carimbo muda (estado e versão intactos): o item vai para o fim das duas filas, ordenadas por updated_at.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE refunds SET updated_at = {now}
            WHERE tenant_id = {tenantId.Value} AND id = {refundId}
                AND state IN ('Requested', 'Processing', 'Unknown', 'Pending')
            """, cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> ListStuckRefundIdsAsync(TenantId tenantId, DateTimeOffset cutoffUtc,
        int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM refunds
            WHERE tenant_id = {tenantId.Value} AND state IN ('Processing', 'Unknown', 'Pending')
                AND updated_at <= {cutoffUtc}
            ORDER BY updated_at, id
            LIMIT {limit}
            """).ToListAsync(cancellationToken);
    }

    private async Task<PaymentOrder?> LockPaymentAsync(PaymentsDbContext db, TenantId tenantId, Guid paymentId,
        CancellationToken cancellationToken)
    {
        var row = await db.Database.SqlQuery<PaymentSnapshotRow>($"""
            SELECT amount_minor AS "AmountMinor", currency AS "Currency", state AS "State", version AS "Version"
            FROM payments WHERE tenant_id = {tenantId.Value} AND id = {paymentId}
            FOR UPDATE
            """).SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : PaymentOrder.Rehydrate(paymentId, tenantId, Money.Create(row.AmountMinor, row.Currency),
            Enum.Parse<PaymentState>(row.State), row.Version, clock);
    }

    private static Task<long> SumAsync(PaymentsDbContext db, TenantId tenantId, Guid paymentId, string[] states,
        CancellationToken cancellationToken) =>
        db.Database.SqlQuery<long>($"""
            SELECT COALESCE(sum(amount_minor), 0)::bigint AS "Value" FROM refunds
            WHERE tenant_id = {tenantId.Value} AND payment_id = {paymentId} AND state = ANY({states})
            """).SingleAsync(cancellationToken);

    private static async Task PostRefundJournalAsync(PaymentsDbContext db, TenantId tenantId, Guid refundId,
        RefundTransition transition, CancellationToken cancellationToken)
    {
        var refunded = await db.Database.SqlQuery<RefundAmountRow>($"""
            SELECT amount_minor AS "AmountMinor", currency AS "Currency"
            FROM refunds WHERE tenant_id = {tenantId.Value} AND id = {refundId}
            """).SingleAsync(cancellationToken);
        var journal = RefundPosting.CreateJournal(tenantId, Guid.NewGuid(), transition.EventId,
            Money.Create(refunded.AmountMinor, refunded.Currency), transition.OccurredAtUtc);
        if (!await new PostgresLedgerPoster(db).TryPostAsync(journal, cancellationToken))
            throw new InvalidOperationException($"Refund {refundId} confirmation already has a ledger journal.");
    }

    private sealed record RefundAmountRow(long AmountMinor, string Currency);

    private static async Task RecordConfirmedPaymentStateAsync(PaymentsDbContext db, PaymentOrder payment,
        CancellationToken cancellationToken)
    {
        var confirmed = await SumAsync(db, payment.TenantId, payment.Id, [nameof(RefundState.Confirmed)], cancellationToken);
        if (confirmed <= 0 || confirmed > payment.Amount.AmountMinor)
            throw new InvalidOperationException("Confirmed refunds are outside the captured amount.");

        var target = confirmed == payment.Amount.AmountMinor ? PaymentState.Refunded : PaymentState.PartiallyRefunded;
        if (payment.State == PaymentState.PartiallyRefunded && target == payment.State)
            return;

        if (!payment.TryTransition(target, "refund.processor", "RefundConfirmed", Guid.NewGuid())
            || !await PaymentAttemptStore.UpdatePaymentAsync(db, payment.TenantId, payment.Id, payment.History[^1],
                cancellationToken))
            throw new InvalidOperationException("Could not apply the confirmed refund to the locked payment.");

        await PaymentAttemptStore.InsertTransitionAsync(db, payment.TenantId, payment.Id, payment.History[^1],
            cancellationToken);
    }

    private static async Task<bool> UpdateRefundAsync(PaymentsDbContext db, TenantId tenantId, Guid refundId,
        Guid? paymentId, RefundTransition transition, ProviderReference? reference, CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE refunds
            SET state = {transition.To.ToString()}, version = {transition.Version}, updated_at = {transition.OccurredAtUtc},
                provider_ref = COALESCE({reference?.Value}, provider_ref)
            WHERE tenant_id = {tenantId.Value} AND id = {refundId}
                AND payment_id = COALESCE({paymentId}, payment_id)
                AND state = {transition.From?.ToString()} AND version = {transition.Version - 1}
            """, cancellationToken) == 1;

    private static Task InsertTransitionAsync(PaymentsDbContext db, TenantId tenantId, Guid refundId,
        RefundTransition transition, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO refund_transitions
                (tenant_id, refund_id, version, "from", "to", source, reason, occurred_at, event_id)
            VALUES
                ({tenantId.Value}, {refundId}, {transition.Version}, {transition.From?.ToString()}, {transition.To.ToString()},
                 {transition.Source}, {transition.Reason}, {transition.OccurredAtUtc}, {transition.EventId})
            """, cancellationToken);

    private static Task WriteEventAsync(PaymentsDbContext db, TenantId tenantId, Guid refundId,
        RefundTransition transition, string type, CancellationToken cancellationToken) =>
        OutboxWriter.InsertAsync(db, new IntegrationEvent(transition.EventId, type, 1, tenantId.Value, refundId,
            transition.Version, transition.OccurredAtUtc, null, null, "{}"), cancellationToken);

    private static byte[] HashRequest(Guid paymentId, Money amount)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Utf8, leaveOpen: true);
        writer.Write(paymentId.ToByteArray());
        writer.Write(amount.AmountMinor);
        writer.Write(amount.Currency);
        writer.Flush();
        return SHA256.HashData(bytes.ToArray());
    }

    private sealed record PaymentSnapshotRow(long AmountMinor, string Currency, string State, long Version);
    private sealed record CaptureRow(Guid AccountId, string? Reference);
    private sealed record IdempotencyRow(byte[] RequestDigest, Guid ResponseRef);
    private sealed record SnapshotRow(Guid PaymentId, long AmountMinor, string Currency, string State, long Version,
        Guid AccountId, string CaptureReference, string OperationKey);
}
