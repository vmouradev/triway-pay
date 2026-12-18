using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Triway.Pay.Host;

internal sealed class IngestOnlyReadinessCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        Task.FromResult(HealthCheckResult.Healthy());
}
