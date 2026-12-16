namespace Triway.Pay.Modules.Audit.Application;

public sealed record ApiClientAudit(Guid TenantId, Guid ClientId, string Kind, DateTimeOffset OccurredAt,
    Guid? ActorId, Guid? NewClientId = null, long? GraceTicks = null)
{
    public PendingAuditEvent Map(Guid eventId, IAuditCommitmentKey key)
    {
        var content = Canonical.Encode($"Triway.Pay.Audit.ApiClient.v1\0{TenantId:N}\0{eventId:N}\0{Kind}\0{ClientId:N}\0{NewClientId:N}\0{GraceTicks}\0{ActorId:N}");
        return new("api-clients-v1", AuditIngestion.TenantPseudonym(TenantId, key), eventId.ToString("N"),
            Kind, 1, OccurredAt, Convert.ToHexStringLower(key.HmacSha256(content)));
    }
}
