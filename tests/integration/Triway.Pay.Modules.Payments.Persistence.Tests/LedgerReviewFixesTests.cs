using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

// Achados da revisão independente (agy) do B09: reconciliação, formato do causation_id e reversão única.
public sealed class LedgerReviewFixesTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 14, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("PartiallyRefunded")]
    [InlineData("Refunded")]
    public async Task ReconciliationCoversPaymentsThatWereCapturedAndLaterRefunded(string state)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var tenant = await CreateTenantAsync(db);
        var withJournal = Guid.NewGuid();
        var withoutJournal = Guid.NewGuid();
        var capturedSource = Guid.NewGuid();
        await InsertCapturedPaymentAsync(db, tenant, withJournal, state, capturedSource);
        await InsertCapturedPaymentAsync(db, tenant, withoutJournal, state, Guid.NewGuid());

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var journal = CapturePosting.CreateJournal(new(tenant), Guid.NewGuid(), capturedSource,
                Money.Create(5000, "BRL"), Now);
            Assert.True(await new PostgresLedgerPoster(db).TryPostAsync(journal, default));
            await transaction.CommitAsync();
        }

        var mismatched = await new CaptureLedgerReconciliation(fixture.Options).ListMismatchedPaymentIdsAsync(new(tenant));

        Assert.Equal(withoutJournal, Assert.Single(mismatched));
    }

    [Fact]
    public async Task SecondReversalOfTheSameJournalIsRejectedByTheDatabase()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var tenant = new TenantId(await CreateTenantAsync(db));
        var original = CapturePosting.CreateJournal(tenant, Guid.NewGuid(), Guid.NewGuid(), Money.Create(305, "BRL"), Now);
        var poster = new PostgresLedgerPoster(db);
        await using var transaction = await db.Database.BeginTransactionAsync();
        Assert.True(await poster.TryPostAsync(original, default));
        Assert.True(await poster.TryPostAsync(original.Reverse(Guid.NewGuid(), Guid.NewGuid(), Now.AddMinutes(1)), default));

        var duplicate = original.Reverse(Guid.NewGuid(), Guid.NewGuid(), Now.AddMinutes(2));
        var error = await Assert.ThrowsAnyAsync<Exception>(() => poster.TryPostAsync(duplicate, default));

        Assert.Contains("23505", error.ToString());
    }

    [Fact]
    public async Task BackfilledJournalPostedEventsUseTheSameCausationFormatAsNewOnes()
    {
        var connection = await fixture.CreateEmptyDatabaseConnectionStringAsync();
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(connection, postgres => postgres.SetPostgresVersion(17, 0)).Options;
        await using var db = new PaymentsDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20261214000000_AddPaymentAttemptsAndTransitions");
        var tenant = await CreateTenantAsync(db);
        await InsertCapturedPaymentAsync(db, tenant, Guid.NewGuid(), "Captured", Guid.NewGuid());

        await db.Database.MigrateAsync();

        var causations = await db.Database.SqlQuery<string>($"""
            SELECT causation_id AS "Value" FROM outbox WHERE tenant_id = {tenant} AND type = 'JournalPosted'
            """).ToListAsync();
        var causation = Assert.Single(causations);
        Assert.Matches(new Regex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$"), causation);
    }

    private static async Task<Guid> CreateTenantAsync(PaymentsDbContext db)
    {
        var tenant = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'test')
            """);
        return tenant;
    }

    private static Task InsertCapturedPaymentAsync(PaymentsDbContext db, Guid tenant, Guid payment, string state, Guid source) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version)
            VALUES ({tenant}, {payment}, 5000, 'BRL', {state}, 3);
            INSERT INTO payment_transitions
                (tenant_id, payment_id, version, "from", "to", source, reason, occurred_at, event_id)
            VALUES ({tenant}, {payment}, 2, 'Processing', 'Captured', 'test', 'test', {Now}, {source})
            """);
}
