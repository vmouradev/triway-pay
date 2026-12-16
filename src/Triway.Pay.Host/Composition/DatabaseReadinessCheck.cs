using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.Host;

/// <summary>Pronto = PostgreSQL acessível e nenhuma migração pendente. Falha sem detalhe: o corpo é anônimo.</summary>
internal sealed class DatabaseReadinessCheck(DbContextOptions<PaymentsDbContext> options) : IHealthCheck
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        try
        {
            await using var db = new PaymentsDbContext(options);
            if (!await db.Database.CanConnectAsync(limit.Token))
                return HealthCheckResult.Unhealthy();
            return (await db.Database.GetPendingMigrationsAsync(limit.Token)).Any()
                ? HealthCheckResult.Unhealthy() : HealthCheckResult.Healthy();
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy();
        }
    }
}
