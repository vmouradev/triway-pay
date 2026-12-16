using System.Text;
using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Audit;
using Triway.Pay.Modules.Connect;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Connect.Fake;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Reconciliation.Adapters;
using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.Modules.Reconciliation.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class ReconciliationCandidateSourceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateOnly From = new(2026, 1, 1);
    private static readonly DateOnly To = new(2026, 1, 31);
    private static readonly DateTimeOffset Noon = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    private sealed class Accounts(Dictionary<(Guid, string), Guid[]> map) : IProviderAccountDirectory
    {
        public IReadOnlyList<Guid> AccountsFor(Guid tenant, string provider) =>
            map.GetValueOrDefault((tenant, provider), []);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private async Task<Guid> TenantAsync()
    {
        var tenant = Guid.NewGuid();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'test')");
        return tenant;
    }

    private async Task SeedAsync(Guid tenant, Guid account, string reference, long amount, DateTimeOffset capturedAt,
        string paymentState = "Captured", string attemptState = "Captured", string currency = "BRL", bool captured = true)
    {
        var payment = Guid.NewGuid();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version)
            VALUES ({tenant}, {payment}, {amount}, {currency}, {paymentState}, 1);
            INSERT INTO payment_attempts (tenant_id, id, payment_id, provider_account_id, provider_ref, state,
                operation_key, created_at, updated_at)
            VALUES ({tenant}, {Guid.NewGuid()}, {payment}, {account}, {reference}, {attemptState},
                {"payment-" + payment.ToString("N")}, {capturedAt}, {capturedAt});
            """);
        if (captured)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO payment_transitions (tenant_id, payment_id, version, "from", "to", source, reason, occurred_at, event_id)
                VALUES ({tenant}, {payment}, 1, 'Pending', 'Captured', 'test', 'seed', {capturedAt}, {Guid.NewGuid()})
                """);
    }

    private PostgresReconciliationCandidateSource Source(Guid tenant, string provider, params Guid[] accounts) =>
        new(fixture.Options, new Accounts(new() { [(tenant, provider)] = accounts }));

    private static DateTimeOffset At(int day, int hour = 12, int minute = 0, int second = 0, int month = 1) =>
        new(2026, month, day, hour, minute, second, TimeSpan.Zero);

    [Fact]
    public async Task ListsOnlyCapturedPaymentsOfTheTenantAccountAndPeriodWithInclusiveUtcEdges()
    {
        var (tenant, other) = (await TenantAsync(), await TenantAsync());
        var (account, otherAccount) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(tenant, account, "first-edge", 100, At(1, 0));
        await SeedAsync(tenant, account, "last-edge", 200, At(31, 23, 59, 59));
        await SeedAsync(tenant, account, "refunded", 300, At(10), "PartiallyRefunded");
        await SeedAsync(tenant, account, "before", 400, At(31, 23, 59, 59, month: 12).AddYears(-1));
        await SeedAsync(tenant, account, "after", 500, At(1, 0, month: 2));
        await SeedAsync(tenant, account, "declined", 600, At(10), "Declined", "Declined", captured: false);
        await SeedAsync(tenant, otherAccount, "other-account", 700, At(10));
        await SeedAsync(other, account, "other-tenant", 800, At(10));
        await SeedAsync(other, account, "first-edge", 100, At(1, 0));

        var found = await Source(tenant, "fake", account).ListAsync(tenant, "fake", From, To, 100, default);

        Assert.Equal(["first-edge:100:2026-01-01", "last-edge:200:2026-01-31", "refunded:300:2026-01-10"],
            found.OrderBy(c => c.Reference).Select(c => $"{c.Reference}:{c.AmountMinor}:{c.Date:yyyy-MM-dd}").ToArray());
        Assert.All(found, c => Assert.Equal((tenant, "BRL"), (c.TenantId, c.Currency)));
    }

    [Fact]
    public async Task APaymentWithTwoCapturedAttemptsIsOneCandidate()
    {
        var tenant = await TenantAsync();
        var account = Guid.NewGuid();
        await SeedAsync(tenant, account, "dup-a", 100, At(10));
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payment_attempts (tenant_id, id, payment_id, provider_account_id, provider_ref, state,
                operation_key, created_at, updated_at)
            SELECT tenant_id, gen_random_uuid(), payment_id, provider_account_id, 'dup-b', 'Captured', 'second',
                created_at, updated_at FROM payment_attempts WHERE tenant_id = {tenant}
            """);

        var found = await Source(tenant, "fake", account).ListAsync(tenant, "fake", From, To, 100, default);

        Assert.Equal("dup-a", Assert.Single(found).Reference);
    }

    [Fact]
    public async Task ReferencesOutsideTheCsvFormatAreNeverCandidates()
    {
        var tenant = await TenantAsync();
        var account = Guid.NewGuid();
        foreach (var bad in new[] { new string('x', 65), "=cmd", "-1", "tab\there", "line\nbreak", "ok\n", "", " " })
            await SeedAsync(tenant, account, bad, 100, At(10));
        await SeedAsync(tenant, account, new string('y', 64), 200, At(10));
        await SeedAsync(tenant, account, "good.ref_1-2", 300, At(10));

        var found = await Source(tenant, "fake", account).ListAsync(tenant, "fake", From, To, 100, default);

        Assert.Equal(["good.ref_1-2", new string('y', 64)], found.Select(c => c.Reference).Order().ToArray());
    }

    [Fact]
    public async Task AnotherProviderOrAnUnmappedProviderHasNoCandidates()
    {
        var tenant = await TenantAsync();
        var account = Guid.NewGuid();
        await SeedAsync(tenant, account, "r", 100, At(10));
        var source = Source(tenant, "fake", account);

        Assert.Empty(await source.ListAsync(tenant, "other-psp", From, To, 100, default));
        Assert.Empty(await source.ListAsync(Guid.NewGuid(), "fake", From, To, 100, default));
        Assert.Single(await source.ListAsync(tenant, "fake", From, To, 100, default));
    }

    [Fact]
    public async Task LimitBoundsTheRowsAndNeverCountsOtherTenants()
    {
        var (tenant, other) = (await TenantAsync(), await TenantAsync());
        var account = Guid.NewGuid();
        for (var i = 0; i < 5; i++)
        {
            await SeedAsync(tenant, account, $"mine-{i}", 100 + i, At(10));
            await SeedAsync(other, account, $"theirs-{i}", 100 + i, At(10));
        }

        var source = Source(tenant, "fake", account);

        Assert.Equal(3, (await source.ListAsync(tenant, "fake", From, To, 3, default)).Count);
        Assert.Equal(5, (await source.ListAsync(tenant, "fake", From, To, 6, default)).Count);
    }

    [Fact]
    public async Task ARealCaptureMatchesItsStatementLineEndToEndAndAReplayDoesNotChangeTheResult()
    {
        var tenant = new TenantId(await TenantAsync());
        var clock = new FixedClock(Noon);
        var payments = new PaymentIdempotencyService(fixture.Options, new(Money.Create(10_000, "BRL")), clock,
            TimeSpan.FromHours(1));
        var created = await payments.CreateAsync(tenant, "payments.create", "k1", new(1200, "BRL", "pix", null));
        var account = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference", [ProviderCapability.Pix]);
        var processor = new PaymentAttemptProcessor(new PaymentAttemptStore(fixture.Options, clock),
            new ProviderRegistry([(account, new FakePaymentProvider())]), clock, TimeSpan.FromMinutes(1));
        await processor.ProcessAsync(tenant, created.PaymentId!.Value);
        await using var db = new PaymentsDbContext(fixture.Options);
        var reference = await db.Database.SqlQuery<string>($"""
            SELECT provider_ref AS "Value" FROM payment_attempts WHERE tenant_id = {tenant.Value}
            """).SingleAsync();
        var issuer = new ApiClientIssuer(new ApiCredentialStore(fixture.Options, new DevelopmentCommitmentKey()), TimeProvider.System);
        var importer = (await issuer.IssueAsync(tenant, [Scopes.ReconciliationWrite])).Client.ClientId;
        var store = new PostgresReconciliationStore(fixture.Options);
        var import = new ImportStatement(new SyntheticCsvReader(), store, Source(tenant.Value, "fake", account.Id));
        string Csv(string line) => "version,provider,from,to,reference,date,currency,amount_minor,total_minor\n" +
            $"1,fake,2026-01-01,2026-01-31,{line},2026-01-15,BRL,1200,1200";

        var matched = (await import.ExecuteAsync(tenant.Value, importer, Encoding.UTF8.GetBytes(Csv(reference)), default)).Value;
        var replay = (await import.ExecuteAsync(tenant.Value, importer, Encoding.UTF8.GetBytes(Csv(reference)), default)).Value;
        var unmatched = (await import.ExecuteAsync(tenant.Value, importer, Encoding.UTF8.GetBytes(Csv("nobody")), default)).Value;

        Assert.Equal((1, 0), (matched.LineCount, matched.CaseCount));
        Assert.Equal(matched, replay);
        // The unmatched statement has a line without candidate and the captured payment without a line.
        Assert.Equal((1, 2), (unmatched.LineCount, unmatched.CaseCount));
        var kinds = (await store.ListAsync(tenant.Value, null, null, 10, default)).Select(c => c.Kind).Order().ToArray();
        Assert.Equal(["CandidatoSemLinha", "LinhaSemCandidato"], kinds);
    }
}
