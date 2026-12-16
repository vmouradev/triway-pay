using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Connect;

public enum ProviderResolutionStatus
{
    NotFound,
    CapabilityDenied,
    Resolved
}

public sealed record ProviderResolution
{
    internal ProviderResolution(ProviderResolutionStatus status, IPaymentProvider? adapter = null)
    {
        Status = status;
        Adapter = adapter;
    }

    public ProviderResolutionStatus Status { get; }
    public IPaymentProvider? Adapter { get; }
}

public sealed class ProviderRegistry : IPaymentAccountResolver
{
    private readonly Dictionary<(TenantId, Guid), (ProviderAccount Account, IPaymentProvider Adapter)> accounts = [];

    public ProviderRegistry(IEnumerable<(ProviderAccount Account, IPaymentProvider Adapter)> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        var adapters = new HashSet<IPaymentProvider>(ReferenceEqualityComparer.Instance);
        foreach (var (account, adapter) in registrations)
        {
            ArgumentNullException.ThrowIfNull(account);
            ArgumentNullException.ThrowIfNull(adapter);
            if (!accounts.TryAdd((account.TenantId, account.Id), (account, adapter)))
                throw new ArgumentException("Conta PSP já registrada para o tenant.", nameof(registrations));
            if (!adapters.Add(adapter))
                throw new ArgumentException("Cada conta PSP exige sua própria instância de adapter.", nameof(registrations));
        }
    }

    public ProviderResolution Resolve(TenantId tenantId, Guid providerAccountId, ProviderCapability capability)
    {
        if (!accounts.TryGetValue((tenantId, providerAccountId), out var registration))
            return new ProviderResolution(ProviderResolutionStatus.NotFound);
        if (!registration.Account.Capabilities.Contains(capability))
            return new ProviderResolution(ProviderResolutionStatus.CapabilityDenied);

        return new ProviderResolution(ProviderResolutionStatus.Resolved, registration.Adapter);
    }

    public ResolvedPaymentAccount? Resolve(TenantId tenantId, ProviderCapability capability)
    {
        var eligible = accounts.Values
            .Where(registration => registration.Account.TenantId == tenantId &&
                registration.Account.Capabilities.Contains(capability))
            .Take(2)
            .ToArray();

        return eligible.Length == 1 ? new(eligible[0].Account.Id, eligible[0].Adapter) : null;
    }

    public IReadOnlyList<Guid> AccountIds(TenantId tenantId, string provider) => accounts.Values
        .Where(registration => registration.Account.TenantId == tenantId &&
            string.Equals(registration.Account.Provider, provider, StringComparison.Ordinal))
        .Select(registration => registration.Account.Id).ToArray();

    public IPaymentProvider? ResolveExisting(TenantId tenantId, Guid accountId, ProviderCapability capability) =>
        Resolve(tenantId, accountId, capability).Adapter;
}
