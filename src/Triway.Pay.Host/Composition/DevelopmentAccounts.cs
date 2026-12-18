using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Triway.Pay.Modules.Connect;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Connect.Fake;
using Triway.Pay.Modules.Connect.LocalPsp;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Host;

internal sealed class DevelopmentAccounts(Func<TenantId, IPaymentProvider> create)
    : IPaymentAccountResolver, IProviderAccountDirectory
{
    private readonly ConcurrentDictionary<TenantId, ProviderRegistry> accounts = new();

    public static void Register(IServiceCollection services, IConfiguration config, bool isDispatchEnabled = true)
    {
        switch (config["Psp:Provider"] ?? "Fake")
        {
            case "Fake":
                services.AddSingleton(new DevelopmentAccounts(_ => new FakePaymentProvider()));
                break;
            case "LocalPsp":
                var token = config["Psp:LocalPsp:Token"];
                Uri endpoint;
                try
                {
                    endpoint = LocalPspPaymentProvider.Validate(config["Psp:LocalPsp:BaseUrl"], token);
                }
                catch (ArgumentException)
                {
                    throw new HostConfigurationException("Verifique Psp:LocalPsp:BaseUrl e Psp:LocalPsp:Token.");
                }

                services.AddKeyedSingleton<HttpClient>("LocalPsp", (_, _) =>
                    new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
                    {
                        BaseAddress = new UriBuilder(endpoint) { Host = "127.0.0.1" }.Uri,
                        Timeout = TimeSpan.FromSeconds(5)
                    });
                services.AddSingleton(sp =>
                {
                    var client = sp.GetRequiredKeyedService<HttpClient>("LocalPsp");
                    return new DevelopmentAccounts(id => new LocalPspPaymentProvider(client, token!, StableAccountId(id)));
                });
                if (isDispatchEnabled && config.GetValue<bool>("App:LocalDev"))
                    services.AddHostedService(sp => new LocalPaymentDispatch(
                        sp.GetRequiredService<ITenantDirectory>(), sp.GetRequiredService<IPaymentLister>(),
                        sp.GetRequiredService<PaymentAttemptProcessor>(), sp.GetRequiredService<TimeProvider>(),
                        sp.GetRequiredService<IOperationalLog>(),
                        HostComposition.Settings(config, "PaymentDispatch", defaultIntervalSeconds: 3, maxBatchSize: 100),
                        HostComposition.Positive(config, "PaymentDispatch:MaxParallelism", 1, 64)));
                break;
            default:
                throw new HostConfigurationException("Psp:Provider deve ser Fake ou LocalPsp.");
        }

        // One instance serves both ports. The statement provider code is the ProviderAccount.Provider name, ADR-031.
        services.AddSingleton<IPaymentAccountResolver>(sp => sp.GetRequiredService<DevelopmentAccounts>());
        services.AddSingleton<IProviderAccountDirectory>(sp => sp.GetRequiredService<DevelopmentAccounts>());
    }

    public ResolvedPaymentAccount? Resolve(TenantId tenantId, ProviderCapability capability) =>
        Registry(tenantId).Resolve(tenantId, capability);

    public IPaymentProvider? ResolveExisting(TenantId tenantId, Guid accountId, ProviderCapability capability) =>
        Registry(tenantId).ResolveExisting(tenantId, accountId, capability);

    public IReadOnlyList<Guid> AccountsFor(Guid tenant, string provider) =>
        Registry(new TenantId(tenant)).AccountIds(new TenantId(tenant), provider);

    internal static async Task<TenantId?> FindLocalTenantAsync(Guid accountId, ITenantDirectory directory,
        CancellationToken ct)
    {
        TenantId? after = null;
        while (true)
        {
            var page = await directory.ListActiveTenantIdsAsync(after, 100, ct);
            foreach (var tenant in page)
                if (StableAccountId(tenant) == accountId)
                    return tenant;
            if (page.Count < 100)
                return null;
            after = page[^1];
        }
    }

    internal static Guid StableAccountId(TenantId tenant) =>
        new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes($"localpsp:{tenant.Value:N}"))[..16]);

    private ProviderRegistry Registry(TenantId tenantId) => accounts.GetOrAdd(tenantId, id =>
    {
        var provider = create(id);
        // LocalPsp keeps state across Host restarts, so its account id must be stable per tenant.
        var accountId = provider is FakePaymentProvider ? Guid.NewGuid() : StableAccountId(id);
        var account = new ProviderAccount(id, accountId, provider is FakePaymentProvider ? "fake" : "localpsp",
            "development",
            [ProviderCapability.Pix, ProviderCapability.Refund]);
        return new ProviderRegistry([(account, provider)]);
    });
}
