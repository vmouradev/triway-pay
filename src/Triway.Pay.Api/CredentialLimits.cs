namespace Triway.Pay.Api;

/// <summary>Limite de credenciais de API ativas por tenant (Credentials:MaxActivePerTenant, ADR-030).</summary>
public sealed record CredentialLimits(int MaxActivePerTenant)
{
    public const int Default = 20;
}
