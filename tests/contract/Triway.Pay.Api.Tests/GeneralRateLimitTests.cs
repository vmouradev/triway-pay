using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Api.Tests;

public sealed class GeneralRateLimitTests
{
    private const string Path = "/v1/payments";
    private const string Hook = "/v1/psp/webhooks/localpsp";

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:1:2:3:4", "2001:db8:1:2::/64")]
    public void IpKeyAggregatesIpv6By64(string address, string expected) =>
        Assert.Equal(expected, GeneralRateLimitPolicy.IpKey(IPAddress.Parse(address)));

    [Fact]
    public void MissingAddressSharesOnePartition() => Assert.Equal("unknown", GeneralRateLimitPolicy.IpKey(null));

    private sealed class Credentials : ICredentialAuthenticator
    {
        public readonly AuthenticatedContext First = Identity(new(Guid.NewGuid()), Guid.NewGuid());
        public readonly AuthenticatedContext Second;
        public int Calls;

        public Credentials() => Second = Identity(First.Tenant.Id, Guid.NewGuid());

        public static AuthenticatedContext Identity(TenantId tenant, Guid id) =>
            new(Principal.FromAuthenticatedIdentity(tenant, id),
                new ApiClient(tenant, id, "fixture", [Scopes.LedgerRead], null),
                new Tenant(tenant, TenantStatus.Active));

        public Task<AuthenticatedContext?> AuthenticateAsync(string bearerToken, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(bearerToken switch { "first" => First, "second" => Second, _ => null });
        }
    }

    private static WebApplication Create(Credentials credentials, string group = "Anonymous", string limit = "1")
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        foreach (var name in new[] { "Anonymous", "Authenticated", "Webhook" })
            builder.Configuration[$"RateLimiting:{name}:PermitPerMinute"] = "1";
        builder.Configuration[$"RateLimiting:{group}:PermitPerMinute"] = limit;
        builder.Services.AddSingleton<ICredentialAuthenticator>(credentials);
        builder.Services.AddTriwayPayApi();
        builder.Services.AddAuthentication().AddCookie("Other");
        var app = builder.Build().MapTriwayPayApi();
        app.MapGet("/health/live", () => Results.Ok()).AllowAnonymous().ShortCircuit();
        app.MapGet("/health/ready", () => Results.Ok()).AllowAnonymous().ShortCircuit();
        app.MapGet("/allowed", () => Results.Ok()).RequireAuthorization(Scopes.LedgerRead);
        app.MapPost(Hook, () => Results.Ok());
        return app;
    }

    [Fact]
    public void DefaultsAndBoundsAreStrict()
    {
        var config = new ConfigurationManager();
        Assert.Equal(new GeneralRateLimitOptions(600, 60, 300), GeneralRateLimitOptions.Read(config));
        config["RateLimiting:Authenticated:PermitPerMinute"] = "100000";
        config["RateLimiting:Anonymous:PermitPerMinute"] = "1";
        Assert.Equal(new GeneralRateLimitOptions(100000, 1, 300), GeneralRateLimitOptions.Read(config));
        foreach (var invalid in new[] { "", "-1", "+1", "1 ", "1.0", "100001", "1,000" })
        {
            config["RateLimiting:Webhook:PermitPerMinute"] = invalid;
            Assert.Throws<RateLimitConfigurationException>(() => GeneralRateLimitOptions.Read(config));
        }
    }

    [Fact]
    public void PartitionsSeparateIpsTenantsAndWebhookTraffic()
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        using var limiter = GeneralRateLimitPolicy.Create(new(1, 1, 1));
        bool Allowed()
        {
            using var lease = limiter.AttemptAcquire(http);
            return lease.IsAcquired;
        }
        Assert.True(Allowed());
        Assert.False(Allowed());
        http.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        Assert.True(Allowed());
        var first = new Credentials().First;
        http.Features.Set(first);
        Assert.True(Allowed());
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        Assert.False(Allowed());
        http.Features.Set(Credentials.Identity(new(Guid.NewGuid()), first.Principal.ClientId));
        Assert.True(Allowed());
        http.Request.Path = Hook;
        Assert.True(Allowed());
        http.Features.Set(first);
        Assert.False(Allowed());
        http.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        Assert.True(Allowed());
    }

    [Fact]
    public void OnlyAuthenticatedCookiesGetASeparateUserQuota()
    {
        using var limiter = GeneralRateLimitPolicy.Create(new(1, 1, 1));
        var http = new DefaultHttpContext();
        var first = new Credentials().First;
        Claim[] claims = [new("tenant_id", first.Principal.TenantId.Value.ToString()),
            new(ClaimTypes.NameIdentifier, first.Principal.ClientId.ToString())];
        using var anonymous = limiter.AttemptAcquire(http);
        Assert.True(anonymous.IsAcquired);
        http.User = new(new ClaimsIdentity(claims));
        using var untrusted = limiter.AttemptAcquire(http);
        Assert.False(untrusted.IsAcquired);
        http.User = new(new ClaimsIdentity(claims, "AppCookie"));
        using var cookie = limiter.AttemptAcquire(http);
        Assert.True(cookie.IsAcquired);
        using var repeated = limiter.AttemptAcquire(http);
        Assert.False(repeated.IsAcquired);
        http.Features.Set(first);
        using var api = limiter.AttemptAcquire(http);
        Assert.True(api.IsAcquired);
    }

    [Theory]
    [InlineData("Anonymous", " 1")]
    [InlineData("Authenticated", "0")]
    [InlineData("Webhook", "100001")]
    [InlineData("Webhook", "invalid-input")]
    public async Task InvalidConfigurationStopsStartup(string group, string limit)
    {
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(async () =>
        {
            await using var app = Create(new(), group, limit);
            await app.StartAsync();
        });
        Assert.Contains($"RateLimiting:{group}:PermitPerMinute", error.Message);
        Assert.DoesNotContain("invalid-input", error.Message);
    }

    [Fact]
    public async Task AuthenticatedClientsBehindOneIpHaveIndependentQuotasEvenOnForbiddenRequests()
    {
        var credentials = new Credentials();
        await using var app = Create(credentials);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "first");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(Path)).StatusCode);
        http.DefaultRequestHeaders.Add("X-Tenant-Id", Guid.NewGuid().ToString());
        using var rejected = await http.GetAsync(Path + "?clientId=second");
        await AssertRejected(rejected);
        var body = await rejected.Content.ReadAsStringAsync();
        Assert.DoesNotContain(credentials.First.Principal.ClientId.ToString(), body);
        Assert.DoesNotContain(credentials.First.Tenant.Id.Value.ToString(), body);
        http.DefaultRequestHeaders.Authorization = new("Bearer", "second");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(Path)).StatusCode);
    }

    [Fact]
    public async Task SuccessfulRequestsUseClientQuotaAndWebhookCannotStarveAnonymousTraffic()
    {
        await using var app = Create(new());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "first");
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/allowed")).StatusCode);
        await AssertRejected(await http.GetAsync("/allowed"));
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync(Hook, null)).StatusCode);
        await AssertRejected(await http.PostAsync(Hook, null));
        http.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(Path)).StatusCode);
    }

    [Fact]
    public async Task ExhaustedIpStopsCredentialLookupAndDoesNotStarveWebhookOrProbes()
    {
        var credentials = new Credentials();
        await using var app = Create(credentials);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "invalid");
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(Path)).StatusCode);
        http.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2.2");
        await AssertRejected(await http.GetAsync(Path));
        http.DefaultRequestHeaders.Authorization = null;
        await AssertRejected(await http.GetAsync(Path));
        Assert.Equal(1, credentials.Calls);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync(Hook, null)).StatusCode);
        await AssertRejected(await http.PostAsync(Hook, null));
        foreach (var probe in new[] { "/health/live", "/health/ready" })
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(probe)).StatusCode);
    }

    private static async Task AssertRejected(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.True(response.Headers.RetryAfter?.Delta >= TimeSpan.FromSeconds(1));
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("127.0.0.1", body);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(429, json.RootElement.GetProperty("status").GetInt32());
    }
}
