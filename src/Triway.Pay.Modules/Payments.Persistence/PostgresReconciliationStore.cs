using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PostgresReconciliationStore(DbContextOptions<PaymentsDbContext> options, TimeProvider? clock = null)
    : IReconciliationStore
{
    internal const string LineUniqueConstraint = "ux_reconciliation_adjustments_line";
    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    public async Task<ImportReceipt?> FindImportAsync(Guid tenant, string fingerprint, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<ImportReceipt>($"""
            SELECT fingerprint AS "StatementId", line_count AS "LineCount", case_count AS "CaseCount"
            FROM statement_imports WHERE tenant_id = {tenant} AND fingerprint = {fingerprint}
            """).SingleOrDefaultAsync(ct);
    }

    public async Task<ImportReceipt> ImportAsync(Statement statement, Guid actor, ReviewCase[] reviews, CancellationToken ct)
    {
        var tenant = statement.TenantId;
        var hash = statement.Fingerprint;
        var lines = statement.Lines;
        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO statement_imports
                (tenant_id, fingerprint, provider, period_start, period_end, imported_by, line_count, case_count)
            VALUES ({tenant}, {hash}, {statement.Provider}, {statement.From}, {statement.To}, {actor},
                    {lines.Length}, {reviews.Length})
            ON CONFLICT (tenant_id, fingerprint) DO NOTHING
            """, ct);
        if (inserted == 0)
            return await db.Database.SqlQuery<ImportReceipt>($"""
                SELECT fingerprint AS "StatementId", line_count AS "LineCount", case_count AS "CaseCount"
                FROM statement_imports WHERE tenant_id = {tenant} AND fingerprint = {hash}
                """).SingleAsync(ct);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO statement_lines
                (tenant_id, fingerprint, line, reference, booked_on, currency, amount_minor, total_minor)
            SELECT {tenant}, {hash}, row_number + 1, reference, booked_on, currency, amount_minor, total_minor
            FROM unnest({lines.Select(l => l.Reference).ToArray()}, {lines.Select(l => l.Date).ToArray()},
                        {lines.Select(l => l.Currency).ToArray()}, {lines.Select(l => l.AmountMinor).ToArray()},
                        {lines.Select(l => statement.DeclaredTotals[l.Currency]).ToArray()})
                WITH ORDINALITY AS rows(reference, booked_on, currency, amount_minor, total_minor, row_number)
            """, ct);
        var candidates = reviews.SelectMany(r => r.Discrepancy.Candidates.Select((c, i) => (r.Discrepancy.Reference, i, c))).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH added AS (
                INSERT INTO review_cases (tenant_id, fingerprint, reference, kind)
                SELECT {tenant}, {hash}, reference, kind
                FROM unnest({reviews.Select(r => r.Discrepancy.Reference).ToArray()},
                            {reviews.Select(r => r.Discrepancy.Kind.ToString()).ToArray()}) AS cases(reference, kind)
                RETURNING tenant_id, id, reference
            ),
            stored AS (
                INSERT INTO review_case_candidates (tenant_id, case_id, position, currency, amount_minor, booked_on)
                SELECT added.tenant_id, added.id, c.position, c.currency, c.amount_minor, c.booked_on
                FROM added JOIN unnest({candidates.Select(c => c.Reference).ToArray()},
                                       {candidates.Select(c => c.i).ToArray()},
                                       {candidates.Select(c => c.c.Currency).ToArray()},
                                       {candidates.Select(c => c.c.AmountMinor).ToArray()},
                                       {candidates.Select(c => c.c.Date).ToArray()})
                    AS c(reference, position, currency, amount_minor, booked_on) ON c.reference = added.reference
            )
            INSERT INTO review_transitions (tenant_id, case_id, actor, prior, state)
            SELECT tenant_id, id, {actor}, 'Discrepancy', 'InReview' FROM added
            """, ct);
        await transaction.CommitAsync(ct);
        return new(hash, lines.Length, reviews.Length);
    }

    public async Task<List<CaseSummary>> ListAsync(Guid tenant, string? state, Guid? after, int take, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<CaseSummary>($"""
            SELECT c.id AS "Id", c.fingerprint AS "StatementId", c.reference AS "Reference", c.kind AS "Kind",
                   coalesce(t.state, 'InReview') AS "State", t.decision AS "Decision",
                   t.amount_minor AS "AmountMinor", t.currency AS "Currency"
            FROM review_cases c
            LEFT JOIN review_transitions t ON (t.tenant_id, t.case_id) = (c.tenant_id, c.id) AND t.state = 'Resolved'
            WHERE c.tenant_id = {tenant} AND ({after}::uuid IS NULL OR c.id > {after}::uuid)
                AND ({state}::text IS NULL OR coalesce(t.state, 'InReview') = {state}::text)
            ORDER BY c.id LIMIT {take}
            """).ToListAsync(ct);
    }

    private sealed record Header(string Hash, string Reference, string Kind, Guid Author);
    private sealed record Row(int Line, DateOnly Date, string Currency, long Amount);
    private sealed record CandidateRow(string Currency, long Amount, DateOnly Date);

    public async Task<ReviewInput?> FindAsync(Guid tenant, Guid id, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        var header = await db.Database.SqlQuery<Header>($"""
            SELECT c.fingerprint AS "Hash", c.reference AS "Reference", c.kind AS "Kind", i.imported_by AS "Author"
            FROM review_cases c JOIN statement_imports i USING (tenant_id, fingerprint)
            WHERE c.tenant_id = {tenant} AND c.id = {id}
            """).SingleOrDefaultAsync(ct);
        if (header is null)
            return null;
        // A case without statement line (CandidatoSemLinha) has no rows here, so it is read apart from the lines.
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT line AS "Line", booked_on AS "Date", currency AS "Currency", amount_minor AS "Amount"
            FROM statement_lines
            WHERE tenant_id = {tenant} AND fingerprint = {header.Hash} AND reference = {header.Reference} ORDER BY line
            """).ToListAsync(ct);
        var candidates = await db.Database.SqlQuery<CandidateRow>($"""
            SELECT currency AS "Currency", amount_minor AS "Amount", booked_on AS "Date"
            FROM review_case_candidates WHERE tenant_id = {tenant} AND case_id = {id} ORDER BY position
            """).ToListAsync(ct);
        return new(new(tenant, header.Hash, header.Reference), header.Author, Enum.Parse<DiscrepancyKind>(header.Kind),
            rows.Select(r => new StatementLine(header.Reference, r.Date, r.Currency, r.Amount, new(header.Hash, r.Line))).ToArray(),
            candidates.Select(c => new LedgerCandidate(tenant, header.Reference, c.Currency, c.Amount, c.Date)).ToArray());
    }

    public async Task<ResolveOutcome> ResolveAsync(Guid tenant, Guid id, Guid actor, ReviewCase resolved,
        AdjustmentLimit limit, CancellationToken ct)
    {
        var audit = resolved.History.Last();
        if (audit.Case.TenantId != tenant || audit.Actor != actor.ToString("N"))
            throw new InvalidOperationException("Review identity mismatch.");
        var adjustment = resolved.Adjustment;
        var decision = audit.Decision!.Value.ToString();
        await using var db = new PaymentsDbContext(options);
        // Decision, history, adjustment journal and its outbox event commit together or not at all.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO review_transitions (tenant_id, case_id, actor, prior, state, decision, reason, amount_minor, currency)
            SELECT t.tenant_id, t.case_id, {actor}, 'InReview', 'Resolved', {decision}, {audit.Reason},
                   {adjustment?.AmountMinor}, {adjustment?.Currency}
            FROM review_transitions t JOIN review_cases c ON (t.tenant_id, t.case_id) = (c.tenant_id, c.id)
            WHERE t.tenant_id = {tenant} AND t.case_id = {id} AND t.state = 'InReview'
                AND c.fingerprint = {audit.Case.StatementId} AND c.reference = {audit.Case.Reference}
                AND ({decision} = 'Rejeitado' OR actor <> {actor})
            ON CONFLICT (tenant_id, case_id, state) DO NOTHING
            """, ct);
        if (inserted == 1)
        {
            // Any refusal below abandons the transaction, which also undoes the transition just inserted.
            if (adjustment is not null && await PostAdjustmentAsync(db, tenant, id, adjustment, limit, ct) is { } refusal)
                return refusal;
            await transaction.CommitAsync(ct);
            return ResolveOutcome.Resolved;
        }

        return await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM review_transitions WHERE tenant_id = {tenant} AND case_id = {id}
                AND state = 'Resolved' AND actor = {actor} AND decision = {decision}
                AND reason IS NOT DISTINCT FROM {audit.Reason}
                AND amount_minor IS NOT DISTINCT FROM {adjustment?.AmountMinor}
                AND currency IS NOT DISTINCT FROM {adjustment?.Currency}
            ) AS "Value"
            """).SingleAsync(ct) ? ResolveOutcome.Resolved : ResolveOutcome.Conflict;
    }

    private sealed record LineRow(string Provider, string Reference, decimal LineAmountMinor);

    // Returns null on success or the refusal. LineAlreadyAdjusted means the same statement line (tenant, provider,
    // reference, currency, line amount) was already adjusted through another case.
    private async Task<ResolveOutcome?> PostAdjustmentAsync(PaymentsDbContext db, Guid tenant, Guid id,
        Adjustment adjustment, AdjustmentLimit limit, CancellationToken ct)
    {
        if (!limit.Allows(adjustment.AmountMinor))
            return ResolveOutcome.OverLimit;
        // The ledger keeps one currency per account and tenant; a different currency would violate its foreign key.
        var ledgerCurrency = await db.Database.SqlQuery<string>($"""
            SELECT currency AS "Value" FROM ledger_accounts
            WHERE tenant_id = {tenant} AND id = {ChartOfAccounts.PspReceivable.Id}
            """).SingleOrDefaultAsync(ct);
        if (ledgerCurrency is not null && ledgerCurrency != adjustment.Currency)
            return ResolveOutcome.CurrencyMismatch;
        var line = await db.Database.SqlQuery<LineRow>($"""
            SELECT i.provider AS "Provider", c.reference AS "Reference", sum(l.amount_minor) AS "LineAmountMinor"
            FROM review_cases c JOIN statement_imports i USING (tenant_id, fingerprint)
            JOIN statement_lines l ON (l.tenant_id, l.fingerprint, l.reference) = (c.tenant_id, c.fingerprint, c.reference)
                AND l.currency = {adjustment.Currency}
            WHERE c.tenant_id = {tenant} AND c.id = {id}
            GROUP BY i.provider, c.reference
            """).SingleOrDefaultAsync(ct);
        if (line is null)
            return ResolveOutcome.CurrencyMismatch;
        // The adjustment sign is the operator's; only the magnitude is bounded by the statement line.
        if (line.LineAmountMinor is > long.MaxValue or < -long.MaxValue)
            return ResolveOutcome.LineAmountOutOfRange;
        if (Math.Abs((decimal)adjustment.AmountMinor) > Math.Abs(line.LineAmountMinor))
            return ResolveOutcome.AboveLineAmount;
        Journal journal;
        try
        {
            journal = ReconciliationAdjustmentPosting.CreateJournal(new TenantId(tenant), Guid.NewGuid(),
                ReconciliationAdjustmentPosting.SourceEventId(tenant, id), adjustment.AmountMinor, adjustment.Currency,
                clock.GetUtcNow().ToUniversalTime());
        }
        catch (ArgumentException)
        {
            return ResolveOutcome.CurrencyMismatch; // currency unsupported by the ledger (Money)
        }

        try
        {
            if (!await new PostgresLedgerPoster(db).TryPostAsync(journal, ct))
                throw new InvalidOperationException("The reconciliation case already has an adjustment journal.");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reconciliation_adjustments
                    (tenant_id, case_id, journal_id, provider, reference, currency, line_amount_minor, amount_minor)
                VALUES ({tenant}, {id}, {journal.Id}, {line.Provider}, {line.Reference}, {adjustment.Currency},
                        {(long)line.LineAmountMinor}, {adjustment.AmountMinor})
                """, ct);
            return null;
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation
            && error.ConstraintName == LineUniqueConstraint)
        {
            return ResolveOutcome.LineAlreadyAdjusted;
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return ResolveOutcome.CurrencyMismatch; // safety net: the account currency check raced or was bypassed
        }
    }
}
