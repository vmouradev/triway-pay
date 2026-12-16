using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.Api;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class ApiCredentialTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private readonly ApiCredentialStore _store = new(postgres.Options, new Triway.Pay.Modules.Audit.DevelopmentCommitmentKey());
    private ApiClientIssuer Issuer => new(_store, TimeProvider.System);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task RotationHonorsGraceAndRecordsOnlyOccasionalSuccessfulUses()
    {
        var tenant = await CreateTenant();
        var clock = new Clock();
        var issuer = new ApiClientIssuer(_store, clock);
        var auth = new ApiCredentialAuthenticator(_store, clock);
        var old = await issuer.IssueAsync(tenant, [Scopes.PaymentsRead]);
        var id = old.Client.ClientId;
        var token = old.TakeToken();
        var start = clock.Now;
        var rotated = await issuer.RotateAsync(tenant, id);
        var next = rotated.Issued!.TakeToken();
        await using var db = new PaymentsDbContext(postgres.Options);
        Task<DateTimeOffset?> LastUse() => db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT last_used_at AS "Value" FROM api_clients WHERE tenant_id = {tenant.Value} AND client_id = {id}
            """).SingleAsync();
        Assert.Null(await auth.AuthenticateAsync(token[..37] + next[37..], default));
        Assert.Null(await LastUse());
        Assert.NotNull(await auth.AuthenticateAsync(token, default));
        Assert.Equal(start, await LastUse());
        clock.Now = start.AddMinutes(5);
        Assert.NotNull(await auth.AuthenticateAsync(token, default));
        Assert.Equal(start, await LastUse());
        clock.Now = start.AddDays(1).AddSeconds(-1);
        Assert.NotNull(await auth.AuthenticateAsync(token, default));
        Assert.Equal(clock.Now, await LastUse());
        clock.Now = start.AddDays(1);
        Assert.Null(await auth.AuthenticateAsync(token, default));
        Assert.NotNull(await auth.AuthenticateAsync(next, default));
        clock.Now = clock.Now.AddHours(1);
        Assert.Null(await auth.AuthenticateAsync(token, default));
        Assert.Equal(start.AddDays(1).AddSeconds(-1), await LastUse());
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM api_client_audit WHERE tenant_id = {tenant.Value}
            """).SingleAsync());
    }

    [Fact]
    public async Task ZeroGraceCutsOffOldCredentialImmediately()
    {
        var tenant = await CreateTenant();
        var clock = new Clock();
        var issuer = new ApiClientIssuer(_store, clock);
        var auth = new ApiCredentialAuthenticator(_store, clock);
        var original = await issuer.IssueAsync(tenant, [Scopes.PaymentsRead]);
        var result = await issuer.RotateAsync(tenant, original.Client.ClientId, TimeSpan.Zero);
        Assert.Null(await auth.AuthenticateAsync(original.TakeToken(), default));
        Assert.NotNull(await auth.AuthenticateAsync(result.Issued!.TakeToken(), default));
    }

    private async Task<TenantId> CreateTenant()
    {
        var tenant = new TenantId(Guid.NewGuid());
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')
            """);
        return tenant;
    }

    [Fact]
    public async Task OnlyCanonicalTokensAuthenticateWithRegisteredTenantAndScopes()
    {
        var a = await CreateTenant();
        var b = await CreateTenant();
        var first = await Issuer.IssueAsync(a, [Scopes.PaymentsRead]);
        var second = await Issuer.IssueAsync(b, [Scopes.PaymentsWrite]);
        var auth = new ApiCredentialAuthenticator(_store, TimeProvider.System);
        var token = first.TakeToken();
        var otherToken = second.TakeToken();
        Assert.Throws<InvalidOperationException>(() => first.TakeToken());
        var context = await auth.AuthenticateAsync(token, default);
        Assert.NotNull(context);
        Assert.Equal(a, context.Tenant.Id);
        Assert.Equal(a, context.Principal.TenantId);
        Assert.Equal(first.Client.ClientId, context.Principal.ClientId);
        Assert.Equal(Scopes.PaymentsRead, Assert.Single(context.ApiClient.Scopes));

        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        var alias = token[..^1] + alphabet[alphabet.IndexOf(token[^1]) | 1];
        string[] invalid = ["", new string('x', 1_000_000), "T" + token[1..], token[..^1], token + "=",
            token[..36] + "-" + token[37..], "tpk_z" + token[5..], token[..^1] + "+", alias,
            token[..37] + otherToken[37..], otherToken[..37] + token[37..],
            $"tpk_{Guid.NewGuid():N}_{token[37..]}"];
        foreach (var value in invalid)
            Assert.Null(await auth.AuthenticateAsync(value, default));

        Assert.False(await Issuer.RevokeAsync(b, first.Client.ClientId));
        Assert.NotNull(await auth.AuthenticateAsync(token, default));
        Assert.True(await Issuer.RevokeAsync(a, first.Client.ClientId));
        Assert.Null(await auth.AuthenticateAsync(token, default));
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tenants SET status = 'Suspended' WHERE id = {b.Value}");
        // ADR-011: suspension denies authorization after the credential proves identity.
        var suspended = await auth.AuthenticateAsync(otherToken, default);
        Assert.NotNull(suspended);
        Assert.Equal(b, suspended.Principal.TenantId);
        Assert.Equal(TenantStatus.Suspended, suspended.Tenant.Status);
    }

    [Fact]
    public async Task ConcurrentIssuanceStoresOnlyDistinctDigestsAndRejectsUnknownScopes()
    {
        var tenant = await CreateTenant();
        var issuer = Issuer;
        await Assert.ThrowsAsync<ArgumentException>(() => issuer.IssueAsync(tenant, [Scopes.PaymentsRead, "*"]));
        var issued = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ =>
            issuer.IssueAsync(tenant, [Scopes.PaymentsWrite])));
        Assert.Equal(16, issued.Select(i => i.Client.ClientId).Distinct().Count());
        await using var db = new PaymentsDbContext(postgres.Options);
        Assert.Equal(16, await db.Database.SqlQuery<int>($"""
            SELECT count(DISTINCT key_hash)::int AS "Value" FROM api_clients WHERE tenant_id = {tenant.Value}
            """).SingleAsync());
        foreach (var item in issued)
        {
            var token = item.TakeToken();
            Assert.Equal(80, token.Length);
            Assert.Equal($"tpk_{item.Client.ClientId:N}_", token[..37]);
            var secret = Base64Url.DecodeFromChars(token.AsSpan(37));
            var hash = await db.Database.SqlQuery<byte[]>($"""
                SELECT key_hash AS "Value" FROM api_clients WHERE client_id = {item.Client.ClientId}
                """).SingleAsync();
            Assert.False(hash.SequenceEqual(secret));
            Assert.True(hash.SequenceEqual(SHA256.HashData(secret)));
            var row = await db.Database.SqlQuery<string>($"""
                SELECT row_to_json(c)::text AS "Value" FROM api_clients c WHERE client_id = {item.Client.ClientId}
                """).SingleAsync();
            Assert.False(row.Contains(token[37..]) || row.Contains(Convert.ToHexStringLower(secret)));
            Assert.Equal(typeof(IssuedApiClient).FullName, item.ToString());
        }
    }

    [Fact]
    public async Task BearerUsesStoredTenantAndDistinguishesSuspensionFromAuthenticationFailure()
    {
        var tenant = await CreateTenant();
        var other = await CreateTenant();
        var issued = await Issuer.IssueAsync(tenant, [Scopes.PaymentsWrite]);
        var clock = TimeProvider.System;
        var retention = TimeSpan.FromDays(1);
        var payments = new PaymentIdempotencyService(postgres.Options,
            new PaymentPolicy(Money.Create(10000, "BRL")), clock, retention);
        var refunds = new RefundStore(postgres.Options, clock, retention);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(clock);
        builder.Services.AddSingleton<IPaymentCreator>(payments);
        builder.Services.AddSingleton<IPaymentReader>(payments);
        builder.Services.AddSingleton<IRefundRequester>(refunds);
        builder.Services.AddSingleton<IRefundReader>(refunds);
        builder.Services.AddSingleton<IApiCredentialStore>(_store);
        builder.Services.AddTriwayPayApi();
        await using var app = builder.Build();
        app.MapTriwayPayApi();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var token = issued.TakeToken();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.Add("X-Tenant-Id", other.Value.ToString());
        http.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var body = new { amountMinor = 1200, currency = "BRL", method = "pix", merchantReference = "order" };
        using var created = await http.PostAsJsonAsync("/v1/payments", body);
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("id").GetGuid();
        await using var db = new PaymentsDbContext(postgres.Options);
        Assert.Equal(tenant.Value, await db.Database.SqlQuery<Guid>($"""
            SELECT tenant_id AS "Value" FROM payments WHERE id = {id}
            """).SingleAsync());
        using var forbidden = await http.GetAsync($"/v1/payments/{id}");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        await Issuer.RevokeAsync(tenant, issued.Client.ClientId);
        using var denied = await http.PostAsJsonAsync("/v1/payments", body);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        var unauthorized = await denied.Content.ReadAsStringAsync();

        var valid = (await Issuer.IssueAsync(tenant, [Scopes.PaymentsWrite])).TakeToken();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tenants SET status = 'Suspended' WHERE id = {tenant.Value}");
        http.DefaultRequestHeaders.Remove("Idempotency-Key");
        http.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        string?[] failures = [null, "invalid", token, valid[..37] + token[37..], $"tpk_{Guid.NewGuid():N}_{valid[37..]}"];
        foreach (var value in failures)
        {
            http.DefaultRequestHeaders.Authorization = value is null ? null : new AuthenticationHeaderValue("Bearer", value);
            using var failure = await http.PostAsJsonAsync("/v1/payments", body);
            Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
            Assert.Equal("Bearer", Assert.Single(failure.Headers.WwwAuthenticate).Scheme);
            Assert.Equal(unauthorized, await failure.Content.ReadAsStringAsync());
        }

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", valid);
        using var suspended = await http.PostAsJsonAsync("/v1/payments", body);
        Assert.Equal(HttpStatusCode.Forbidden, suspended.StatusCode);
        Assert.Equal("application/problem+json", suspended.Content.Headers.ContentType?.MediaType);
        var problem = await suspended.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal(403, problem.GetProperty("status").GetInt32());
        Assert.Equal("tenant_suspended", problem.GetProperty("code").GetString());
        Assert.Equal("Forbidden", problem.GetProperty("title").GetString());
        Assert.Equal(["code", "status", "title", "type"], problem.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM payments WHERE tenant_id IN ({tenant.Value}, {other.Value})
            """).SingleAsync());
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM idempotency_records WHERE tenant_id IN ({tenant.Value}, {other.Value})
            """).SingleAsync());
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox WHERE tenant_id IN ({tenant.Value}, {other.Value})
            """).SingleAsync());
    }
}
