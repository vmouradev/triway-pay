using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.Api;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class CredentialApiTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Path = "/v1/credentials";
    private readonly TenantId _tenant = new(Guid.NewGuid());
    private readonly TenantId _other = new(Guid.NewGuid());
    private readonly Clock _clock = new();
    private readonly Logs _logs = new();
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES
            ({_tenant.Value}, 'Active', 'test'), ({_other.Value}, 'Active', 'test')
            """);
    }

    private async Task Start(int? limit = null, int? cacheSeconds = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        if (cacheSeconds is { } fresh)
            builder.Configuration["Credentials:CacheSeconds"] = fresh.ToString();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(_logs);
        var services = builder.Services;
        services.AddSingleton(postgres.Options);
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton<IOperationalLog>(_logs);
        services.AddSingleton<Triway.Pay.Modules.Audit.IAuditCommitmentKey, Triway.Pay.Modules.Audit.DevelopmentCommitmentKey>();
        services.AddSingleton<IApiCredentialStore, ApiCredentialStore>();
        services.AddSingleton<ApiClientIssuer>();
        if (limit is { } max)
            services.AddSingleton(new CredentialLimits(max));
        services.AddTriwayPayApi();
        _app = builder.Build();
        _app.MapTriwayPayApi();
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) };
    }

    public async Task DisposeAsync()
    {
        _http?.Dispose();
        if (_app != null)
            await _app.DisposeAsync();
    }

    private async Task<(Guid Id, string Token)> Caller(TenantId tenant, params string[] scopes)
    {
        var issued = await _app.Services.GetRequiredService<ApiClientIssuer>().IssueAsync(tenant,
            scopes.Length == 0 ? [Scopes.CredentialsManage, Scopes.PaymentsRead, Scopes.PaymentsWrite] : scopes);
        return (issued.Client.ClientId, issued.TakeToken());
    }

    private Task<HttpResponseMessage> Send(string? token, string path, string? json = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (token != null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (json != null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return _http.SendAsync(request);
    }

    private Task<HttpResponseMessage> Issue(string? token, params string[] scopes) =>
        Send(token, Path, JsonSerializer.Serialize(new { scopes }));

    private async Task<HttpStatusCode> Probe(string token) =>
        (await Send(token, $"{Path}/{Guid.NewGuid()}/revoke")).StatusCode;

    private static async Task<JsonElement> Body(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task RequiresAuthenticationAndTheManageScope()
    {
        await Start();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Issue(null, Scopes.PaymentsRead)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Issue("tpk_invalid", Scopes.PaymentsRead)).StatusCode);
        var (_, plain) = await Caller(_tenant, Scopes.PaymentsRead, Scopes.PaymentsWrite);
        foreach (var path in new[] { Path, $"{Path}/{Guid.NewGuid()}/rotate", $"{Path}/{Guid.NewGuid()}/revoke" })
        {
            var denied = await Send(plain, path, path == Path ? """{"scopes":["payments:read"]}""" : null);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.True(denied.Headers.CacheControl?.NoStore);
        }
        Assert.Equal(0, await Count(_tenant) - 1);
    }

    [Fact]
    public async Task IssuesASubsetForTheCallerTenantAndTheSecretAppearsOnce()
    {
        await Start();
        var (callerId, token) = await Caller(_tenant);
        var created = await Body(await Issue(token, Scopes.PaymentsRead), HttpStatusCode.Created);
        var secret = created.GetProperty("token").GetString()!;
        var id = created.GetProperty("clientId").GetGuid();
        Assert.StartsWith($"tpk_{id:N}_", secret);
        Assert.Equal([Scopes.PaymentsRead], created.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(["clientId", "scopes", "token"], created.EnumerateObject().Select(p => p.Name).Order());

        await using var db = new PaymentsDbContext(postgres.Options);
        Assert.Equal(_tenant.Value, await db.Database.SqlQuery<Guid>($"""
            SELECT tenant_id AS "Value" FROM api_clients WHERE client_id = {id}
            """).SingleAsync());
        Assert.Equal(HttpStatusCode.Forbidden, await Probe(secret));
        Assert.Equal(callerId, await db.Database.SqlQuery<Guid>($"""
            SELECT actor_id AS "Value" FROM api_client_audit WHERE client_id = {id} AND kind = 'ApiClientIssued'
            """).SingleAsync());

        var rows = await db.Database.SqlQuery<string>($"""
            SELECT row_to_json(a)::text AS "Value" FROM api_client_audit a WHERE tenant_id = {_tenant.Value}
            UNION ALL SELECT row_to_json(c)::text FROM api_clients c WHERE tenant_id = {_tenant.Value}
            """).ToListAsync();
        Assert.DoesNotContain(rows, row => row.Contains(secret[37..]));
        Assert.DoesNotContain(_logs.Lines, line => line.Contains(secret[37..]));
    }

    [Fact]
    public async Task IgnoresTenantSuppliedByTheClient()
    {
        await Start();
        var (_, token) = await Caller(_tenant);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(token, Path, $$"""{"scopes":["payments:read"],"tenantId":"{{_other.Value}}"}""")).StatusCode);
        _http.DefaultRequestHeaders.Add("X-Tenant-Id", _other.Value.ToString());
        var created = await Body(await Issue(token, Scopes.PaymentsRead), HttpStatusCode.Created);
        await using var db = new PaymentsDbContext(postgres.Options);
        var id = created.GetProperty("clientId").GetGuid();
        Assert.Equal(_tenant.Value, await db.Database.SqlQuery<Guid>($"""
            SELECT tenant_id AS "Value" FROM api_clients WHERE client_id = {id}
            """).SingleAsync());
    }

    [Fact]
    public async Task DeniesEscalationOperationsAndMalformedRequestsWithoutEffect()
    {
        await Start();
        var (_, token) = await Caller(_tenant, Scopes.CredentialsManage, Scopes.PaymentsRead);
        var before = await Count(_tenant);
        foreach (var scopes in new[] { new[] { Scopes.LedgerRead }, ["ops:outbox:read"], ["bogus"], [], [Scopes.PaymentsRead, Scopes.WebhooksWrite] })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Issue(token, scopes)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(token, Path, "null")).StatusCode);
        foreach (var json in new[] { "{", """{"scopes":"payments:read"}""", """{"scopes":[1]}""", """{"scopes":[],"x":1}""" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Send(token, Path, json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(token, Path)).StatusCode);
        Assert.Equal(before, await Count(_tenant));

        // The caller holds the manage scope, so it may delegate it (documented in ADR-030).
        var delegated = await Body(await Issue(token, Scopes.CredentialsManage), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.NotFound, await Probe(delegated.GetProperty("token").GetString()!));
    }

    [Fact]
    public async Task OtherTenantsAndMissingCredentialsAreIndistinguishable()
    {
        await Start();
        var (_, token) = await Caller(_tenant);
        var (victim, victimToken) = await Caller(_other, Scopes.PaymentsRead);
        var missing = Guid.NewGuid();
        var responses = new List<(HttpStatusCode, string)>();
        foreach (var target in new[] { victim, missing })
            foreach (var action in new[] { "rotate", "revoke" })
            {
                var response = await Send(token, $"{Path}/{target}/{action}");
                responses.Add((response.StatusCode, await response.Content.ReadAsStringAsync()));
            }
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.NotFound, r.Item1));
        Assert.Single(responses.Select(r => r.Item2).Distinct());
        Assert.Equal(1, await Count(_other));
        Assert.Equal(HttpStatusCode.Forbidden, await Probe(victimToken));
    }

    [Fact]
    public async Task RotationKeepsScopesOldWorksDuringGraceAndNewWorks()
    {
        await Start();
        var (_, token) = await Caller(_tenant);
        var (oldId, oldToken) = await Caller(_tenant, Scopes.CredentialsManage, Scopes.PaymentsRead);
        var rotated = await Body(await Send(token, $"{Path}/{oldId}/rotate"), HttpStatusCode.OK);
        var newToken = rotated.GetProperty("token").GetString()!;
        Assert.NotEqual(oldId, rotated.GetProperty("clientId").GetGuid());
        Assert.Equal(oldId, rotated.GetProperty("previousClientId").GetGuid());
        Assert.Equal(24, rotated.GetProperty("graceHours").GetInt32());
        Assert.Equal([Scopes.CredentialsManage, Scopes.PaymentsRead],
            rotated.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()).Order());
        Assert.Equal(HttpStatusCode.NotFound, await Probe(oldToken));
        Assert.Equal(HttpStatusCode.NotFound, await Probe(newToken));

        _clock.Advance(TimeSpan.FromHours(23));
        Assert.Equal(HttpStatusCode.NotFound, await Probe(oldToken));
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(HttpStatusCode.Unauthorized, await Probe(oldToken));
        Assert.Equal(HttpStatusCode.NotFound, await Probe(newToken));

        await using var db = new PaymentsDbContext(postgres.Options);
        var audit = await db.Database.SqlQuery<Guid>($"""
            SELECT actor_id AS "Value" FROM api_client_audit WHERE client_id = {oldId} AND kind = 'ApiClientRotated'
            """).SingleAsync();
        Assert.NotEqual(Guid.Empty, audit);
        Assert.DoesNotContain(_logs.Lines, line => line.Contains(newToken[37..]) || line.Contains(oldToken[37..]));
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("168", true)]
    [InlineData("-1", false)]
    [InlineData("169", false)]
    [InlineData("1.5", false)]
    [InlineData("\"2\"", false)]
    [InlineData("99999999999", false)]
    public async Task GraceHoursMustBeBetweenZeroAnd168(string value, bool valid)
    {
        await Start();
        var (_, token) = await Caller(_tenant);
        var (id, _) = await Caller(_tenant, Scopes.PaymentsRead);
        var response = await Send(token, $"{Path}/{id}/rotate", $$"""{"graceHours":{{value}}}""");
        Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.BadRequest, response.StatusCode);
        if (!valid)
            Assert.Equal(2, await Count(_tenant));
    }

    [Fact]
    public async Task ZeroGraceInvalidatesTheOldCredentialImmediatelyAndUnknownFieldsAreRejected()
    {
        await Start();
        var (callerId, token) = await Caller(_tenant);
        var (oldId, oldToken) = await Caller(_tenant, Scopes.CredentialsManage);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(token, $"{Path}/{oldId}/rotate", """{"grace":1}""")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(token, $"{Path}/{oldId}/rotate", """{"graceHours":0}""")).StatusCode);
        Assert.Equal(callerId, await Actor(oldId, "ApiClientRotated"));
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await Probe(oldToken));
    }

    [Fact]
    public async Task RevokeInvalidatesAndRotatingARevokedCredentialConflicts()
    {
        await Start();
        var (callerId, token) = await Caller(_tenant);
        var (id, target) = await Caller(_tenant, Scopes.CredentialsManage);
        var revoked = await Send(token, $"{Path}/{id}/revoke");
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.True(revoked.Headers.CacheControl?.NoStore);
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await Probe(target));
        Assert.Equal(HttpStatusCode.Conflict, (await Send(token, $"{Path}/{id}/rotate")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(token, $"{Path}/{id}/revoke")).StatusCode);
        Assert.Equal(callerId, await Actor(id, "ApiClientRevoked"));
    }

    [Fact]
    public async Task RevokeAndRotateDropTheCachedCredentialOnThisInstance()
    {
        await Start(cacheSeconds: 30);
        var (_, token) = await Caller(_tenant);
        var (revokedId, revokedToken) = await Caller(_tenant, Scopes.CredentialsManage);
        var (rotatedId, rotatedToken) = await Caller(_tenant, Scopes.CredentialsManage);
        Assert.Equal(HttpStatusCode.NotFound, await Probe(revokedToken));
        Assert.Equal(HttpStatusCode.NotFound, await Probe(rotatedToken));

        Assert.Equal(HttpStatusCode.NoContent, (await Send(token, $"{Path}/{revokedId}/revoke")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(token, $"{Path}/{rotatedId}/rotate", "{\"graceHours\":0}")).StatusCode);
        _clock.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(HttpStatusCode.Unauthorized, await Probe(revokedToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await Probe(rotatedToken));
    }

    [Fact]
    public async Task EnforcesTheActiveCredentialLimitPerTenantWithoutEffect()
    {
        await Start(limit: 3);
        var (_, token) = await Caller(_tenant);
        await Caller(_other);
        Assert.Equal(HttpStatusCode.Created, (await Issue(token, Scopes.PaymentsRead)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Issue(token, Scopes.PaymentsRead)).StatusCode);
        var denied = await Issue(token, Scopes.PaymentsRead);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, denied.StatusCode);
        Assert.DoesNotContain("tpk_", await denied.Content.ReadAsStringAsync());
        Assert.Equal(3, await Count(_tenant));
        Assert.Equal(HttpStatusCode.Created, (await Issue((await Caller(_other)).Token, Scopes.PaymentsRead)).StatusCode);
    }

    [Fact]
    public async Task ConcurrentIssuanceNeverExceedsTheLimit()
    {
        await Start(limit: 5);
        var (_, token) = await Caller(_tenant);
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Issue(token, Scopes.PaymentsRead)));
        Assert.Equal(4, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(5, await Count(_tenant));
    }

    [Fact]
    public async Task ExpiredCredentialsDoNotCountAgainstTheLimit()
    {
        await Start(limit: 2);
        var (_, token) = await Caller(_tenant);
        var (id, _) = await Caller(_tenant, Scopes.PaymentsRead);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Issue(token, Scopes.PaymentsRead)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(token, $"{Path}/{id}/revoke")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Issue(token, Scopes.PaymentsRead)).StatusCode);
    }

    [Fact]
    public async Task RotationNeverGrantsScopesTheCallerLacksAndHidesWhy()
    {
        await Start();
        var (_, weak) = await Caller(_tenant, Scopes.CredentialsManage);
        var (strong, _) = await Caller(_tenant, Scopes.PaymentsWrite, Scopes.PaymentsRead);
        var (ops, _) = await Caller(_tenant, Scopes.PaymentsRead);
        await using (var db = new PaymentsDbContext(postgres.Options))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE api_clients SET scopes = ARRAY['ops:outbox:read'] WHERE client_id = {ops}
                """);
        var before = await Count(_tenant);
        var responses = new List<(HttpStatusCode, string)>();
        foreach (var target in new[] { strong, ops, Guid.NewGuid() })
        {
            var response = await Send(weak, $"{Path}/{target}/rotate");
            responses.Add((response.StatusCode, await response.Content.ReadAsStringAsync()));
        }
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.NotFound, r.Item1));
        Assert.Single(responses.Select(r => r.Item2).Distinct());
        Assert.Equal(before, await Count(_tenant));

        // The caller may rotate credentials whose scopes it holds, including its own.
        var (_, full) = await Caller(_tenant, Scopes.CredentialsManage, Scopes.PaymentsWrite, Scopes.PaymentsRead);
        Assert.Equal(HttpStatusCode.OK, (await Send(full, $"{Path}/{strong}/rotate")).StatusCode);
        var (self, own) = await Caller(_tenant);
        Assert.Equal(HttpStatusCode.OK, (await Send(own, $"{Path}/{self}/rotate")).StatusCode);
    }

    [Fact]
    public async Task ChainedRotationsRespectTheActiveLimitAndRevocationFreesRoom()
    {
        await Start(limit: 3);
        var (first, token) = await Caller(_tenant);
        var ids = new List<Guid> { first };
        for (var i = 0; i < 2; i++)
        {
            var next = await Body(await Send(token, $"{Path}/{ids[^1]}/rotate"), HttpStatusCode.OK);
            ids.Add(next.GetProperty("clientId").GetGuid());
            token = next.GetProperty("token").GetString()!;
        }
        Assert.Equal(3, await Count(_tenant));
        var denied = await Send(token, $"{Path}/{ids[^1]}/rotate");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, denied.StatusCode);
        Assert.Equal(3, await Count(_tenant));
        Assert.Equal(HttpStatusCode.OK, (await Send(token, $"{Path}/{ids[^1]}/rotate", """{"graceHours":0}""")).StatusCode);
        Assert.Equal(3, await Count(_tenant));
    }

    [Fact]
    public async Task RevocationRestoresRoomForRotation()
    {
        await Start(limit: 2);
        var (first, token) = await Caller(_tenant);
        var next = await Body(await Send(token, $"{Path}/{first}/rotate"), HttpStatusCode.OK);
        var second = next.GetProperty("clientId").GetGuid();
        token = next.GetProperty("token").GetString()!;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(token, $"{Path}/{second}/rotate")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(token, $"{Path}/{first}/revoke")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(token, $"{Path}/{second}/rotate")).StatusCode);
    }

    [Fact]
    public async Task RotationValidatesAnyBodyInsteadOfDiscardingIt()
    {
        await Start();
        var (_, token) = await Caller(_tenant);
        var (id, _) = await Caller(_tenant, Scopes.PaymentsRead);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(token, $"{Path}/{id}/rotate", "")).StatusCode);
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Path}/{id}/rotate")
        {
            Content = new StringContent("""{"graceHours":0}""", Encoding.UTF8, "text/plain")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.SendAsync(request)).StatusCode);
        Assert.Equal(1, await Count(_tenant) - 1);
    }

    private async Task<int> Count(TenantId tenant)
    {
        await using var db = new PaymentsDbContext(postgres.Options);
        var now = _clock.GetUtcNow();
        return await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM api_clients
            WHERE tenant_id = {tenant.Value} AND (revoked_at IS NULL OR revoked_at > {now})
            """).SingleAsync();
    }

    private async Task<Guid> Actor(Guid clientId, string kind)
    {
        await using var db = new PaymentsDbContext(postgres.Options);
        return await db.Database.SqlQuery<Guid>($"""
            SELECT actor_id AS "Value" FROM api_client_audit WHERE client_id = {clientId} AND kind = {kind}
            """).SingleAsync();
    }

    private sealed class Clock : TimeProvider
    {
        private TimeSpan _offset;
        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + _offset;
        public void Advance(TimeSpan by) => _offset += by;
    }

    private sealed class Logs : ILoggerProvider, ILogger, IOperationalLog
    {
        private readonly ConcurrentQueue<string> _lines = new();
        public IEnumerable<string> Lines => _lines;
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => _lines.Enqueue(formatter(state, exception) + exception);
        public void Error(string eventName, IReadOnlyDictionary<string, string> fields) =>
            _lines.Enqueue(eventName + string.Join(',', fields.Values));
    }
}
