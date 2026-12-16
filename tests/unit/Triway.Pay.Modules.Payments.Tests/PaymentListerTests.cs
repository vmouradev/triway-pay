using System.Buffers.Text;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Tests;

public sealed class PaymentListerTests
{
    private readonly TenantId _tenant = new(Guid.NewGuid());
    private readonly Store _store = new();

    [Theory]
    [InlineData("6", null)]
    [InlineData("Created,Pending", null)]
    [InlineData("unknown ", null)]
    [InlineData("missing", null)]
    [InlineData("", null)]
    [InlineData(null, 0)]
    [InlineData(null, -1)]
    [InlineData(null, 101)]
    public async Task InvalidRequestsDoNotReachStore(string? state, int? limit)
    {
        var result = await new PaymentLister(_store).ListAsync(_tenant, state, null, limit, default);
        Assert.Equal(PaymentListResult.InvalidRequest, result);
        Assert.Equal(0, _store.Take);
    }

    [Theory]
    [InlineData(null, 25)]
    [InlineData(100, 100)]
    public async Task ReadsOneExtraAndAuthenticatesPositionTenantAndFilter(int? limit, int expected)
    {
        var service = new PaymentLister(_store);
        var result = await service.ListAsync(_tenant, "Unknown", null, limit, default);
        Assert.Equal(PaymentListOutcome.Listed, result.Outcome);
        Assert.Equal(expected + 1, _store.Take);
        Assert.Equal(expected, result.Page!.Items.Count);
        Assert.Equal(PaymentState.Unknown, _store.State);
        var cursor = result.Page.NextCursor!;
        var bytes = Base64Url.DecodeFromChars(cursor);
        bytes[bytes.Length / 3] ^= 1;
        Assert.Equal(PaymentListResult.InvalidRequest,
            await service.ListAsync(_tenant, "Unknown", Base64Url.EncodeToString(bytes), limit, default));
        Assert.Equal(PaymentListResult.InvalidRequest,
            await service.ListAsync(new TenantId(Guid.NewGuid()), "Unknown", cursor, limit, default));
        Assert.Equal(PaymentListResult.InvalidRequest,
            await service.ListAsync(_tenant, null, cursor, limit, default));
        var next = await service.ListAsync(_tenant, "unknown", cursor, 1, default);
        var last = result.Page.Items[^1];
        Assert.Equal(new PaymentPosition(last.CreatedAt, last.Id), _store.After);
        Assert.Null(next.Page!.NextCursor);
    }

    private sealed class Store : IPaymentListStore
    {
        public int Take { get; private set; }
        public PaymentState? State { get; private set; }
        public PaymentPosition? After { get; private set; }

        public Task<IReadOnlyList<PaymentSummary>> ListAsync(TenantId tenant, PaymentState? state,
            PaymentPosition? after, int take, CancellationToken ct)
        {
            (Take, State, After) = (take, state, after);
            return Task.FromResult<IReadOnlyList<PaymentSummary>>(after != null ? [] :
                Enumerable.Range(0, take).Select(n => new PaymentSummary(Guid.NewGuid(), PaymentState.Unknown,
                    100, "BRL", DateTimeOffset.UnixEpoch.AddSeconds(-n))).ToArray());
        }
    }
}
