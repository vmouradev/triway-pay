using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Webhooks.Tests;

public sealed class DeliveryManagementTests
{
    [Theory]
    [InlineData(WebhookDeliveryState.Pending, false)]
    [InlineData(WebhookDeliveryState.Delivered, true)]
    [InlineData(WebhookDeliveryState.Exhausted, true)]
    [InlineData(WebhookDeliveryState.Failed, true)]
    public void Eligibility(WebhookDeliveryState state, bool terminal) =>
        Assert.Equal(terminal, RedeliveryPolicy.IsTerminal(state));

    [Fact]
    public void RedeliveryLimitIsTen() => Assert.Equal(10, RedeliveryPolicy.MaxRedeliveries);

    [Theory]
    [InlineData("1")]
    [InlineData("pending")]
    [InlineData(" Pending")]
    [InlineData("Pending,Delivered")]
    public async Task StateMustBeAnExactName(string state)
    {
        var result = await new DeliveryManagement(new Fake()).ListAsync(
            Guid.NewGuid(), Guid.NewGuid(), state, null, null, default);
        Assert.Equal(ListDeliveriesOutcome.InvalidRequest, result.Outcome);
    }

    [Fact]
    public async Task PagesAreBoundedAndCursorIsExclusiveAndScoped()
    {
        var tenant = Guid.NewGuid();
        var endpoint = Guid.NewGuid();
        var store = new Fake();
        var service = new DeliveryManagement(store);
        var first = await service.ListAsync(tenant, endpoint, "Pending", null, null, default);
        Assert.Equal(ListDeliveriesOutcome.Listed, first.Outcome);
        Assert.Equal(50, first.Page!.Items.Count);
        Assert.NotNull(first.Page.NextCursor);
        var cursor = first.Page.NextCursor;
        var next = await service.ListAsync(tenant, endpoint, "Pending", cursor, 100, default);
        Assert.Equal(first.Page.Items.Last().Id, store.After!.Id);
        Assert.Null(next.Page!.NextCursor);
        Assert.Equal(ListDeliveriesOutcome.InvalidRequest, (await service.ListAsync(tenant, endpoint, null, cursor, 1, default)).Outcome);
        Assert.Equal(ListDeliveriesOutcome.InvalidRequest, (await service.ListAsync(tenant, Guid.NewGuid(), "Pending", cursor, 1, default)).Outcome);
        Assert.Equal(ListDeliveriesOutcome.InvalidRequest, (await service.ListAsync(Guid.NewGuid(), endpoint, "Pending", cursor, 1, default)).Outcome);
        Assert.Equal(ListDeliveriesOutcome.InvalidRequest, (await service.ListAsync(tenant, endpoint, "Pending", cursor + "=", 1, default)).Outcome);
        store.Rows = null;
        Assert.Equal(ListDeliveriesOutcome.NotFound, (await service.ListAsync(tenant, endpoint, null, null, null, default)).Outcome);
    }

    [Theory]
    [InlineData(RedeliveryOutcome.Conflict)]
    [InlineData(RedeliveryOutcome.NotFound)]
    [InlineData(RedeliveryOutcome.Accepted)]
    public async Task RedeliveryPreservesStoreDecisionAndScope(RedeliveryOutcome outcome)
    {
        var store = new Fake();
        var tenant = Guid.NewGuid();
        var endpoint = Guid.NewGuid();
        var delivery = store.Rows![0];
        store.Result = outcome switch
        {
            RedeliveryOutcome.Accepted => RedeliveryResult.Accepted(delivery),
            RedeliveryOutcome.Conflict => RedeliveryResult.Conflict,
            _ => RedeliveryResult.NotFound
        };
        Assert.Equal(outcome, store.Result.Outcome);
        var actual = await new DeliveryManagement(store).RedeliverAsync(tenant, endpoint, delivery.Id, default);
        Assert.Equal((tenant, endpoint, delivery.Id), store.Scope);
        Assert.Equal(store.Result, actual);
    }

    private sealed class Fake : IDeliveryManagementStore
    {
        public IReadOnlyList<DeliverySummary>? Rows = Enumerable.Range(0, 51).Select(i =>
            new DeliverySummary(Guid.NewGuid(), $"evt{i}", "Pending", 0, DateTimeOffset.UnixEpoch,
                null, 0, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)).ToArray();
        public DeliveryPosition? After;
        public RedeliveryResult Result = RedeliveryResult.NotFound;
        public (Guid, Guid, Guid) Scope;

        public Task<IReadOnlyList<DeliverySummary>?> ListAsync(Guid tenant, Guid endpoint,
            WebhookDeliveryState? state, DeliveryPosition? after, int take, CancellationToken ct)
        {
            After = after;
            return Task.FromResult(Rows);
        }

        public Task<RedeliveryResult> RedeliverAsync(Guid tenant, Guid endpoint, Guid delivery, CancellationToken ct)
        {
            Scope = (tenant, endpoint, delivery);
            return Task.FromResult(Result);
        }
    }
}
