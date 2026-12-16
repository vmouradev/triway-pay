using Microsoft.Extensions.Hosting;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Host;

internal sealed record DispatchSettings(TimeSpan Interval, int BatchSize);

internal sealed class RefundDispatchService(
    RefundDispatchCycle cycle, DispatchSettings settings, TimeProvider clock, IOperationalLog log)
    : TenantDispatchService(cycle, settings, clock, log, "refund.dispatch.cycle_failed");

internal abstract class TenantDispatchService(TenantDispatchCycle cycle, DispatchSettings settings,
    TimeProvider clock, IOperationalLog log, string cycleFailureEvent) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await cycle.RunAsync(settings.BatchSize, stoppingToken);
            }
            catch (Exception ex)
            {
                if (stoppingToken.IsCancellationRequested)
                    return;
                log.TryError(cycleFailureEvent, ex, new Dictionary<string, string>());
            }

            await Task.Delay(settings.Interval, clock, stoppingToken);
        }
    }
}
