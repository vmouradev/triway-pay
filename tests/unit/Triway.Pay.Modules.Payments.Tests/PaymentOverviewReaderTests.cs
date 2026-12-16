using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Tests;

public sealed class PaymentOverviewReaderTests
{
    [Fact]
    public async Task EmptyTenantHasEveryStateAtZeroAndNoInventedCurrencies()
    {
        var clock = new Clock();
        var result = await new PaymentOverviewReader(new Store(), clock).ReadAsync(new(Guid.NewGuid()), default);

        Assert.Equal(clock.GetUtcNow(), result.UpdatedAt);
        Assert.Equal(Enum.GetValues<PaymentState>().Length, result.Counts.Count);
        Assert.All(Enum.GetValues<PaymentState>(), state => Assert.Equal(0, result.Counts[state]));
        Assert.Empty(result.CapturedMinor);
    }

    [Fact]
    public async Task CountsAcrossCurrenciesButKeepsOnlyCapturedAmountsByCurrency()
    {
        var store = new Store(
            new(PaymentState.Captured, "JPY", 2, 9007199254740993L),
            new(PaymentState.Captured, "BRL", 1, 345),
            new(PaymentState.Pending, "USD", 4, 0));

        var result = await new PaymentOverviewReader(store, new Clock()).ReadAsync(new(Guid.NewGuid()), default);

        Assert.Equal(3, result.Counts[PaymentState.Captured]);
        Assert.Equal(4, result.Counts[PaymentState.Pending]);
        Assert.Equal(2, result.CapturedMinor.Count);
        Assert.Equal(9007199254740993L, result.CapturedMinor["JPY"]);
        Assert.Equal(345, result.CapturedMinor["BRL"]);
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private sealed class Store(params PaymentGroup[] rows) : IPaymentOverviewStore
    {
        public Task<IReadOnlyList<PaymentGroup>> GroupAsync(TenantId tenant, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PaymentGroup>>(rows);
    }
}
