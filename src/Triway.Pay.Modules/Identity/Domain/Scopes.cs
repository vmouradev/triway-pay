namespace Triway.Pay.Modules.Identity.Domain;

public static class Scopes
{
    public const string OutboxRead = "ops:outbox:read";
    public const string OutboxWrite = "ops:outbox:write";
    public const string PaymentsRead = "payments:read";
    public const string PaymentsWrite = "payments:write";
    public const string RefundsWrite = "refunds:write";
    public const string WebhooksRead = "webhooks:read";
    public const string WebhooksWrite = "webhooks:write";
    public const string LedgerRead = "ledger:read";
    public const string AuditRead = "audit:read";
    public const string ReconciliationRead = "reconciliation:read";
    public const string ReconciliationWrite = "reconciliation:write";
    public const string ReconciliationDecide = "reconciliation:decide";
    public const string AiQuery = "ai:query";
    /// <summary>Gestão de credenciais de API do próprio tenant. Nunca concedido a papéis de usuário.</summary>
    public const string CredentialsManage = "credentials:manage";

    internal static bool IsKnown(string scope) => scope is
        OutboxRead or OutboxWrite or PaymentsRead or PaymentsWrite or RefundsWrite or LedgerRead or AuditRead
        or WebhooksRead or WebhooksWrite or ReconciliationRead or ReconciliationWrite or ReconciliationDecide or AiQuery
        or CredentialsManage;

    private static bool Operations(string scope) => scope.StartsWith("ops:", StringComparison.Ordinal);

    internal static bool IsAllowedFor(TenantId tenant, string scope, PlatformTenant? platform) =>
        !Operations(scope) || platform?.Id == tenant;

    internal static bool IsAllowedFor(ApiClient client, PlatformTenant? platform) =>
        !client.Scopes.Any(Operations) ||
        (client.Scopes.All(Operations) && client.Scopes.All(scope => IsAllowedFor(client.TenantId, scope, platform)));
}
