using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Application;

/// <summary>Cria um pagamento idempotente para um tenant autenticado e autorizado pelo chamador.</summary>
public interface IPaymentCreator
{
    Task<CreatePaymentResult> CreateAsync(TenantId tenantId, string operation, string idempotencyKey,
        CreatePaymentRequest request, CancellationToken cancellationToken = default);
}
