using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class CaptureLedgerReconciliation(DbContextOptions<PaymentsDbContext> options)
{
    public async Task<IReadOnlyList<Guid>> ListMismatchedPaymentIdsAsync(TenantId tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<Guid>($"""
            SELECT p.id AS "Value"
            FROM payments p
            LEFT JOIN payment_transitions t ON (t.tenant_id, t.payment_id) = (p.tenant_id, p.id)
                AND t."to" = 'Captured'
            LEFT JOIN journals j ON (j.tenant_id, j.source_event_id) = (t.tenant_id, t.event_id)
            LEFT JOIN LATERAL (
                SELECT sum(e.amount_minor) FILTER (WHERE e.side = 'Debit') AS debits,
                       sum(e.amount_minor) FILTER (WHERE e.side = 'Credit') AS credits
                FROM ledger_entries e WHERE (e.tenant_id, e.journal_id) = (j.tenant_id, j.id)
            ) amounts ON true
            WHERE p.tenant_id = {tenantId.Value} AND p.state IN ('Captured', 'PartiallyRefunded', 'Refunded')
            GROUP BY p.id, p.currency, p.amount_minor
            HAVING count(j.id) <> 1
                OR count(j.id) FILTER (
                    WHERE j.reverses_journal_id IS NULL AND j.currency = p.currency
                        AND amounts.debits = p.amount_minor AND amounts.credits = p.amount_minor
                ) <> 1
            ORDER BY p.id
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> ListMismatchedRefundIdsAsync(TenantId tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value"
            FROM refunds r
            LEFT JOIN refund_transitions t ON (t.tenant_id, t.refund_id) = (r.tenant_id, r.id)
                AND t."to" = 'Confirmed'
            LEFT JOIN journals j ON (j.tenant_id, j.source_event_id) = (t.tenant_id, t.event_id)
            LEFT JOIN ledger_entries e ON (e.tenant_id, e.journal_id) = (j.tenant_id, j.id)
            WHERE r.tenant_id = {tenantId.Value} AND r.state = 'Confirmed'
            GROUP BY r.id, r.currency, r.amount_minor
            HAVING count(DISTINCT j.id) <> 1
                OR count(j.id) FILTER (WHERE j.reverses_journal_id IS NOT NULL) > 0
                OR count(e.account_id) <> 2
                OR count(*) FILTER (WHERE e.account_id = 'SalesClearing' AND e.side = 'Debit'
                    AND e.amount_minor = r.amount_minor AND j.currency = r.currency) <> 1
                OR count(*) FILTER (WHERE e.account_id = 'PspReceivable' AND e.side = 'Credit'
                    AND e.amount_minor = r.amount_minor AND j.currency = r.currency) <> 1
            ORDER BY r.id
            """).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Cases whose resolution disagrees with the ledger: an approved adjustment without exactly one balanced journal
    /// (PspReceivable/ReconciliationAdjustment, sides by sign, absolute amount, same currency) or a rejection with one.
    /// Adjustments approved before the posting existed have no journal and are listed (no backfill; forward-fix only).
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ListMismatchedReconciliationAdjustmentCaseIdsAsync(TenantId tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<Guid>($"""
            SELECT t.case_id AS "Value"
            FROM review_transitions t
            LEFT JOIN reconciliation_adjustments a ON (a.tenant_id, a.case_id) = (t.tenant_id, t.case_id)
            LEFT JOIN journals j ON (j.tenant_id, j.id) = (a.tenant_id, a.journal_id)
            LEFT JOIN LATERAL (
                SELECT count(*) AS entries,
                    count(*) FILTER (WHERE e.side = 'Debit' AND e.amount_minor = abs(t.amount_minor::numeric)
                        AND e.account_id = CASE WHEN t.amount_minor > 0 THEN 'PspReceivable'
                                                ELSE 'ReconciliationAdjustment' END) AS debits,
                    count(*) FILTER (WHERE e.side = 'Credit' AND e.amount_minor = abs(t.amount_minor::numeric)
                        AND e.account_id = CASE WHEN t.amount_minor > 0 THEN 'ReconciliationAdjustment'
                                                ELSE 'PspReceivable' END) AS credits
                FROM ledger_entries e WHERE (e.tenant_id, e.journal_id) = (j.tenant_id, j.id)
            ) x ON true
            WHERE t.tenant_id = {tenantId.Value} AND t.state = 'Resolved'
                AND (t.decision = 'Aprovado' AND (a.case_id IS NULL OR a.amount_minor <> t.amount_minor
                        OR j.currency IS DISTINCT FROM t.currency OR x.entries IS DISTINCT FROM 2
                        OR x.debits IS DISTINCT FROM 1 OR x.credits IS DISTINCT FROM 1)
                    OR t.decision = 'Rejeitado' AND a.case_id IS NOT NULL)
            ORDER BY t.case_id
            """).ToListAsync(cancellationToken);
    }
}
