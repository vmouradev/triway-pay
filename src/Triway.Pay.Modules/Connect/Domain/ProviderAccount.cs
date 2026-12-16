using System.Collections.Frozen;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Connect.Domain;

public enum ProviderCapability
{
    Pix = 1,
    HostedCheckout,
    Refund,
    StatementRead
}

public sealed class ProviderAccount
{
    public ProviderAccount(TenantId tenantId, Guid id, string provider, string secretRef,
        IEnumerable<ProviderCapability> capabilities)
    {
        if (tenantId.Value == Guid.Empty)
            throw new ArgumentException("TenantId não pode ser vazio.", nameof(tenantId));
        if (id == Guid.Empty)
            throw new ArgumentException("Id não pode ser vazio.", nameof(id));

        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretRef);
        ArgumentNullException.ThrowIfNull(capabilities);

        var capabilitySet = capabilities.ToFrozenSet();
        if (capabilitySet.Any(capability => !Enum.IsDefined(capability)))
            throw new ArgumentOutOfRangeException(nameof(capabilities), "Capacidade desconhecida.");

        TenantId = tenantId;
        Id = id;
        Provider = provider;
        SecretRef = secretRef;
        Capabilities = capabilitySet;
    }

    public TenantId TenantId { get; }
    public Guid Id { get; }
    public string Provider { get; }

    /// <summary>Identificador opaco. Recebe somente a referência, sem material de credencial.</summary>
    public string SecretRef { get; }

    public IReadOnlySet<ProviderCapability> Capabilities { get; }
}
