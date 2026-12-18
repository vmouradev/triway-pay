using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Triway.Pay.Modules.Connect;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Connect.HttpPsp;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Reconciliation.Application;

namespace Triway.Pay.Host;

internal sealed class HttpPspAccount(ProviderRegistry registry) : IProviderAccountDirectory
{
    public IReadOnlyList<Guid> AccountsFor(Guid tenant, string provider) =>
        registry.AccountIds(new TenantId(tenant), provider);

    public static void Register(IServiceCollection services, IConfiguration config)
    {
        var section = config.GetSection("Psp:Http");
        if (config["Psp:Provider"] != null || !Guid.TryParse(section["TenantId"], out var tenantId) ||
            tenantId == Guid.Empty || !int.TryParse(section["TimeoutSeconds"] ?? "10", out var seconds))
            throw new HostConfigurationException("Verifique Psp:Http:TenantId e Psp:Http:TimeoutSeconds e remova Psp:Provider.");

        var map = new Dictionary<string, ProviderStatus>(StringComparer.Ordinal);
        foreach (var item in section.GetSection("StatusMap").GetChildren())
        {
            if (!Enum.TryParse<ProviderStatus>(item.Value, out var status) || !Enum.IsDefined(status) ||
                status.ToString() != item.Value)
                throw new HostConfigurationException("Verifique os estados de Psp:Http:StatusMap.");
            map.Add(item.Key, status);
        }

        HttpPspSettings settings;
        try
        {
            settings = new HttpPspSettings(section["BaseAddress"], section["Token"], seconds, map);
        }
        catch (ArgumentException)
        {
            throw new HostConfigurationException("Verifique Psp:Http (BaseAddress, Token, TimeoutSeconds e StatusMap).");
        }

        var scope = Encoding.UTF8.GetBytes($"httppsp:{tenantId:N}:{settings.BaseAddress.AbsoluteUri}");
        var account = new ProviderAccount(new TenantId(tenantId), new Guid(SHA256.HashData(scope)[..16]),
            "httppsp", "Psp:Http:Token", [ProviderCapability.Pix, ProviderCapability.Refund]);
        services.AddSingleton(_ => new HttpPspPaymentProvider(settings));
        services.AddSingleton(sp => new ProviderRegistry([(account, sp.GetRequiredService<HttpPspPaymentProvider>())]));
        services.AddSingleton<IPaymentAccountResolver>(sp => sp.GetRequiredService<ProviderRegistry>());
        services.AddSingleton<IProviderAccountDirectory, HttpPspAccount>();
    }
}
