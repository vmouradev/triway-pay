using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Connect.Contracts;

public sealed record ResolvedPaymentAccount(Guid AccountId, IPaymentProvider Provider);

public interface IPaymentAccountResolver
{
    ResolvedPaymentAccount? Resolve(TenantId tenantId, ProviderCapability capability);
    IPaymentProvider? ResolveExisting(TenantId tenantId, Guid accountId, ProviderCapability capability);
}
