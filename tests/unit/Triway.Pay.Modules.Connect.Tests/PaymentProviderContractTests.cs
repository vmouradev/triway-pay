using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Fake;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Connect.Tests;

/// <summary>
/// Contrato comportamental que todo adaptador de PSP deve cumprir (spec 011, testes de contrato).
/// Um adaptador real herda esta classe, informa uma instância isolada e um valor que o sandbox captura.
/// </summary>
public abstract class PaymentProviderContractTests
{
    protected abstract IPaymentProvider CreateProvider();

    /// <summary>Valor em BRL que o PSP (ou seu sandbox) captura sem pendência.</summary>
    protected abstract long CapturableAmount { get; }

    protected Money Brl(long amount) => Money.Create(amount, "BRL");

    private static OperationKey NewKey() => new($"contract-{Guid.NewGuid():N}");

    [Fact]
    public async Task Create_with_the_same_key_returns_the_same_result()
    {
        var provider = CreateProvider();
        var key = NewKey();

        var first = await provider.Create(key, Brl(CapturableAmount));
        var replay = await provider.Create(key, Brl(CapturableAmount));

        Assert.Equal(first, replay);
        Assert.NotNull(first.Reference);
    }

    [Fact]
    public async Task Query_by_reference_and_by_key_agree()
    {
        var provider = CreateProvider();
        var key = NewKey();
        var created = await provider.Create(key, Brl(CapturableAmount));

        Assert.Equal(await provider.Query(created.Reference!.Value), await provider.Query(key));
    }

    [Fact]
    public async Task Query_of_an_unseen_key_is_unknown_never_declined()
    {
        var result = await CreateProvider().Query(NewKey());

        Assert.Equal(ProviderStatus.Unknown, result.Status);
    }

    [Fact]
    public async Task Same_key_with_a_different_amount_is_rejected()
    {
        var provider = CreateProvider();
        var key = NewKey();
        await provider.Create(key, Brl(CapturableAmount));

        await Assert.ThrowsAsync<ArgumentException>(() => provider.Create(key, Brl(CapturableAmount + 1)));
    }

    [Fact]
    public async Task Refund_above_the_captured_amount_is_never_captured()
    {
        var provider = CreateProvider();
        var capture = (await provider.Create(NewKey(), Brl(CapturableAmount))).Reference!.Value;

        var result = await provider.Refund(NewKey(), capture, Brl(CapturableAmount + 1));

        Assert.NotEqual(ProviderStatus.Captured, result.Status);
    }

    [Fact]
    public async Task Refund_with_the_same_key_is_idempotent()
    {
        var provider = CreateProvider();
        var capture = (await provider.Create(NewKey(), Brl(CapturableAmount))).Reference!.Value;
        var key = NewKey();

        var first = await provider.Refund(key, capture, Brl(1));

        Assert.Equal(first, await provider.Refund(key, capture, Brl(1)));
    }

    [Fact]
    public async Task Invalid_inputs_are_rejected_before_any_effect()
    {
        var provider = CreateProvider();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => provider.Create(default, Brl(CapturableAmount)));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => provider.Query(default(ProviderReference)));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => provider.Query(default(OperationKey)));
    }

    [Fact]
    public async Task Cancelled_token_is_honoured()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CreateProvider().Query(NewKey(), cts.Token));
    }
}

public sealed class FakePaymentProviderContractTests : PaymentProviderContractTests
{
    protected override IPaymentProvider CreateProvider() => new FakePaymentProvider();

    protected override long CapturableAmount => 1000;
}
