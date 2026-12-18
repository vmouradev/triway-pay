using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Ingest.Kafka;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKafkaPaymentIngestJournal(this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = new KafkaJournalOptions(configuration);
        services.AddSingleton(options);
        services.AddSingleton<KafkaPaymentIngestJournal>();
        services.AddSingleton<IPaymentIngestJournal>(sp => sp.GetRequiredService<KafkaPaymentIngestJournal>());
        services.AddHostedService<JournalProvisioner>();
        return services;
    }

    private sealed class JournalProvisioner(KafkaPaymentIngestJournal journal, ILogger<JournalProvisioner>? logger = null)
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
