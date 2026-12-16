using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Tests;

public sealed class RefundDispatchCycleTests
{
    private readonly TenantId[] tenants = [new(Guid.NewGuid()), new(Guid.NewGuid()), new(Guid.NewGuid())];

    private sealed class Directory(TenantId[] tenants) : ITenantDirectory
    {
        public Task<IReadOnlyList<TenantId>> ListActiveTenantIdsAsync(TenantId? after, int limit, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var start = after is null ? 0 : Array.IndexOf(tenants, after.Value) + 1;
            return Task.FromResult<IReadOnlyList<TenantId>>(tenants.Skip(start).Take(limit).ToArray());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VisitsAllPagesEvenWhenOneTenantFails(bool fail)
    {
        var calls = new List<(TenantId, int)>();
        var cycle = new RefundDispatchCycle(new Directory(tenants), (tenant, size, _) =>
        {
            calls.Add((tenant, size));
            if (fail && tenant == tenants[1])
                throw new InvalidOperationException();
            return Task.CompletedTask;
        }, NullOperationalLog.Instance, pageSize: 2);

        await cycle.RunAsync(17, default);
        Assert.Equal(tenants.Select(t => (t, 17)), calls);
    }

    [Fact]
    public async Task CancellationStopsBeforeNextTenant()
    {
        using var source = new CancellationTokenSource();
        var calls = 0;
        var cycle = new RefundDispatchCycle(new Directory(tenants), (_, _, ct) =>
        {
            calls++;
            source.Cancel();
            return Task.FromCanceled(ct);
        }, NullOperationalLog.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cycle.RunAsync(20, source.Token));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SkipsOverlappingRunAndReleasesGateAfterCompletion()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var cycle = new RefundDispatchCycle(new Directory(tenants), (_, _, _) =>
        {
            calls++;
            return gate.Task;
        }, NullOperationalLog.Instance);

        var first = cycle.RunAsync(20, default);
        await cycle.RunAsync(20, default).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, calls);
        gate.SetResult();
        await first;
        await cycle.RunAsync(20, default);
        Assert.Equal(6, calls);
    }
}
