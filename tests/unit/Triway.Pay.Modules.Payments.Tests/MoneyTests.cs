using Triway.Pay.SharedKernel;
using Xunit;

namespace Triway.Pay.Modules.Payments.Tests;

public class MoneyTests
{
    [Fact]
    public void Creates_from_minor_units_with_explicit_currency()
    {
        var m = Money.Create(10_000, "BRL");
        Assert.Equal(10_000, m.AmountMinor);
        Assert.Equal("BRL", m.Currency);
    }

    [Fact]
    public void Rejects_negative_amount() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Money.Create(-1, "BRL"));

    [Theory]
    [InlineData("")]
    [InlineData("br")]
    [InlineData("BRLL")]
    [InlineData("B1L")]
    [InlineData(null)]
    public void Rejects_invalid_currency_code(string? code) =>
        Assert.ThrowsAny<ArgumentException>(() => Money.Create(1, code!));

    [Fact]
    public void Rejects_unsupported_currency_for_now() =>
        Assert.Throws<ArgumentException>(() => Money.Create(1, "USD"));

    [Fact]
    public void Add_sums_same_currency() =>
        Assert.Equal(Money.Create(350, "BRL"), Money.Create(100, "BRL").Add(Money.Create(250, "BRL")));

    [Fact]
    public void Add_overflow_throws_instead_of_wrapping() =>
        Assert.Throws<OverflowException>(() => Money.Create(long.MaxValue, "BRL").Add(Money.Create(1, "BRL")));

    [Fact]
    public void Subtract_below_zero_throws() =>
        Assert.Throws<InvalidOperationException>(() => Money.Create(100, "BRL").Subtract(Money.Create(101, "BRL")));

    [Fact]
    public void Subtract_to_zero_is_allowed() =>
        Assert.Equal(Money.Create(0, "BRL"), Money.Create(100, "BRL").Subtract(Money.Create(100, "BRL")));

    [Fact]
    public void Compare_is_by_amount() =>
        Assert.True(Money.Create(1, "BRL") < Money.Create(2, "BRL"));

    [Fact]
    public void Equality_is_by_value() =>
        Assert.Equal(Money.Create(5, "BRL"), Money.Create(5, "BRL"));
}
