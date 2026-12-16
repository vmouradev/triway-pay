using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;
using Xunit;

namespace Triway.Pay.Modules.Payments.Tests;

// Achados da revisão de B03 (agy): entradas inválidas devem falhar fechado.
public class DomainHardeningTests
{
    private static readonly Guid Tenant = Guid.Parse("9c977a9b-a653-4ff6-b13b-bc7869932184");
    private static PaymentOrder NewOrder() => new(new TenantId(Tenant), Money.Create(500, "BRL"),
        new PaymentPolicy(Money.Create(10_000, "BRL")), TimeProvider.System);

    [Fact]
    public void Default_money_has_no_currency_and_cannot_be_combined()
    {
        var valid = Money.Create(1, "BRL");
        Assert.Throws<InvalidOperationException>(() => default(Money).Add(default));
        Assert.Throws<InvalidOperationException>(() => valid.Add(default));
        Assert.Throws<InvalidOperationException>(() => valid.Subtract(default));
        Assert.Throws<InvalidOperationException>(() => valid.CompareTo(default));
    }

    [Fact]
    public void Rejects_lowercase_currency() =>
        Assert.Throws<ArgumentException>(() => Money.Create(1, "brl"));

    [Fact]
    public void Rejects_empty_tenant() =>
        Assert.Throws<ArgumentException>(() => new PaymentOrder(default, Money.Create(500, "BRL"),
            new PaymentPolicy(Money.Create(10_000, "BRL")), TimeProvider.System));

    [Fact]
    public void Rejects_default_money_amount() =>
        Assert.Throws<ArgumentException>(() => new PaymentOrder(new TenantId(Tenant), default,
            new PaymentPolicy(Money.Create(10_000, "BRL")), TimeProvider.System));

    [Theory]
    [InlineData(0)]
    public void Policy_rejects_zero_limit(long max) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new PaymentPolicy(Money.Create(max, "BRL")));

    [Fact]
    public void Policy_rejects_default_limit() =>
        Assert.Throws<ArgumentException>(() => new PaymentPolicy(default));

    [Theory]
    [InlineData(null, "ok")]
    [InlineData("  ", "ok")]
    [InlineData("psp", null)]
    [InlineData("psp", "")]
    public void Transition_requires_source_and_reason_and_does_not_mutate_on_error(string? source, string? reason)
    {
        var order = NewOrder();
        Assert.ThrowsAny<ArgumentException>(() =>
            order.TryTransition(PaymentState.Processing, source!, reason!, Guid.NewGuid()));
        Assert.Equal(PaymentState.Created, order.State);
        Assert.Equal(0, order.Version);
        Assert.Empty(order.History);
    }

    [Fact]
    public void Transition_requires_event_id()
    {
        var order = NewOrder();
        Assert.Throws<ArgumentException>(() =>
            order.TryTransition(PaymentState.Processing, "api", "start", Guid.Empty));
        Assert.Equal(PaymentState.Created, order.State);
    }

    [Fact]
    public void Undefined_state_is_rejected_from_a_terminal_state()
    {
        var order = NewOrder();
        order.TryTransition(PaymentState.Processing, "api", "start", Guid.NewGuid());
        order.TryTransition(PaymentState.Declined, "psp", "declined", Guid.NewGuid());
        Assert.False(order.TryTransition((PaymentState)999, "psp", "x", Guid.NewGuid()));
        Assert.Equal(PaymentState.Declined, order.State);
    }
}
