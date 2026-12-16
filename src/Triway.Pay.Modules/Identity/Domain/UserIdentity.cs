using System.Collections.Frozen;

namespace Triway.Pay.Modules.Identity.Domain;

public enum UserRole { Viewer = 1, Operator, Admin }

public sealed class UserIdentity
{
    public UserIdentity(TenantId tenantId, Guid userId, IEnumerable<UserRole> roles)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        Roles = roles.ToFrozenSet();
        if (Roles.Count == 0 || Roles.Any(role => !Enum.IsDefined(role)))
            throw new ArgumentException("Papéis inválidos.", nameof(roles));
        TenantId = tenantId;
        UserId = userId;
    }

    public TenantId TenantId { get; }
    public Guid UserId { get; }
    public FrozenSet<UserRole> Roles { get; }

    // Same rule as service credentials: operations scopes are never mixed with tenant scopes.
    public IReadOnlySet<string> ScopesFor(PlatformTenant? platform)
    {
        var allowed = Roles.SelectMany(Grants).Where(scope => Scopes.IsAllowedFor(TenantId, scope, platform)).ToArray();
        var operations = allowed.Where(scope => scope.StartsWith("ops:", StringComparison.Ordinal)).ToArray();
        return (operations.Length > 0 ? operations : allowed).ToFrozenSet(StringComparer.Ordinal);
    }

    private static string[] Grants(UserRole role) => role switch
    {
        UserRole.Viewer => [Scopes.PaymentsRead, Scopes.ReconciliationRead],
        UserRole.Operator => [Scopes.PaymentsRead, Scopes.PaymentsWrite, Scopes.LedgerRead,
            Scopes.ReconciliationRead, Scopes.ReconciliationWrite],
        UserRole.Admin => [Scopes.PaymentsRead, Scopes.PaymentsWrite, Scopes.LedgerRead, Scopes.WebhooksRead,
            Scopes.WebhooksWrite, Scopes.ReconciliationRead, Scopes.ReconciliationWrite,
            Scopes.OutboxRead, Scopes.OutboxWrite],
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };
}
