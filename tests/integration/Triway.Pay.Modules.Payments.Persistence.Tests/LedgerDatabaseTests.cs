using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Application;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class LedgerDatabaseTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ReadsOnlyTenantJournalsWithExclusiveTieBreakerAndReversal()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var tenant = new TenantId(await CreateTenantAsync(db));
        var other = new TenantId(await CreateTenantAsync(db));
        var foreign = await PostPairAsync(db, other.Value, Guid.NewGuid(), 500);
        var original = CapturePosting.CreateJournal(tenant, Guid.NewGuid(), Guid.NewGuid(), Money.Create(305, "BRL"), Now);
        var reversal = original.Reverse(Guid.NewGuid(), Guid.NewGuid(), Now.AddMinutes(1));
        var tied = await PostPairAsync(db, tenant.Value, Guid.NewGuid(), 100);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var poster = new PostgresLedgerPoster(db);
            Assert.True(await poster.TryPostAsync(original, default));
            Assert.True(await poster.TryPostAsync(reversal, default));
            await transaction.CommitAsync();
        }

        var reader = new LedgerReader(new PostgresLedgerReadStore(fixture.Options));
        var first = (await reader.ListAsync(tenant, null, 2, default)).Page!;
        Assert.NotNull(first.NextCursor);
        var last = (await reader.ListAsync(tenant, first.NextCursor, 2, default)).Page!;
        Assert.Null(last.NextCursor);
        Assert.Equal(new[] { reversal.Id }.Concat(new[] { original.Id, tied }.OrderDescending()),
            first.Items.Concat(last.Items).Select(j => j.Id));
        Assert.Null(await reader.FindAsync(tenant, foreign, default));
        Assert.Null(await reader.FindAsync(other, reversal.Id, default));
        var detail = Assert.IsType<JournalDetail>(await reader.FindAsync(tenant, reversal.Id, default));
        Assert.Equal(original.Id, detail.Journal.ReversesJournalId);
        Assert.Equal(reversal.SourceEventId, detail.Journal.SourceEventId);
        Assert.Equal(reversal.Entries.OrderBy(e => e.AccountId), detail.Entries.OrderBy(e => e.AccountId));
    }

    [Fact]
    public async Task ConcurrentFirstPostingsOfANewTenantCreateTheChartOnceAndNeverFail()
    {
        for (var round = 0; round < 8; round++)
        {
            Guid tenantId;
            await using (var setup = new PaymentsDbContext(fixture.Options))
                tenantId = await CreateTenantAsync(setup);
            var tenant = new TenantId(tenantId);
            var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
            {
                await using var db = new PaymentsDbContext(fixture.Options);
                await using var transaction = await db.Database.BeginTransactionAsync();
                var journal = CapturePosting.CreateJournal(tenant, Guid.NewGuid(), Guid.NewGuid(), Money.Create(100, "BRL"), Now);
                var posted = await new PostgresLedgerPoster(db).TryPostAsync(journal, default);
                await transaction.CommitAsync();
                return posted;
            }));
            Assert.All(results, Assert.True);
            await using var check = new PaymentsDbContext(fixture.Options);
            var accounts = await check.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM ledger_accounts WHERE tenant_id = {tenantId}").SingleAsync();
            Assert.Equal(ChartOfAccounts.Accounts.Count, accounts);
        }
    }

    [Theory]
    [InlineData(100, 99)]
    [InlineData(0, 0)]
    public async Task Tc07RejectsInvalidJournalAtCommit(long debit, long credit)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var tenant = await CreateTenantAsync(db);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var journal = await InsertJournalAsync(db, tenant, Guid.NewGuid());
        if (debit > 0)
            await InsertPairAsync(db, tenant, journal, debit, credit);

        var failure = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.Equal("ck_journals_balanced", failure.ConstraintName);
    }

    [Fact]
    public async Task LaterEntriesAreValidatedEvenAfterForcingTheJournalConstraint()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var tenant = await CreateTenantAsync(db);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var journal = await InsertJournalAsync(db, tenant, Guid.NewGuid());
        await InsertPairAsync(db, tenant, journal, 100, 100);
        await db.Database.ExecuteSqlRawAsync("SET CONSTRAINTS journals_check_balance IMMEDIATE");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ledger_accounts (tenant_id, id, currency, account_type)
            VALUES ({tenant}, 'MerchantBank', 'BRL', 'Asset')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ledger_entries (tenant_id, journal_id, account_id, currency, side, amount_minor)
            VALUES ({tenant}, {journal}, 'MerchantBank', 'BRL', 'Debit', 1)
            """);
        var failure = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync());
        Assert.Equal("ck_journals_balanced", failure.ConstraintName);
    }

    [Fact]
    public async Task ReversalPostsAnInverseJournalAndDuplicateSourceHasNoEffect()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var tenant = new TenantId(await CreateTenantAsync(db));
        var original = CapturePosting.CreateJournal(tenant, Guid.NewGuid(), Guid.NewGuid(), Money.Create(305, "BRL"), Now);
        var reversal = original.Reverse(Guid.NewGuid(), Guid.NewGuid(), Now.AddMinutes(1));
        var poster = new PostgresLedgerPoster(db);

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            Assert.True(await poster.TryPostAsync(original, default));
            Assert.True(await poster.TryPostAsync(reversal, default));
            await transaction.CommitAsync();
        }

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var replay = original.Reverse(Guid.NewGuid(), reversal.SourceEventId, reversal.PostedAtUtc);
            Assert.False(await poster.TryPostAsync(replay, default));
            await transaction.CommitAsync();
        }

        Assert.Equal(original.Id, await db.Database.SqlQuery<Guid>($"""
            SELECT reverses_journal_id AS "Value" FROM journals
            WHERE tenant_id = {tenant.Value} AND id = {reversal.Id}
            """).SingleAsync());
        var balances = await db.Database.SqlQuery<long>($"""
            SELECT sum(CASE side WHEN 'Debit' THEN amount_minor ELSE -amount_minor END)::bigint AS "Value"
            FROM ledger_entries WHERE tenant_id = {tenant.Value} GROUP BY account_id
            """).ToListAsync();
        Assert.Equal(new[] { 0L, 0L }, balances);
        Assert.Equal(2L, await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM outbox WHERE tenant_id = {tenant.Value} AND type = 'JournalPosted'
            """).SingleAsync());
    }

    [Fact]
    public async Task MigrationBackfillsPreviouslyRecordedCapture()
    {
        var connection = await fixture.CreateEmptyDatabaseConnectionStringAsync();
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(connection, postgres => postgres.SetPostgresVersion(17, 0)).Options;
        await using var db = new PaymentsDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20261214000000_AddPaymentAttemptsAndTransitions");
        var tenant = await CreateTenantAsync(db);
        var payment = Guid.NewGuid();
        var source = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version)
            VALUES ({tenant}, {payment}, 3000000001, 'BRL', 'Captured', 2);
            INSERT INTO payment_transitions
                (tenant_id, payment_id, version, "from", "to", source, reason, occurred_at, event_id)
            VALUES ({tenant}, {payment}, 2, 'Processing', 'Captured', 'test', 'test', {Now}, {source})
            """);

        await db.Database.MigrateAsync();

        Assert.Empty(await new CaptureLedgerReconciliation(options).ListMismatchedPaymentIdsAsync(new(tenant)));
        var posted = await db.Database.SqlQuery<Guid>($"""
            SELECT j.source_event_id AS "Value"
            FROM journals j JOIN outbox o ON (o.tenant_id, o.aggregate_id) = (j.tenant_id, j.id)
            WHERE j.tenant_id = {tenant} AND o.type = 'JournalPosted' AND o.version = 1
            """).ToListAsync();
        Assert.Equal(source, Assert.Single(posted));
    }

    [Fact]
    public async Task PostedJournalRejectsUpdatesDeletesAndBalancedAppends()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var tenant = await CreateTenantAsync(db);
        var journal = await PostPairAsync(db, tenant, Guid.NewGuid(), 3_000_000_001);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ledger_accounts (tenant_id, id, currency, account_type) VALUES
                ({tenant}, 'MerchantBank', 'BRL', 'Asset'), ({tenant}, 'FeeExpense', 'BRL', 'Expense')
            """);

        FormattableString[] mutations =
        [
            $"UPDATE journals SET posted_at = posted_at WHERE tenant_id = {tenant} AND id = {journal}",
            $"DELETE FROM journals WHERE tenant_id = {tenant} AND id = {journal}",
            $"UPDATE ledger_entries SET amount_minor = 1 WHERE tenant_id = {tenant} AND journal_id = {journal}",
            $"DELETE FROM ledger_entries WHERE tenant_id = {tenant} AND journal_id = {journal}",
            $"""
            INSERT INTO ledger_entries (tenant_id, journal_id, account_id, currency, side, amount_minor) VALUES
                ({tenant}, {journal}, 'MerchantBank', 'BRL', 'Debit', 1),
                ({tenant}, {journal}, 'FeeExpense', 'BRL', 'Credit', 1)
            """
        ];
        foreach (var mutation in mutations)
        {
            var error = await Assert.ThrowsAsync<PostgresException>(
                () => db.Database.ExecuteSqlInterpolatedAsync(mutation));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        }

        var amounts = await db.Database.SqlQuery<long>($"""
            SELECT amount_minor AS "Value" FROM ledger_entries
            WHERE tenant_id = {tenant} AND journal_id = {journal} AND pg_typeof(amount_minor) = 'bigint'::regtype
            """).ToListAsync();
        Assert.Equal(new[] { 3_000_000_001L, 3_000_000_001L }, amounts);
    }

    [Fact]
    public async Task TenantKeysScopeSourceUniquenessAccountsAndReversals()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var owner = await CreateTenantAsync(db);
        var other = await CreateTenantAsync(db);
        var source = Guid.NewGuid();
        var original = await PostPairAsync(db, owner, source, 10);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, (await Assert.ThrowsAsync<PostgresException>(
            () => InsertJournalAsync(db, owner, source))).SqlState);

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, (await Assert.ThrowsAsync<PostgresException>(
            () => InsertJournalAsync(db, other, Guid.NewGuid(), original))).SqlState);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var foreignJournal = await InsertJournalAsync(db, other, Guid.NewGuid());
            var foreign = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ledger_entries (tenant_id, journal_id, account_id, currency, side, amount_minor)
                VALUES ({other}, {foreignJournal}, 'PspReceivable', 'BRL', 'Debit', 1)
                """));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, foreign.SqlState);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ledger_accounts (tenant_id, id, currency, account_type)
            SELECT {other}, id, currency, account_type FROM ledger_accounts WHERE tenant_id = {owner}
            """);
        await PostPairAsync(db, other, source, 20);
    }

    private static async Task<Guid> CreateTenantAsync(PaymentsDbContext db)
    {
        var tenant = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'test')
            """);
        return tenant;
    }

    private static async Task<Guid> PostPairAsync(PaymentsDbContext db, Guid tenant, Guid source, long amount)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var journal = await InsertJournalAsync(db, tenant, source);
        await InsertPairAsync(db, tenant, journal, amount, amount);
        await transaction.CommitAsync();
        return journal;
    }

    private static async Task<Guid> InsertJournalAsync(PaymentsDbContext db, Guid tenant, Guid source,
        Guid? reverses = null)
    {
        var journal = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO journals (tenant_id, id, source_event_id, currency, posted_at, reverses_journal_id)
            VALUES ({tenant}, {journal}, {source}, 'BRL', {Now}, {reverses})
            """);
        return journal;
    }

    private static async Task InsertPairAsync(PaymentsDbContext db, Guid tenant, Guid journal, long debit, long credit)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ledger_accounts (tenant_id, id, currency, account_type) VALUES
                ({tenant}, 'PspReceivable', 'BRL', 'Asset'), ({tenant}, 'SalesClearing', 'BRL', 'Revenue')
            ON CONFLICT (tenant_id, id) DO NOTHING
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ledger_entries (tenant_id, journal_id, account_id, currency, side, amount_minor) VALUES
                ({tenant}, {journal}, 'PspReceivable', 'BRL', 'Debit', {debit}),
                ({tenant}, {journal}, 'SalesClearing', 'BRL', 'Credit', {credit})
            """);
    }
}
