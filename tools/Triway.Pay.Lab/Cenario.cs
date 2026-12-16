namespace Triway.Pay.Lab;

public interface ICenario
{
    string Id { get; }
    string Nome { get; }

    /// <summary>Precisa do Host com PSP local (capturas e estornos reais do simulador).</summary>
    bool RequerPspLocal => false;

    Task ExecutarAsync(CenarioContexto ctx, Recorder r, CancellationToken ct);
}

public sealed class CenarioContexto(HttpClient http, IProvisioner provisioner, IRowSource rows, LabOptions options)
{
    /// <summary>Tenant semeado pelo login local do Host; só ele tem o ciclo de captura do PSP local.</summary>
    public static readonly Guid LocalTenant = new("5a143b44-6309-484b-b997-652e0d2665e1");

    public HttpClient Http { get; } = http;
    public IRowSource Rows { get; } = rows;
    public LabOptions Options { get; } = options;
    public List<Guid> Tenants { get; } = [];

    public static readonly string[] MerchantScopes =
        ["payments:read", "payments:write", "refunds:write", "ledger:read", "credentials:manage"];

    public Task<Caller> NewMerchantAsync(CancellationToken ct, params string[] scopes) =>
        MerchantAsync(Guid.NewGuid(), "lab", scopes.Length == 0 ? MerchantScopes : scopes, ct);

    public Task<Caller> LocalMerchantAsync(CancellationToken ct) => MerchantAsync(LocalTenant, "localdev", MerchantScopes, ct);

    /// <summary>Nova credencial para um tenant já semeado (para testar escalada de escopo).</summary>
    public Task<Caller> ExtraCredentialAsync(Caller of, CancellationToken ct, params string[] scopes) =>
        MerchantAsync(of.Tenant, "lab", scopes, ct);

    public Caller FromToken(Guid tenant, Guid clientId, string token) => new(Http, tenant, clientId, token);

    public Caller Anonymous() => new(Http, Guid.Empty, Guid.Empty, null);

    private async Task<Caller> MerchantAsync(Guid tenant, string plan, string[] scopes, CancellationToken ct)
    {
        var (clientId, token) = await provisioner.IssueAsync(tenant, plan, scopes, ct);
        if (!Tenants.Contains(tenant))
            Tenants.Add(tenant);
        return new(Http, tenant, clientId, token);
    }

    public static async Task<bool> WaitAsync(Func<Task<bool>> condition, TimeSpan timeout, CancellationToken ct)
    {
        var end = DateTime.UtcNow + timeout;
        while (true)
        {
            if (await condition())
                return true;
            if (DateTime.UtcNow >= end)
                return false;
            await Task.Delay(300, ct);
        }
    }
}

public static class CenarioRegistry
{
    public static IReadOnlyList<ICenario> All { get; } =
    [
        new Scenarios.S1IdempotenciaConcorrente(), new Scenarios.S2CicloDoPagamento(), new Scenarios.S3Estorno(),
        new Scenarios.S4Isolamento(), new Scenarios.S5Credenciais(), new Scenarios.S6RateLimit(),
    ];
}
