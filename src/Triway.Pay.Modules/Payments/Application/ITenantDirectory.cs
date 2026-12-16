using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Application;

/// <summary>For internal dispatch only. Returns active IDs in ascending order after the exclusive cursor.</summary>
public interface ITenantDirectory
{
    Task<IReadOnlyList<TenantId>> ListActiveTenantIdsAsync(TenantId? after, int limit, CancellationToken ct);
}
