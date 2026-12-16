using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;

namespace Triway.Pay.Api;

public sealed class ExportConfigurationException() : InvalidOperationException(
    "Defina Reconciliation:Export:MaxConcurrent como inteiro entre 1 e 20.");

public sealed class ReconciliationExportPolicy : IRateLimiterPolicy<Guid>
{
    internal const string Name = "reconciliation-export";
    private readonly int maxConcurrent = 2;

    public ReconciliationExportPolicy(IConfiguration configuration)
    {
        if (configuration["Reconciliation:Export:MaxConcurrent"] is { } value &&
            (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out maxConcurrent) || maxConcurrent is < 1 or > 20))
            throw new ExportConfigurationException();
    }

    public RateLimitPartition<Guid> GetPartition(HttpContext context)
    {
        var tenant = context.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id.Value;
        return RateLimitPartition.GetConcurrencyLimiter(tenant, _ => new ConcurrencyLimiterOptions
        {
            PermitLimit = maxConcurrent,
            QueueLimit = 0
        });
    }

    public Func<OnRejectedContext, CancellationToken, ValueTask> OnRejected => static (context, _) =>
        new ValueTask(ReconciliationEndpoints.ExportLimitExceeded(context.HttpContext));
}
