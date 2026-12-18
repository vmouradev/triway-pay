using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Api;

public interface ICheckoutLinks
{
    string Create(TenantId tenant, Guid id);
}
