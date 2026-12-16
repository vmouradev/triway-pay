using System.Text;
using Triway.Pay.Modules.Audit.Application;

namespace Triway.Pay.Modules.Audit.Tests;

public sealed class ApiClientAuditTests
{
    [Fact]
    public void RotationCommitsToPrivateDetailsWithoutPublishingIdentifiers()
    {
        var key = new DevelopmentCommitmentKey();
        var id = Guid.NewGuid();
        var entry = new ApiClientAudit(Guid.NewGuid(), Guid.NewGuid(), "ApiClientRotated", DateTimeOffset.UnixEpoch,
            Guid.NewGuid(), Guid.NewGuid(), TimeSpan.FromDays(1).Ticks);
        var pending = entry.Map(id, key);
        Assert.Equal(AuditIngestion.TenantPseudonym(entry.TenantId, key), pending.Tenant);
        Assert.Equal(pending, entry.Map(id, key));
        var canonical = Encoding.UTF8.GetString(pending.At(1).Encode());
        foreach (var value in new[] { entry.ClientId, entry.TenantId, entry.ActorId!.Value, entry.NewClientId!.Value })
            Assert.DoesNotContain(value.ToString("N"), canonical);
        foreach (var change in new[] { entry with { ActorId = null }, entry with { GraceTicks = 0 },
            entry with { ClientId = Guid.NewGuid() }, entry with { NewClientId = Guid.NewGuid() } })
            Assert.NotEqual(pending.ContentCommitment, change.Map(id, key).ContentCommitment);
    }
}
