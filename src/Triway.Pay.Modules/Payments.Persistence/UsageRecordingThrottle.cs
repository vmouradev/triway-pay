using System.Collections.Concurrent;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class UsageRecordingThrottle
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<(Guid TenantId, Guid ClientId), DateTimeOffset> nextAllowedAt = new();

    public bool TryAcquire(TenantId tenantId, Guid clientId, DateTimeOffset now)
    {
        var key = (tenantId.Value, clientId);
        while (true)
        {
            if (!nextAllowedAt.TryGetValue(key, out var allowedAt))
            {
                if (nextAllowedAt.TryAdd(key, now + Window))
                    return true;
                continue;
            }

            if (now < allowedAt)
                return false;
            if (nextAllowedAt.TryUpdate(key, now + Window, allowedAt))
                return true;
        }
    }
}
