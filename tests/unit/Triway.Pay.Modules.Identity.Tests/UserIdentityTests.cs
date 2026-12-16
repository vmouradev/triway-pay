using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Identity.Tests;

public sealed class UserIdentityTests
{
    private readonly PlatformTenant platform = new(Guid.NewGuid());

    [Fact]
    public void SessionCannotFollowAReassignedMembership()
    {
        var user = new UserIdentity(platform.Id, Guid.NewGuid(), [UserRole.Viewer]);
        var resolution = UserResolution.Authenticated(user);
        Assert.Null(resolution.RequireBinding(new(Guid.NewGuid()), user.UserId).User);
        Assert.Null(resolution.RequireBinding(platform.Id, Guid.NewGuid()).User);
        Assert.Same(user, resolution.RequireBinding(platform.Id, user.UserId).User);
    }

    [Fact]
    public void ViewerOnlyReadsPaymentsAndReconciliationNeverTheLedger()
    {
        var user = new UserIdentity(new(Guid.NewGuid()), Guid.NewGuid(), [UserRole.Viewer]);
        Assert.Equal([Scopes.PaymentsRead, Scopes.ReconciliationRead], user.ScopesFor(platform).Order());
        Assert.DoesNotContain(Scopes.LedgerRead, user.ScopesFor(platform));
    }

    [Theory]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Admin)]
    public void MerchantWritersCanImportButCannotDecide(UserRole role)
    {
        var user = new UserIdentity(new(Guid.NewGuid()), Guid.NewGuid(), [role]);
        var scopes = user.ScopesFor(platform);
        Assert.Contains(Scopes.ReconciliationRead, scopes);
        Assert.Contains(Scopes.ReconciliationWrite, scopes);
        Assert.DoesNotContain(Scopes.ReconciliationDecide, scopes);
    }

    [Theory]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Admin)]
    public void OperatorAndAdminReadTheLedger(UserRole role)
    {
        var user = new UserIdentity(new(Guid.NewGuid()), Guid.NewGuid(), [role]);
        Assert.Contains(Scopes.LedgerRead, user.ScopesFor(platform));
    }

    [Fact]
    public void OperatorCanWritePaymentsButCannotAdministerWebhooks()
    {
        var user = new UserIdentity(new(Guid.NewGuid()), Guid.NewGuid(), [UserRole.Operator]);
        Assert.Contains(Scopes.PaymentsWrite, user.ScopesFor(platform));
        Assert.DoesNotContain(Scopes.WebhooksWrite, user.ScopesFor(platform));
    }

    [Fact]
    public void AdminCannotAcquireOperationsOutsideExplicitPlatform()
    {
        var user = new UserIdentity(platform.Id, Guid.NewGuid(), [UserRole.Admin]);
        Assert.DoesNotContain(user.ScopesFor(null), s => s.StartsWith("ops:"));
        Assert.DoesNotContain(user.ScopesFor(new PlatformTenant(Guid.NewGuid())), s => s.StartsWith("ops:"));
        Assert.Contains(Scopes.OutboxRead, user.ScopesFor(platform));
    }

    [Fact]
    public void PlatformAdminHoldsOnlyOperationsScopesNeverMixedWithTenantScopes()
    {
        var user = new UserIdentity(platform.Id, Guid.NewGuid(), [UserRole.Admin]);
        var scopes = user.ScopesFor(platform);
        Assert.NotEmpty(scopes);
        Assert.All(scopes, s => Assert.StartsWith("ops:", s));
    }

    [Fact]
    public void InvalidIdentitiesAreRejected()
    {
        Assert.ThrowsAny<ArgumentException>(() => new UserIdentity(default, Guid.NewGuid(), [UserRole.Viewer]));
        Assert.ThrowsAny<ArgumentException>(() => new UserIdentity(platform.Id, Guid.Empty, [UserRole.Viewer]));
        Assert.ThrowsAny<ArgumentException>(() => new UserIdentity(platform.Id, Guid.NewGuid(), []));
        Assert.ThrowsAny<ArgumentException>(() => new UserIdentity(platform.Id, Guid.NewGuid(), [(UserRole)999]));
    }
}
