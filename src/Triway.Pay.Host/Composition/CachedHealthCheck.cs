using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Triway.Pay.Host;

/// <summary>
/// Sonda anônima e sem cota: o resultado (inclusive o negativo) vale por um TTL curto e só uma verificação roda por vez,
/// para chamadas repetidas não abrirem conexões no pool do tráfego de negócio. TTL zero desliga o cache.
/// </summary>
internal sealed class CachedHealthCheck(IHealthCheck inner, TimeSpan ttl, TimeProvider clock) : IHealthCheck
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private HealthCheckResult? cached;
    private long expiresAt;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        if (ttl <= TimeSpan.Zero)
            return await inner.CheckHealthAsync(context, ct);

        await gate.WaitAsync(ct);
        try
        {
            if (cached is { } hit && clock.GetTimestamp() < expiresAt)
                return hit;
            var result = await inner.CheckHealthAsync(context, ct);
            cached = result;
            expiresAt = clock.GetTimestamp() + (long)(ttl.TotalSeconds * clock.TimestampFrequency);
            return result;
        }
        finally
        {
            gate.Release();
        }
    }
}
