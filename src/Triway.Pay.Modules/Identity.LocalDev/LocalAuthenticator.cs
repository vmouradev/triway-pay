using System.Net;

namespace Triway.Pay.Modules.Identity.LocalDev;

public sealed class LocalAuthenticator(string environment)
{
    public const string Issuer = "urn:triway:localdev";
    public const string Subject = "synthetic-viewer";
    public static readonly Guid Tenant = new("5a143b44-6309-484b-b997-652e0d2665e1");
    public static readonly Guid User = new("b25d2a71-1119-4a59-86d0-1fdf867873af");

    public string? Authenticate(Uri origin, IPAddress? remote) =>
        string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase)
        && origin.Scheme == Uri.UriSchemeHttps && origin.IsLoopback
        && remote is not null && IPAddress.IsLoopback(remote)
            ? Subject : null;
}
