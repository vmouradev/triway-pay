using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;
using Xunit;

namespace Triway.Pay.Modules.Payments.Tests;

public class PaymentOrderTests
{
    private static readonly Guid EventId = Guid.Parse("22ea4422-86c4-446f-8192-df01091c01bc");

    [Theory]
    [InlineData(1)]
    [InlineData(10_000)]
    public void Creates_order_with_positive_amount_at_or_below_policy_limit(long amountMinor)
    {
        var tenantId = new TenantId(Guid.Parse("9c977a9b-a653-4ff6-b13b-bc7869932184"));
        var amount = Money.Create(amountMinor, "BRL");

        var order = new PaymentOrder(tenantId, amount, new PaymentPolicy(Money.Create(10_000, "BRL")), new TestClock());

        Assert.Equal(tenantId, order.TenantId);
        Assert.Equal(amount, order.Amount);
        Assert.Equal(PaymentState.Created, order.State);
        Assert.Equal(0, order.Version);
        Assert.Empty(order.History);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10_001)]
    public void Rejects_amount_outside_policy_range(long amountMinor)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PaymentOrder(new TenantId(Guid.Parse("9c977a9b-a653-4ff6-b13b-bc7869932184")), Money.Create(amountMinor, "BRL"),
                new PaymentPolicy(Money.Create(10_000, "BRL")), new TestClock()));
    }

    [Fact]
    public void Enforces_the_complete_transition_matrix()
    {
        var cases = new (PaymentState Source, PaymentState[] Path, PaymentState[] Allowed)[]
        {
            (PaymentState.Created, [], [PaymentState.Processing]),
            (PaymentState.Processing, [PaymentState.Processing],
                [PaymentState.Pending, PaymentState.Authorized, PaymentState.Captured, PaymentState.Declined, PaymentState.Unknown,
                    PaymentState.Expired, PaymentState.Cancelled]),
            (PaymentState.Pending, [PaymentState.Processing, PaymentState.Pending],
                [PaymentState.Captured, PaymentState.Declined, PaymentState.Unknown, PaymentState.Expired]),
            (PaymentState.Authorized, [PaymentState.Processing, PaymentState.Authorized],
                [PaymentState.Captured, PaymentState.Cancelled]),
            (PaymentState.Captured, [PaymentState.Processing, PaymentState.Captured],
                [PaymentState.PartiallyRefunded, PaymentState.Refunded]),
            (PaymentState.Declined, [PaymentState.Processing, PaymentState.Declined], []),
            (PaymentState.Unknown, [PaymentState.Processing, PaymentState.Unknown],
                [PaymentState.Captured, PaymentState.Declined, PaymentState.Pending, PaymentState.Expired, PaymentState.Cancelled]),
            (PaymentState.Expired, [PaymentState.Processing, PaymentState.Pending, PaymentState.Expired], []),
            (PaymentState.Cancelled, [PaymentState.Processing, PaymentState.Authorized, PaymentState.Cancelled], []),
            (PaymentState.PartiallyRefunded, [PaymentState.Processing, PaymentState.Captured, PaymentState.PartiallyRefunded],
                [PaymentState.Refunded]),
            (PaymentState.Refunded, [PaymentState.Processing, PaymentState.Captured, PaymentState.Refunded], [])
        };
        var states = Enum.GetValues<PaymentState>();
        Assert.Equal(states, cases.Select(testCase => testCase.Source));

        foreach (var (source, path, allowed) in cases)
        {
            foreach (var target in states)
            {
                var order = CreateOrder();
                foreach (var step in path)
                    Assert.True(order.TryTransition(step, "test", "setup", Guid.NewGuid()));

                Assert.Equal(source, order.State);
                var version = order.Version;
                var history = order.History.ToArray();
                var expected = allowed.Contains(target);

                var accepted = order.TryTransition(target, "test", "transition", EventId);

                Assert.True(expected == accepted, $"{source} -> {target}: expected {expected}, got {accepted}");
                Assert.Equal(expected ? target : source, order.State);
                Assert.Equal(expected ? version + 1 : version, order.Version);
                if (expected)
                    Assert.Equal(history.Length + 1, order.History.Count);
                else
                    Assert.Equal(history, order.History.ToArray());
            }
        }
    }

    [Fact]
    public void Late_message_cannot_regress_a_captured_payment()
    {
        var order = CreateOrder();
        Assert.True(order.TryTransition(PaymentState.Processing, "checkout", "started", Guid.NewGuid()));
        Assert.True(order.TryTransition(PaymentState.Captured, "psp", "confirmed", Guid.NewGuid()));
        var history = order.History.ToArray();

        Assert.False(order.TryTransition(PaymentState.Pending, "psp", "late notification", EventId));

        Assert.Equal(PaymentState.Captured, order.State);
        Assert.Equal(2, order.Version);
        Assert.Equal(history, order.History.ToArray());
    }

    [Fact]
    public void Rejects_undefined_state_without_mutating_the_order()
    {
        var order = CreateOrder();

        Assert.False(order.TryTransition((PaymentState)int.MaxValue, "psp", "unmapped state", EventId));

        Assert.Equal(PaymentState.Created, order.State);
        Assert.Equal(0, order.Version);
        Assert.Empty(order.History);
    }

    [Fact]
    public void Records_each_accepted_transition_with_audit_data_and_utc_time()
    {
        var clock = new TestClock();
        var order = CreateOrder(clock);
        var started = clock.Now.ToUniversalTime();
        var captureEventId = Guid.Parse("28371a9e-4c73-4cdc-b143-ee302df5ac46");

        Assert.True(order.TryTransition(PaymentState.Processing, "checkout", "started", EventId));
        clock.Now = clock.Now.AddMinutes(1);
        Assert.True(order.TryTransition(PaymentState.Captured, "psp", "confirmed", captureEventId));

        Assert.Collection(order.History,
            entry =>
            {
                Assert.Equal(PaymentState.Created, entry.From);
                Assert.Equal(PaymentState.Processing, entry.To);
                Assert.Equal("checkout", entry.Source);
                Assert.Equal("started", entry.Reason);
                Assert.Equal(started, entry.OccurredAtUtc);
                Assert.Equal(TimeSpan.Zero, entry.OccurredAtUtc.Offset);
                Assert.Equal(EventId, entry.EventId);
                Assert.Equal(1, entry.Version);
            },
            entry =>
            {
                Assert.Equal(PaymentState.Processing, entry.From);
                Assert.Equal(PaymentState.Captured, entry.To);
                Assert.Equal("psp", entry.Source);
                Assert.Equal("confirmed", entry.Reason);
                Assert.Equal(started.AddMinutes(1), entry.OccurredAtUtc);
                Assert.Equal(TimeSpan.Zero, entry.OccurredAtUtc.Offset);
                Assert.Equal(captureEventId, entry.EventId);
                Assert.Equal(2, entry.Version);
            });
    }

    [Fact]
    public void History_cannot_be_modified_by_a_caller()
    {
        var order = CreateOrder();
        Assert.True(order.TryTransition(PaymentState.Processing, "checkout", "started", EventId));
        var history = order.History;
        var entry = Assert.Single(history);

        if (history is IList<PaymentTransition> list)
        {
            Assert.Throws<NotSupportedException>(list.Clear);
            Assert.Throws<NotSupportedException>(() => { list[0] = entry; });
        }

        Assert.Equal(entry, Assert.Single(order.History));
    }

    private static PaymentOrder CreateOrder(TimeProvider? clock = null) =>
        new(new TenantId(Guid.NewGuid()), Money.Create(500, "BRL"),
            new PaymentPolicy(Money.Create(10_000, "BRL")), clock ?? new TestClock());

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 13, 10, 0, 0, TimeSpan.FromHours(-3));

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
