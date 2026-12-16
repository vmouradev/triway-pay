using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Connect.Contracts;

/// <summary>Adapter associado a uma única conta PSP. Chaves e referências têm escopo de conta.</summary>
/// <remarks>A implementação deve honrar o token de cancelamento. O chamador impõe o timeout pelo token.</remarks>
public interface IPaymentProvider
{
    // O chamador fornece uma chave estável para cada operação lógica e a conserva nas repetições.
    Task<ProviderResult> Create(OperationKey operationKey, Money amount, CancellationToken ct = default);

    Task<ProviderResult> Query(ProviderReference reference, CancellationToken ct = default);

    // Ausência de confirmação retorna Unknown. Declined por chave exige confirmação definitiva do PSP.
    Task<ProviderResult> Query(OperationKey operationKey, CancellationToken ct = default);

    // Captured em um estorno confirma que o próprio estorno foi aplicado.
    Task<ProviderResult> Refund(OperationKey operationKey, ProviderReference captureReference, Money amount,
        CancellationToken ct = default);
}
