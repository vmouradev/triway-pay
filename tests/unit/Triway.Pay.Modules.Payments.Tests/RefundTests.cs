using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Tests;

public sealed class RefundTests
{
    public static IEnumerable<object[]> Transitions()
    {
        foreach (var from in Enum.GetValues<RefundState>())
        foreach (var to in Enum.GetValues<RefundState>())
        {
            var allowed = from switch
            {
                RefundState.Requested => to == RefundState.Processing,
                RefundState.Processing => to is RefundState.Pending or RefundState.Unknown
                    or RefundState.Confirmed or RefundState.Failed,
                RefundState.Pending => to is RefundState.Unknown or RefundState.Confirmed or RefundState.Failed,
                RefundState.Unknown => to is RefundState.Pending or RefundState.Confirmed or RefundState.Failed,
                _ => false
            };
            yield return [from, to, allowed];
        }
    }

    [Theory]
    [MemberData(nameof(Transitions))]
    public void TransitionsAreExplicitAndInvalidTransitionsDoNotMutate(
        RefundState from, RefundState to, bool isAllowed)
    {
        var refund = Refund.Rehydrate(Guid.NewGuid(), new(Guid.NewGuid()), Guid.NewGuid(),
            Money.Create(100, "BRL"), from, 10, TimeProvider.System);
        var eventId = Guid.NewGuid();

        Assert.Equal(isAllowed, refund.TryTransition(to, "psp.query", "test", eventId));
        Assert.Equal(isAllowed ? to : from, refund.State);
        Assert.Equal(isAllowed ? 11L : 10L, refund.Version);

        if (!isAllowed)
        {
            Assert.Empty(refund.History);
            return;
        }

        var transition = Assert.Single(refund.History);
        Assert.Equal(from, transition.From);
        Assert.Equal(to, transition.To);
        Assert.Equal("psp.query", transition.Source);
        Assert.Equal("test", transition.Reason);
        Assert.Equal(eventId, transition.EventId);
        Assert.Equal(11L, transition.Version);
        Assert.Equal(TimeSpan.Zero, transition.OccurredAtUtc.Offset);
    }

    [Theory]
    [InlineData(PaymentState.Created, false)]
    [InlineData(PaymentState.Pending, false)]
    [InlineData(PaymentState.Captured, true)]
    [InlineData(PaymentState.PartiallyRefunded, true)]
    [InlineData(PaymentState.Refunded, false)]
    public void ReservationChecksStateAndRemainingBalance(PaymentState state, bool isEligible)
    {
        var captured = Money.Create(long.MaxValue, "BRL");
        var reserved = Money.Create(long.MaxValue - 1, "BRL");
        Assert.Equal(isEligible, Refund.CanReserve(state, captured, reserved, Money.Create(1, "BRL")));
        Assert.False(Refund.CanReserve(state, captured, reserved, Money.Create(2, "BRL")));
        Assert.False(Refund.CanReserve(state, captured, reserved, Money.Create(0, "BRL")));
        Assert.False(Refund.CanReserve(state, captured, reserved, default));
    }

    [Theory]
    [InlineData(RefundState.Requested, true)]
    [InlineData(RefundState.Processing, true)]
    [InlineData(RefundState.Pending, true)]
    [InlineData(RefundState.Unknown, true)]
    [InlineData(RefundState.Confirmed, true)]
    [InlineData(RefundState.Failed, false)]
    public void OnlyFailedReleasesReservation(RefundState state, bool isReserved) =>
        Assert.Equal(isReserved, Refund.IsReserved(state));
}
