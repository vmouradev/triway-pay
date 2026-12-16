namespace Triway.Pay.Modules.Connect.Contracts;

public enum ProviderStatus
{
    Captured = 1,
    Authorized,
    Pending,
    Declined,
    // Unknown NUNCA autoriza novo envio nem fallback automático. Consulte o PSP antes.
    Unknown,
    Expired,
    Cancelled
}

public sealed record ProviderResult
{
    public ProviderResult(ProviderStatus status, ProviderReference? reference)
    {
        if (!Enum.IsDefined(status))
            throw new ArgumentOutOfRangeException(nameof(status));
        if (reference is { Value: null })
            throw new ArgumentException("Referência inválida.", nameof(reference));
        if (reference is null && status is not (ProviderStatus.Unknown or ProviderStatus.Declined))
            throw new ArgumentException("Estado exige uma referência do PSP.", nameof(reference));

        Status = status;
        Reference = reference;
    }

    public ProviderStatus Status { get; }
    public ProviderReference? Reference { get; }
}
