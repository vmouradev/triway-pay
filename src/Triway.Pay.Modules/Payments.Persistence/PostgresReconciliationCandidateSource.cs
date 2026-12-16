using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

/// <summary>
/// Read-only. Candidates are the payments captured through the tenant's accounts of the statement provider (ADR 031).
/// The reference is the provider reference of the captured attempt and the date is the UTC day of the capture.
/// </summary>
public sealed class PostgresReconciliationCandidateSource(DbContextOptions<PaymentsDbContext> options,
    IProviderAccountDirectory accounts) : IReconciliationCandidateSource
{
    // Same token rule as the CSV v1 reference, capped at the 64 characters of review_cases.reference.
    private const string ReferencePattern = "^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$";

    private sealed record Row(string Reference, string Currency, long AmountMinor, DateOnly Date);

    public async Task<IReadOnlyList<LedgerCandidate>> ListAsync(Guid tenant, string provider, DateOnly from, DateOnly to,
        int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenant, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var providerAccounts = accounts.AccountsFor(tenant, provider).ToArray();
        if (providerAccounts.Length == 0)
            return [];

        // Half-open UTC window [from, to + 1 day): both statement days are fully included.
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        await using var db = new PaymentsDbContext(options);
        // One candidate per payment (DISTINCT ON), then the deterministic order. References the CSV cannot express are
        // dropped silently in SQL, so they never count toward the cap and their value is never read or logged.
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT "Reference", "Currency", "AmountMinor", "Date"
            FROM (
                SELECT DISTINCT ON (p.id) a.provider_ref AS "Reference", p.currency AS "Currency",
                       p.amount_minor AS "AmountMinor", (t.occurred_at AT TIME ZONE 'UTC')::date AS "Date",
                       t.occurred_at AS captured_at, p.id AS payment_id
                FROM payments p
                JOIN payment_attempts a ON (a.tenant_id, a.payment_id) = (p.tenant_id, p.id) AND a.state = 'Captured'
                JOIN payment_transitions t ON (t.tenant_id, t.payment_id) = (p.tenant_id, p.id) AND t."to" = 'Captured'
                WHERE p.tenant_id = {tenant} AND a.provider_account_id = ANY({providerAccounts})
                    AND a.provider_ref COLLATE "C" ~ {ReferencePattern}
                    AND t.occurred_at >= {start} AND t.occurred_at < {end}
                ORDER BY p.id, t.occurred_at, a.provider_ref
            ) one_per_payment
            ORDER BY captured_at, payment_id
            LIMIT {limit}
            """).ToListAsync(ct);
        return rows.Select(r => new LedgerCandidate(tenant, r.Reference, r.Currency, r.AmountMinor, r.Date)).ToArray();
    }
}
