using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Identity.Application;

public interface IUserDirectory
{
    Task<UserIdentity?> ResolveAsync(string issuer, string subject, CancellationToken ct = default);
}

public interface IUserAuthenticator
{
    Task<UserResolution> ResolveAsync(string issuer, string subject, CancellationToken ct = default);
}

public sealed class UserResolution
{
    private UserResolution(UserIdentity? user) => User = user;
    public UserIdentity? User { get; }
    public static UserResolution Denied { get; } = new(null);
    public static UserResolution Authenticated(UserIdentity user) =>
        new(user ?? throw new ArgumentNullException(nameof(user)));

    public UserResolution RequireBinding(TenantId tenant, Guid userId) =>
        User?.TenantId == tenant && User.UserId == userId ? this : Denied;
}

public sealed class UserAuthenticator(IUserDirectory directory) : IUserAuthenticator
{
    public async Task<UserResolution> ResolveAsync(string issuer, string subject, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(subject))
            return UserResolution.Denied;

        return await directory.ResolveAsync(issuer, subject, ct) switch
        {
            null => UserResolution.Denied,
            UserIdentity user => UserResolution.Authenticated(user)
        };
    }
}
