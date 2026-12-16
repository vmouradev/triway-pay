using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public interface IPaymentOverviewReader
{
    Task<PaymentOverview> ReadAsync(TenantId tenant, CancellationToken ct);
}

public interface IPaymentOverviewStore
{
    Task<IReadOnlyList<PaymentGroup>> GroupAsync(TenantId tenant, CancellationToken ct);
}

public sealed record PaymentGroup(PaymentState State, string Currency, long Count, long CapturedMinor);

public sealed record PaymentOverview(IReadOnlyDictionary<PaymentState, long> Counts,
    IReadOnlyDictionary<string, long> CapturedMinor, DateTimeOffset UpdatedAt);
