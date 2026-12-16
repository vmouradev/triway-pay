using System.Net;
using Triway.Pay.Modules.Identity.LocalDev;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class LocalAuthenticatorTests
{
    [Theory]
    [InlineData("development", "https://localhost", "127.0.0.1", true)]
    [InlineData("Development", "https://[::1]", "::1", true)]
    [InlineData("Production", "https://localhost", "127.0.0.1", false)]
    [InlineData("Development", "http://localhost", "127.0.0.1", false)]
    [InlineData("Development", "https://localhost", "192.0.2.1", false)]
    [InlineData("Development", "https://evil.com", "192.0.2.1", false)]
    [InlineData("Development", "https://evil.com", "127.0.0.1", false)]
    [InlineData("Development", "https://localhost", null, false)]
    public void RequiresDevelopmentHttpsAndBothLoopbacks(string environment, string origin, string? remote, bool allowed)
    {
        var subject = new LocalAuthenticator(environment).Authenticate(new Uri(origin),
            remote is null ? null : IPAddress.Parse(remote));
        Assert.Equal(allowed ? LocalAuthenticator.Subject : null, subject);
    }
}
