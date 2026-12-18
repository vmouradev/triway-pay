using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NATS.Client.Core;
using NATS.Client.JetStream;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Ingest.Nats;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddNatsPaymentIngestJournal(this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = new NatsJournalOptions(configuration);
        services.AddSingleton(options);
        services.AddSingleton(_ => new NatsConnection(NatsOpts.Default with { Url = options.Url }));
        services.AddSingleton(sp => new NatsJSContext(sp.GetRequiredService<NatsConnection>()));
        services.AddSingleton<NatsPaymentIngestJournal>();
        services.AddSingleton<IPaymentIngestJournal>(sp => sp.GetRequiredService<NatsPaymentIngestJournal>());
        services.AddHostedService<JournalProvisioner>();
        return services;
    }

    private sealed class JournalProvisioner(NatsPaymentIngestJournal journal, ILogger<JournalProvisioner>? logger = null)
        : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var seconds = 1;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await journal.ProvisionAsync(stoppingToken);
                    return;
                }
                catch (Exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger?.LogWarning("Payment ingest provisioning failed. Retrying in {Seconds} seconds.", seconds);
                    await Task.Delay(TimeSpan.FromSeconds(seconds), stoppingToken);
                    seconds = Math.Min(seconds * 2, 30);
                }
            }
        }
    }
}
