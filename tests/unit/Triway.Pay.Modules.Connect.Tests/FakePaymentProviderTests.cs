using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Fake;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Connect.Tests;

public class FakePaymentProviderTests
{
    [Theory]
    [InlineData(101, ProviderStatus.Declined, ProviderStatus.Declined, 0)]
    [InlineData(102, ProviderStatus.Pending, ProviderStatus.Pending, 0)]
    [InlineData(103, ProviderStatus.Unknown, ProviderStatus.Captured, 1)]
    [InlineData(104, ProviderStatus.Unknown, ProviderStatus.Declined, 0)]
    [InlineData(105, ProviderStatus.Captured, ProviderStatus.Captured, 1)]
    public async Task Create_simulates_outcome_and_query_reports_actual_state(
        long amount, ProviderStatus initial, ProviderStatus actual, int effects)
    {
        var fake = new FakePaymentProvider();
        IPaymentProvider provider = fake;
        var key = new OperationKey("payment");

        var result = await provider.Create(key, Brl(amount));

        Assert.Equal(initial, result.Status);
        var reference = Assert.IsType<ProviderReference>(result.Reference);
        Assert.Equal(actual, (await provider.Query(reference)).Status);
        Assert.Equal(await provider.Query(reference), await provider.Query(key));
        Assert.Equal(result, await provider.Create(key, Brl(amount)));
        Assert.Equal(effects, fake.AppliedEffectCount);
    }

    [Fact]
    public async Task Tc03_queries_uncertain_capture_before_replaying_with_the_same_key()
    {
        var fake = new FakePaymentProvider();
        IPaymentProvider provider = fake;
        var key = new OperationKey("uncertain-capture");
        var first = await provider.Create(key, Brl(103));
        Assert.Equal(ProviderStatus.Unknown, first.Status);
        Assert.Equal(1, fake.AppliedEffectCount);

        var confirmed = await provider.Query(key);
        Assert.Equal(ProviderStatus.Captured, confirmed.Status);
        Assert.Equal(first.Reference, confirmed.Reference);
        Assert.Equal(first, await provider.Create(key, Brl(103)));
        Assert.Equal(1, fake.AppliedEffectCount);
    }

    [Fact]
    public async Task Pending_capture_advances_once_and_replay_keeps_original_response()
    {
        var fake = new FakePaymentProvider();
        var key = new OperationKey("pending");
        var first = await fake.Create(key, Brl(102));

        Assert.True(fake.ConfirmPending(key));
        Assert.False(fake.ConfirmPending(key));
        Assert.Equal(ProviderStatus.Captured, (await fake.Query(key)).Status);
        Assert.Equal(first, await fake.Create(key, Brl(102)));
        Assert.Equal(1, fake.AppliedEffectCount);
    }

    [Fact]
    public async Task Concurrent_replays_apply_one_effect_and_changed_payload_is_rejected()
    {
        var fake = new FakePaymentProvider();
        var key = new OperationKey("duplicate");
        var results = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => fake.Create(key, Brl(200)))));

        Assert.All(results, result => Assert.Equal(results[0], result));
        await Assert.ThrowsAsync<ArgumentException>(() => fake.Create(key, Brl(300)));
        await Assert.ThrowsAsync<ArgumentException>(() => fake.Refund(key, results[0].Reference!.Value, Brl(100)));
        Assert.Equal(1, fake.AppliedEffectCount);
    }

    [Fact]
    public async Task Refund_supports_partial_and_remaining_balance_and_is_idempotent()
    {
        var fake = new FakePaymentProvider();
        var capture = (await fake.Create(new("payment"), Brl(1000))).Reference!.Value;
        var partial = await fake.Refund(new("partial"), capture, Brl(300));
        var remaining = await fake.Refund(new("remaining"), capture, Brl(700));

        Assert.Equal(ProviderStatus.Captured, partial.Status);
        Assert.Equal(ProviderStatus.Captured, remaining.Status);
        Assert.Equal(partial, await fake.Refund(new("partial"), capture, Brl(300)));
        Assert.Equal(partial, await fake.Query(partial.Reference!.Value));
        Assert.Equal(ProviderStatus.Declined, (await fake.Refund(new("excess"), capture, Brl(100))).Status);
        Assert.Equal(3, fake.AppliedEffectCount);
    }

    [Fact]
    public async Task Uncertain_refund_reserves_balance_until_query_confirms_absence_of_effect()
    {
        var fake = new FakePaymentProvider();
        var capture = (await fake.Create(new("payment"), Brl(1000))).Reference!.Value;
        var key = new OperationKey("uncertain-refund");
        var refund = await fake.Refund(key, capture, Brl(604));

        Assert.Equal(ProviderStatus.Unknown, refund.Status);
        Assert.Equal(ProviderStatus.Declined, (await fake.Refund(new("blocked"), capture, Brl(400))).Status);
        Assert.Equal(1, fake.AppliedEffectCount);
        Assert.Equal(ProviderStatus.Declined, (await fake.Query(key)).Status);
        Assert.Equal(refund, await fake.Refund(key, capture, Brl(604)));
        Assert.Equal(ProviderStatus.Declined, (await fake.Query(refund.Reference!.Value)).Status);
        Assert.Equal(ProviderStatus.Captured, (await fake.Refund(new("full"), capture, Brl(1000))).Status);
        Assert.Equal(ProviderStatus.Declined, (await fake.Refund(new("excess"), capture, Brl(100))).Status);
        Assert.Equal(2, fake.AppliedEffectCount);
    }

    [Fact]
    public async Task Confirmed_uncertain_refund_keeps_its_reservation()
    {
        var fake = new FakePaymentProvider();
        var capture = (await fake.Create(new("payment"), Brl(1000))).Reference!.Value;
        var refund = await fake.Refund(new("uncertain-refund"), capture, Brl(603));

        Assert.Equal(ProviderStatus.Unknown, refund.Status);
        Assert.Equal(ProviderStatus.Captured, (await fake.Query(refund.Reference!.Value)).Status);
        Assert.Equal(ProviderStatus.Declined, (await fake.Refund(new("excess"), capture, Brl(400))).Status);
        Assert.Equal(2, fake.AppliedEffectCount);
    }

    [Fact]
    public async Task Concurrent_refunds_cannot_overspend_the_same_capture()
    {
        var fake = new FakePaymentProvider();
        var capture = (await fake.Create(new("payment"), Brl(1000))).Reference!.Value;
        var results = await Task.WhenAll(
            Task.Run(() => fake.Refund(new("refund-a"), capture, Brl(600))),
            Task.Run(() => fake.Refund(new("refund-b"), capture, Brl(600))));

        Assert.Single(results, result => result.Status == ProviderStatus.Captured);
        Assert.Single(results, result => result.Status == ProviderStatus.Declined);
        Assert.Equal(2, fake.AppliedEffectCount);
    }

    [Fact]
    public async Task Invalid_inputs_and_refund_of_pending_capture_have_no_effect()
    {
        var fake = new FakePaymentProvider();
        var pending = (await fake.Create(new("pending"), Brl(102))).Reference!.Value;

        await Assert.ThrowsAnyAsync<ArgumentException>(() => fake.Create(default, Brl(100)));
        await Assert.ThrowsAsync<ArgumentException>(() => fake.Create(new("invalid-money"), default));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => fake.Refund(new("zero"), pending, Brl(0)));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => fake.Query(default(ProviderReference)));
        Assert.Equal(ProviderStatus.Unknown, (await fake.Query(new OperationKey("missing"))).Status);
        Assert.Equal(ProviderStatus.Declined, (await fake.Refund(new("pending-refund"), pending, Brl(100))).Status);
        Assert.Equal(0, fake.AppliedEffectCount);
    }

    private static Money Brl(long amount) => Money.Create(amount, "BRL");
}
