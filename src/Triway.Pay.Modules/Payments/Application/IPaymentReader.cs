using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Application;

/// <summary>Consulta um pagamento no tenant autenticado e autorizado pelo chamador.</summary>
public interface IPaymentReader
{
    Task<PaymentOrder?> FindAsync(TenantId tenantId, Guid paymentId, CancellationToken cancellationToken = default);
    Task<PaymentDetail?> FindDetailAsync(TenantId tenantId, Guid paymentId, CancellationToken ct);
}

public sealed record PaymentDetail(Guid Id, PaymentState State, long AmountMinor, string Currency,
    DateTimeOffset CreatedAt, DateTimeOffset? ChangedAt, string? MerchantReference);
