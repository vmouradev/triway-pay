using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class PooledReadIsolationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ConcurrentReadsNeverLeakAcrossTenantsOrCalls()
    {
        var service = new PaymentIdempotencyService(fixture.Options, new(Money.Create(10_000, "BRL")),
            new FixedClock(Now), TimeSpan.FromHours(1));
        var first = await SeedAsync(service, 1200);
        var second = await SeedAsync(service, 3400);

        var checks = Enumerable.Range(0, 400).Select(async i =>
        {
            var (own, other) = i % 2 == 0 ? (first, second) : (second, first);
            var found = await service.FindAsync(own.Tenant, own.Payment);
            var crossed = await service.FindAsync(own.Tenant, other.Payment);
            var missing = await service.FindAsync(own.Tenant, Guid.NewGuid());
            return found is { } order && order.Id == own.Payment && order.TenantId == own.Tenant &&
                order.Amount.AmountMinor == own.Amount && crossed is null && missing is null;
        });

        Assert.All(await Task.WhenAll(checks), Assert.True);
    }

    private async Task<(TenantId Tenant, Guid Payment, long Amount)> SeedAsync(PaymentIdempotencyService service,
        long amount)
    {
        var tenant = new TenantId(Guid.NewGuid());
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')
            """);
        var result = await service.CreateAsync(tenant, "payments.create", $"pool-{amount}",
            new(amount, "BRL", "pix", "test-ref"));
        Assert.Equal(CreatePaymentOutcome.Succeeded, result.Outcome);
        return (tenant, result.PaymentId!.Value, amount);
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
