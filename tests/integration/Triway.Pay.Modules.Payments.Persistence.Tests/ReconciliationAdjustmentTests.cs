using System.Text;
using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Audit;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Reconciliation.Adapters;
using Triway.Pay.Modules.Reconciliation.Application;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class ReconciliationAdjustmentTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed record Actors(Guid Tenant, Guid Importer, Guid Reviewer, Guid Reviewer2);
    private sealed record EntryRow(string Account, string Side, long Amount);

    private readonly PostgresReconciliationStore store = new(fixture.Options);

    private ImportStatement Importer => new(new SyntheticCsvReader(), store,
        new PostgresReconciliationCandidateSource(fixture.Options, new NoAccounts()));

    private sealed class NoAccounts : IProviderAccountDirectory
    {
        public IReadOnlyList<Guid> AccountsFor(Guid tenant, string provider) => [];
    }

    private DecideReviewCase Decider(string? max = null) => new(store, AdjustmentLimit.Parse(max));

    private async Task<Actors> SetupAsync()
    {
        var tenant = new TenantId(Guid.NewGuid());
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')");
        var issuer = new ApiClientIssuer(new ApiCredentialStore(fixture.Options, new DevelopmentCommitmentKey()), TimeProvider.System);
        async Task<Guid> Client() => (await issuer.IssueAsync(tenant, [Scopes.ReconciliationDecide])).Client.ClientId;
        return new(tenant.Value, await Client(), await Client(), await Client());
    }

    private async Task<string> ImportAsync(Actors a, params (string Reference, long Amount)[] rows)
    {
        var total = rows.Sum(r => r.Amount);
        var csv = "version,provider,from,to,reference,date,currency,amount_minor,total_minor\n" + string.Join("\n",
            rows.Select(r => $"1,SIM,2026-01-01,2026-01-31,{r.Reference},2026-01-02,BRL,{r.Amount},{total}"));
        var result = await Importer.ExecuteAsync(a.Tenant, a.Importer, Encoding.UTF8.GetBytes(csv), default);
        return result.Value.StatementId;
    }

    private async Task<Guid> CaseAsync(Actors a, string statement, string reference) =>
        (await store.ListAsync(a.Tenant, null, null, 1000, default))
            .Single(c => c.StatementId == statement && c.Reference == reference).Id;

    private static DecisionData Approve(long amount) => new("Aprovado", "ajuste de teste", amount, "BRL");

    private async Task<int> JournalCountAsync(Guid tenant)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM reconciliation_adjustments WHERE tenant_id = {tenant}
            """).SingleAsync();
    }

    private async Task<int> StateCountAsync(Guid tenant, Guid caseId, string state)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM review_transitions
            WHERE tenant_id = {tenant} AND case_id = {caseId} AND state = {state}
            """).SingleAsync();
    }

    private async Task<List<Guid>> MismatchesAsync(Guid tenant) =>
        [.. await new CaptureLedgerReconciliation(fixture.Options)
            .ListMismatchedReconciliationAdjustmentCaseIdsAsync(new TenantId(tenant))];

    [Theory]
    [InlineData(50L, "PspReceivable", "Debit", "ReconciliationAdjustment", "Credit")]
    [InlineData(-30L, "ReconciliationAdjustment", "Debit", "PspReceivable", "Credit")]
    public async Task ApprovedAdjustmentPostsOneBalancedJournalWithTheExpectedAccountsAndSides(
        long amount, string debit, string debitSide, string credit, string creditSide)
    {
        var a = await SetupAsync();
        var statement = await ImportAsync(a, ("A", amount));
        var id = await CaseAsync(a, statement, "A");

        Assert.Equal(DecisionOutcome.Resolved, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(amount), default));

        await using var db = new PaymentsDbContext(fixture.Options);
        var journal = await db.Database.SqlQuery<Guid>($"""
            SELECT j.id AS "Value" FROM reconciliation_adjustments r
            JOIN journals j ON (j.tenant_id, j.id) = (r.tenant_id, r.journal_id)
            WHERE r.tenant_id = {a.Tenant} AND r.case_id = {id} AND j.currency = 'BRL'
                AND j.source_event_id = {Triway.Pay.Modules.Ledger.Domain.ReconciliationAdjustmentPosting.SourceEventId(a.Tenant, id)}
            """).SingleAsync();
        var entries = await db.Database.SqlQuery<EntryRow>($"""
            SELECT account_id AS "Account", side AS "Side", amount_minor AS "Amount"
            FROM ledger_entries WHERE tenant_id = {a.Tenant} AND journal_id = {journal} ORDER BY side
            """).ToListAsync();
        Assert.Equal([new EntryRow(credit, creditSide, Math.Abs(amount)), new EntryRow(debit, debitSide, Math.Abs(amount))],
            entries.OrderBy(e => e.Side, StringComparer.Ordinal));
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox WHERE tenant_id = {a.Tenant} AND type = 'JournalPosted'
                AND aggregate_id = {journal}
            """).SingleAsync());
        Assert.Empty(await MismatchesAsync(a.Tenant));
    }

    [Fact]
    public async Task RejectionPostsNothingAndIsNotAMismatch()
    {
        var a = await SetupAsync();
        var id = await CaseAsync(a, await ImportAsync(a, ("A", 50)), "A");
        Assert.Equal(DecisionOutcome.Resolved,
            await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id, new("Rejeitado", null, null, null), default));
        Assert.Equal(0, await JournalCountAsync(a.Tenant));
        Assert.Empty(await MismatchesAsync(a.Tenant));
    }

    [Fact]
    public async Task ReplayDoesNotDuplicateAndAConflictingDecisionIsRefused()
    {
        var a = await SetupAsync();
        var id = await CaseAsync(a, await ImportAsync(a, ("A", 50)), "A");
        Assert.Equal(DecisionOutcome.Resolved, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(50), default));
        Assert.Equal(DecisionOutcome.Resolved, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(50), default));
        Assert.Equal(DecisionOutcome.Conflict, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(49), default));
        Assert.Equal(DecisionOutcome.Conflict, await Decider().ExecuteAsync(a.Tenant, a.Reviewer2, id, Approve(50), default));
        Assert.Equal(1, await JournalCountAsync(a.Tenant));
    }

    [Fact]
    public async Task TheSameLineInAnotherStatementCannotBeAdjustedTwiceButCanStillBeRejected()
    {
        var a = await SetupAsync();
        var first = await ImportAsync(a, ("A", 50), ("B", -50));
        var second = await ImportAsync(a, ("A", 50), ("C", 5));
        var third = await ImportAsync(a, ("A", 51));
        var original = await CaseAsync(a, first, "A");
        var reapplied = await CaseAsync(a, second, "A");

        Assert.Equal(DecisionOutcome.Resolved, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, original, Approve(50), default));
        Assert.Equal(DecisionOutcome.LineAlreadyAdjusted,
            await Decider().ExecuteAsync(a.Tenant, a.Reviewer, reapplied, Approve(50), default));
        Assert.Equal(0, await StateCountAsync(a.Tenant, reapplied, "Resolved"));
        Assert.Equal(1, await JournalCountAsync(a.Tenant));
        Assert.Equal(DecisionOutcome.Resolved, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, reapplied,
            new("Rejeitado", null, null, null), default));
        // A different statement amount is a different line under the documented criterion.
        Assert.Equal(DecisionOutcome.Resolved,
            await Decider().ExecuteAsync(a.Tenant, a.Reviewer, await CaseAsync(a, third, "A"), Approve(51), default));
        Assert.Equal(2, await JournalCountAsync(a.Tenant));
        Assert.Empty(await MismatchesAsync(a.Tenant));
    }

    [Fact]
    public async Task ConcurrentDecisionsOnTheSameCaseOrTheSameLineProduceASingleJournal()
    {
        var a = await SetupAsync();
        var first = await ImportAsync(a, ("A", 50), ("B", -50));
        var second = await ImportAsync(a, ("A", 50), ("C", 5));
        var sameCase = await CaseAsync(a, first, "A");
        var results = await Task.WhenAll(
            Decider().ExecuteAsync(a.Tenant, a.Reviewer, sameCase, Approve(50), default),
            Decider().ExecuteAsync(a.Tenant, a.Reviewer2, sameCase, Approve(50), default));
        Assert.Equal([DecisionOutcome.Resolved, DecisionOutcome.Conflict], results.Order());
        Assert.Equal(1, await JournalCountAsync(a.Tenant));

        var b = await SetupAsync();
        var s1 = await ImportAsync(b, ("A", 70), ("B", -70));
        var s2 = await ImportAsync(b, ("A", 70), ("C", 5));
        var lines = await Task.WhenAll(
            Decider().ExecuteAsync(b.Tenant, b.Reviewer, await CaseAsync(b, s1, "A"), Approve(70), default),
            Decider().ExecuteAsync(b.Tenant, b.Reviewer2, await CaseAsync(b, s2, "A"), Approve(70), default));
        Assert.Equal([DecisionOutcome.Resolved, DecisionOutcome.LineAlreadyAdjusted], lines.Order());
        Assert.Equal(1, await JournalCountAsync(b.Tenant));
    }

    [Fact]
    public async Task OverTheLimitIsRefusedWithoutAnyEffect()
    {
        var a = await SetupAsync();
        var id = await CaseAsync(a, await ImportAsync(a, ("A", 5000)), "A");
        Assert.Equal(DecisionOutcome.OverLimit, await Decider("100").ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(101), default));
        Assert.Equal(0, await StateCountAsync(a.Tenant, id, "Resolved"));
        Assert.Equal(0, await JournalCountAsync(a.Tenant));
        Assert.Equal(DecisionOutcome.Resolved, await Decider("100").ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(100), default));
    }

    [Fact]
    public async Task ReplayOfAResolvedDecisionIgnoresALimitLoweredLaterAndDivergentOnesStayConflicts()
    {
        var a = await SetupAsync();
        var id = await CaseAsync(a, await ImportAsync(a, ("A", 5000)), "A");
        Assert.Equal(DecisionOutcome.Resolved, await Decider("1000").ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(500), default));
        Assert.Equal(DecisionOutcome.Resolved, await Decider("100").ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(500), default));
        Assert.Equal(DecisionOutcome.Conflict, await Decider("100").ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(400), default));
        Assert.Equal(1, await JournalCountAsync(a.Tenant));
    }

    [Fact]
    public async Task ACurrencyDifferentFromTheTenantLedgerIsRefusedWithoutEffectAndTheCaseCanStillBeRejected()
    {
        var a = await SetupAsync();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ledger_accounts (tenant_id, id, currency, account_type) VALUES ({a.Tenant}, 'PspReceivable', 'USD', 'Asset')
            """);
        var id = await CaseAsync(a, await ImportAsync(a, ("A", 50)), "A");
        Assert.Equal(DecisionOutcome.CurrencyMismatch, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(50), default));
        Assert.Equal(0, await StateCountAsync(a.Tenant, id, "Resolved"));
        Assert.Equal(0, await JournalCountAsync(a.Tenant));
        Assert.Equal(DecisionOutcome.Resolved, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id,
            new("Rejeitado", null, null, null), default));
    }

    [Fact]
    public async Task ACurrencyTheLedgerDoesNotSupportIsRefusedInsteadOfFailing()
    {
        var a = await SetupAsync();
        var csv = "version,provider,from,to,reference,date,currency,amount_minor,total_minor\n1,SIM,2026-01-01,2026-01-31,A,2026-01-02,USD,50,50";
        var statement = (await Importer.ExecuteAsync(a.Tenant, a.Importer, Encoding.UTF8.GetBytes(csv), default)).Value.StatementId;
        var id = await CaseAsync(a, statement, "A");
        Assert.Equal(DecisionOutcome.CurrencyMismatch, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id,
            new("Aprovado", "ajuste", 50, "USD"), default));
        Assert.Equal(0, await StateCountAsync(a.Tenant, id, "Resolved"));
    }

    [Theory]
    [InlineData(51L)]
    [InlineData(-51L)]
    public async Task TheAdjustmentMagnitudeCannotExceedTheStatementLineAmount(long amount)
    {
        var a = await SetupAsync();
        var id = await CaseAsync(a, await ImportAsync(a, ("A", 50), ("B", -20)), "A");
        Assert.Equal(DecisionOutcome.AboveLineAmount, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(amount), default));
        Assert.Equal(0, await StateCountAsync(a.Tenant, id, "Resolved"));
        Assert.Equal(0, await JournalCountAsync(a.Tenant));
        // The sign is the operator's: a negative adjustment on a positive line is accepted within the magnitude.
        Assert.Equal(DecisionOutcome.Resolved, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(-50), default));
    }

    [Fact]
    public async Task ACaseLineTotalBeyondBigintIsAControlledRefusal()
    {
        var a = await SetupAsync();
        var big = long.MaxValue;
        var csv = "version,provider,from,to,reference,date,currency,amount_minor,total_minor\n" +
            $"1,SIM,2026-01-01,2026-01-31,A,2026-01-02,BRL,{big},0\n1,SIM,2026-01-01,2026-01-31,A,2026-01-02,BRL,{big},0\n" +
            $"1,SIM,2026-01-01,2026-01-31,B,2026-01-02,BRL,-{big},0\n1,SIM,2026-01-01,2026-01-31,B,2026-01-02,BRL,-{big},0";
        var statement = (await Importer.ExecuteAsync(a.Tenant, a.Importer, Encoding.UTF8.GetBytes(csv), default)).Value.StatementId;
        var id = await CaseAsync(a, statement, "A");
        Assert.Equal(DecisionOutcome.LineAmountOutOfRange, await Decider("10000000").ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(5), default));
        Assert.Equal(0, await StateCountAsync(a.Tenant, id, "Resolved"));
    }

    [Fact]
    public async Task TheLedgerReadsToleratePostedAdjustmentJournals()
    {
        var a = await SetupAsync();
        var id = await CaseAsync(a, await ImportAsync(a, ("A", 50)), "A");
        await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(50), default);
        var reads = new PostgresLedgerReadStore(fixture.Options);
        var tenant = new TenantId(a.Tenant);
        var listed = Assert.Single(await reads.ListAsync(tenant, null, 10, default));
        var detail = Assert.IsType<Triway.Pay.Modules.Ledger.Application.JournalDetail>(await reads.FindAsync(tenant, listed.Id, default));
        Assert.Equal((50, 50), (detail.DebitMinor, detail.CreditMinor));
        Assert.Contains(detail.Entries, e => e.AccountId == "ReconciliationAdjustment");
    }

    [Fact]
    public async Task ALedgerFailureUndoesTheWholeDecision()
    {
        var a = await SetupAsync();
        var id = await CaseAsync(a, await ImportAsync(a, ("A", 50)), "A");
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE ledger_entries ADD CONSTRAINT simulate_adjustment_failure CHECK (account_id <> 'ReconciliationAdjustment') NOT VALID
            """);
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => Decider().ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(50), default));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE ledger_entries DROP CONSTRAINT simulate_adjustment_failure");
        }

        Assert.Equal(0, await StateCountAsync(a.Tenant, id, "Resolved"));
        Assert.Equal(0, await JournalCountAsync(a.Tenant));
        Assert.Equal(DecisionOutcome.Resolved, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, id, Approve(50), default));
    }

    [Fact]
    public async Task TenantsAreIsolatedAndTheSameLineIsIndependentPerTenant()
    {
        var a = await SetupAsync();
        var b = await SetupAsync();
        var idA = await CaseAsync(a, await ImportAsync(a, ("A", 50)), "A");
        var idB = await CaseAsync(b, await ImportAsync(b, ("A", 50)), "A");
        Assert.Equal(DecisionOutcome.Missing, await Decider().ExecuteAsync(b.Tenant, b.Reviewer, idA, Approve(50), default));
        Assert.Equal(DecisionOutcome.Resolved, await Decider().ExecuteAsync(a.Tenant, a.Reviewer, idA, Approve(50), default));
        Assert.Equal(DecisionOutcome.Resolved, await Decider().ExecuteAsync(b.Tenant, b.Reviewer, idB, Approve(50), default));
        Assert.Equal(1, await JournalCountAsync(a.Tenant));
        Assert.Equal(1, await JournalCountAsync(b.Tenant));
    }

    [Fact]
    public async Task AdjustmentsApprovedWithoutAJournalAreReportedAsMismatches()
    {
        var a = await SetupAsync();
        var id = await CaseAsync(a, await ImportAsync(a, ("A", 50)), "A");
        await using var db = new PaymentsDbContext(fixture.Options);
        // Legacy shape: a decision recorded as data only, before postings existed.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO review_transitions (tenant_id, case_id, actor, prior, state, decision, reason, amount_minor, currency)
            VALUES ({a.Tenant}, {id}, {a.Reviewer}, 'InReview', 'Resolved', 'Aprovado', 'legado', 50, 'BRL')
            """);
        Assert.Equal([id], await MismatchesAsync(a.Tenant));
    }
}
