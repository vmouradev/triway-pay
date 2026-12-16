using Triway.Pay.App;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class PaymentToneTests
{
    private static readonly string[] Variants = ["default", "secondary", "outline", "success", "warning", "destructive", "info"];

    [Fact]
    public void EveryPaymentStateHasAKnownBadgeVariant()
    {
        foreach (var state in Enum.GetValues<PaymentState>())
            Assert.Contains(PaymentViews.Tone(state), Variants);
    }

    [Theory]
    [InlineData(PaymentState.Captured, "success")]
    [InlineData(PaymentState.Declined, "destructive")]
    [InlineData(PaymentState.Unknown, "warning")]
    [InlineData(PaymentState.Pending, "info")]
    public void OutcomesThatNeedAttentionDoNotShareAToneWithNeutralStates(PaymentState state, string expected) =>
        Assert.Equal(expected, PaymentViews.Tone(state));
}
