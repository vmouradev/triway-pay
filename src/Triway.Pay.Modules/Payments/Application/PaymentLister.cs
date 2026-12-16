using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public sealed class PaymentLister(IPaymentListStore store) : IPaymentLister
{
    private const int DefaultPageSize = 25;
    private const int MaximumPageSize = 100;
    private readonly PaymentCursor _cursor = new();
    private static readonly Dictionary<string, PaymentState> States =
        Enum.GetValues<PaymentState>().ToDictionary(state => state.ToString(), StringComparer.OrdinalIgnoreCase);

    public async Task<PaymentListResult> ListAsync(TenantId tenant, string? state, string? cursor, int? limit,
        CancellationToken ct)
    {
        var size = limit ?? DefaultPageSize;
        if (size is < 1 or > MaximumPageSize)
            return PaymentListResult.InvalidRequest;

        PaymentState? filter = null;
        if (state != null)
        {
            if (!States.TryGetValue(state, out var parsed))
                return PaymentListResult.InvalidRequest;
            filter = parsed;
        }

        var after = cursor == null ? null : _cursor.Decode(tenant, filter, cursor);
        if (cursor != null && after == null)
            return PaymentListResult.InvalidRequest;

        var rows = await store.ListAsync(tenant, filter, after, size + 1, ct);
        var next = rows.Count > size ? _cursor.Encode(tenant, filter, rows[size - 1]) : null;
        return PaymentListResult.Listed(new(rows.Take(size).ToArray(), next));
    }
}
