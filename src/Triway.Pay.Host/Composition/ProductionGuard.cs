using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Triway.Pay.Host;

internal sealed record DevelopmentComponent(string Name, string Key, string Fix);

/// <summary>
/// ADR-032: fora de Development o Host recusa iniciar enquanto houver componente só de desenvolvimento ativo.
/// A lista decorre da configuração e nunca inclui valores, para a mensagem não vazar segredos.
/// </summary>
internal static class ProductionGuard
{
    private const string NoAdapter = "Não há adaptador real neste repositório: implemente e registre um";

    /// <summary>Componentes presentes com a configuração mínima de desenvolvimento (Psp:Mode=Fake, sem Vault).</summary>
    public static IReadOnlyList<string> ComponentNames { get; } =
    [
        "Contas de PSP de desenvolvimento", "PSP Fake", "Chave de auditoria de desenvolvimento",
        "KEK de desenvolvimento", "Proteção de dados efêmera"
    ];

    public static void Enforce(IHostEnvironment environment, IConfiguration configuration)
    {
        if (environment.IsDevelopment())
            return;
        if (Violations(configuration) is { Count: > 0 } violations)
            throw new HostConfigurationException(Message(violations));
    }

    public static IReadOnlyList<DevelopmentComponent> Violations(IConfiguration configuration)
    {
        // DevelopmentAccounts e a proteção de dados efêmera são registrados em qualquer configuração.
        var found = new List<DevelopmentComponent>
        {
            new("Contas de PSP de desenvolvimento", "Psp:Mode, Psp:Provider",
                $"{NoAdapter} IPaymentProvider e IPaymentAccountResolver para o PSP contratado."),
            new("Proteção de dados efêmera", "DataProtection",
                "Persista o anel de chaves em armazenamento compartilhado e protegido (por exemplo, protegido por KMS)."),
        };
        if (configuration["Psp:Mode"] == "Fake")
        {
            found.Add(new("PSP Fake", "Psp:Mode", "Remova Psp:Mode=Fake e configure o adaptador do PSP real."));
        }
        if (configuration["Psp:Mode"] == "Http")
            found.Add(new("PSP HTTP de desenvolvimento", "Psp:Mode, Psp:Http",
                "Substitua o modelo pelo adaptador homologado do PSP."));
        if (configuration["Psp:Mode"] is "Fake" or "Http")
        {
            found.Add(new("Chave de auditoria de desenvolvimento", "Psp:Mode",
                $"{NoAdapter} IAuditCommitmentKey apoiado em KMS ou HSM."));
        }
        if (configuration["Psp:Provider"] == "LocalPsp")
            found.Add(new("PSP local", "Psp:Provider, Psp:LocalPsp, Webhook:Secret",
                "Use o adaptador e o webhook do PSP real; o simulador local é só de Development (ADR-024)."));
        if (configuration.GetValue<bool>("App:LocalDev"))
        {
            found.Add(new("Login local", "App:LocalDev",
                $"Desative App:LocalDev. {NoAdapter} IUserAuthenticator com IdP (OIDC) e MFA."));
            found.Add(new("Tenant e usuário de desenvolvimento", "App:LocalDev",
                "Desative App:LocalDev; o seed de Development não deve existir em produção."));
        }
        // Só as duas chaves juntas configuram o Vault; uma sozinha não substitui a KEK de desenvolvimento.
        if (configuration["Webhooks:Vault:Address"] is null || configuration["Webhooks:Vault:KeyName"] is null)
            found.Add(new("KEK de desenvolvimento", "Webhooks:Vault",
                "Configure Webhooks:Vault:Address, Webhooks:Vault:KeyName e VAULT_TOKEN, ou outro KMS."));
        return found;
    }

    public static string Message(IReadOnlyList<DevelopmentComponent> violations) =>
        "O Host só inicia em Development enquanto houver componente de desenvolvimento ativo (Psp:Mode). Ativos: " +
        string.Join("; ", violations.Select(v => $"{v.Name} [{v.Key}]: {v.Fix}")) +
        " Consulte docs/operations/03-production-readiness.md.";
}
