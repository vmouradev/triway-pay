using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Fake;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Connect.ContractTests;

public abstract class IPaymentProviderContract
{
    protected sealed record Scenario(IPaymentProvider Provider, Func<long> CountEffects,
        Func<OperationKey, Task<ProviderResult>> CreateWithTransportFailure);

    protected abstract Scenario CreateScenario();
    protected virtual long CapturableAmount => 1000;
    protected virtual long ExactAmount => 9_007_199_254_741_005L;

    protected Money Brl(long amount) => Money.Create(amount, "BRL");

    private static OperationKey NewKey() => new($"contract-{Guid.NewGuid():N}");

    [Fact]
    public async Task Create_with_the_same_key_returns_the_same_result()
    {
        var scenario = CreateScenario();
        var provider = scenario.Provider;
        var key = NewKey();

        var first = await provider.Create(key, Brl(CapturableAmount));
        var replay = await provider.Create(key, Brl(CapturableAmount));

        Assert.Equal(ProviderStatus.Captured, first.Status);
        Assert.Equal(first, replay);
        Assert.Equal(1, scenario.CountEffects());
        Assert.NotNull(first.Reference);
    }

    [Fact]
    public async Task Query_by_reference_and_by_key_agree()
    {
        var provider = CreateScenario().Provider;
        var key = NewKey();
        var created = await provider.Create(key, Brl(CapturableAmount));

        Assert.Equal(ProviderStatus.Captured, created.Status);
        Assert.Equal(created, await provider.Query(created.Reference!.Value));
        Assert.Equal(created, await provider.Query(key));
    }

    [Fact]
    public async Task Different_keys_apply_two_independent_effects()
    {
        var scenario = CreateScenario();
        var provider = scenario.Provider;
        var first = await provider.Create(NewKey(), Brl(CapturableAmount));
        var second = await provider.Create(NewKey(), Brl(CapturableAmount));
        Assert.Equal(ProviderStatus.Captured, first.Status);
        Assert.Equal(ProviderStatus.Captured, second.Status);
        Assert.NotEqual(first.Reference, second.Reference);
        Assert.Equal(2, scenario.CountEffects());
    }

    [Fact]
    public async Task Minor_units_are_exact_even_for_adjacent_amounts()
    {
        var provider = CreateScenario().Provider;
        var key = NewKey();
        var result = await provider.Create(key, Brl(ExactAmount));
        Assert.Equal(ProviderStatus.Captured, result.Status);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.Create(key, Brl(ExactAmount - 1)));
        var capture = result.Reference!.Value;
        Assert.Equal(ProviderStatus.Declined, (await provider.Refund(NewKey(), capture, Brl(ExactAmount + 1))).Status);
        Assert.Equal(ProviderStatus.Captured, (await provider.Refund(NewKey(), capture, Brl(ExactAmount))).Status);
    }

    [Fact]
    public async Task Unconfirmed_transport_failure_never_reports_success()
    {
        try
        {
            Assert.Equal(ProviderStatus.Unknown, (await CreateScenario().CreateWithTransportFailure(NewKey())).Status);
        }
        catch (Exception error) when (error is TimeoutException or HttpRequestException or IOException or OperationCanceledException)
        {
        }
    }

    [Fact]
    public async Task Query_of_an_unseen_key_is_unknown_never_declined()
    {
        var result = await CreateScenario().Provider.Query(NewKey());

        Assert.Equal(ProviderStatus.Unknown, result.Status);
    }

    [Fact]
    public async Task Same_key_with_a_different_amount_is_rejected()
    {
        var provider = CreateScenario().Provider;
        var key = NewKey();
        await provider.Create(key, Brl(CapturableAmount));

        await Assert.ThrowsAsync<ArgumentException>(() => provider.Create(key, Brl(CapturableAmount + 1)));
    }

    [Fact]
    public async Task Refund_above_the_captured_amount_is_never_captured()
    {
        var provider = CreateScenario().Provider;
        var capture = (await provider.Create(NewKey(), Brl(CapturableAmount))).Reference!.Value;

        var result = await provider.Refund(NewKey(), capture, Brl(CapturableAmount + 1));

        Assert.NotEqual(ProviderStatus.Captured, result.Status);
    }

    [Fact]
    public async Task Refund_with_the_same_key_is_idempotent()
    {
        var scenario = CreateScenario();
        var provider = scenario.Provider;
        var capture = (await provider.Create(NewKey(), Brl(CapturableAmount))).Reference!.Value;
        var key = NewKey();

        var first = await provider.Refund(key, capture, Brl(CapturableAmount));

        Assert.Equal(ProviderStatus.Captured, first.Status);
        Assert.Equal(first, await provider.Refund(key, capture, Brl(CapturableAmount)));
        Assert.Equal(first, await provider.Query(key));
        Assert.Equal(2, scenario.CountEffects());
    }

    [Fact]
    public async Task Invalid_inputs_are_rejected_before_any_effect()
    {
        var provider = CreateScenario().Provider;

        await Assert.ThrowsAnyAsync<ArgumentException>(() => provider.Create(default, Brl(CapturableAmount)));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => provider.Query(default(ProviderReference)));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => provider.Query(default(OperationKey)));
    }

    [Fact]
    public async Task Cancelled_token_is_honoured()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var scenario = CreateScenario();
        var provider = scenario.Provider;
        var reference = new ProviderReference("capture");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.Query(NewKey(), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.Query(reference, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.Create(NewKey(), Brl(CapturableAmount), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.Refund(NewKey(), reference, Brl(100), cts.Token));
        Assert.Equal(0, scenario.CountEffects());
    }
}

public sealed class FakePaymentProviderContractTests : IPaymentProviderContract
{
    protected override Scenario CreateScenario()
    {
        var provider = new FakePaymentProvider();
        return new(provider, () => provider.AppliedEffectCount, key => provider.Create(key, Brl(103)));
    }
}
