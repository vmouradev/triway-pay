using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public sealed class PaymentOverviewReader(IPaymentOverviewStore store, TimeProvider clock) : IPaymentOverviewReader
{
    public async Task<PaymentOverview> ReadAsync(TenantId tenant, CancellationToken ct)
    {
        var updatedAt = clock.GetUtcNow();
        var groups = await store.GroupAsync(tenant, ct);
        var counts = Enum.GetValues<PaymentState>().ToDictionary(state => state, _ => 0L);
        var captured = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            counts[group.State] = checked(counts[group.State] + group.Count);
            if (group.State == PaymentState.Captured)
                captured.Add(group.Currency, group.CapturedMinor);
        }
        return new(counts, captured, updatedAt);
    }
}
