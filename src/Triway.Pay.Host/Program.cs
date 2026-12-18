using Triway.Pay.Host;

try
{
    var migrate = HostComposition.IsMigrateCommand(args);
    var builder = WebApplication.CreateBuilder(migrate ? [] : args);
    if (migrate)
        await HostComposition.MigrateAsync(builder.Configuration);
    else
    {
        HostTelemetry.Configure(builder.Services);
        builder.Services.AddSingleton<ICheckoutQr, CheckoutQr>();
        await HostComposition.Build(builder).RunAsync();
    }
    return 0;
}
catch (Exception error) when (error is HostConfigurationException or Triway.Pay.Api.ExportConfigurationException or Triway.Pay.Api.RateLimitConfigurationException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
catch (Exception)
{
    Console.Error.WriteLine("Falha na execução do Host ou na migração. Verifique a configuração e o PostgreSQL.");
    return 1;
}
