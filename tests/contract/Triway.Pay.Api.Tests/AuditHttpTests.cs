using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Audit;
using Triway.Pay.Modules.Audit.Application;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Api.Tests;

public sealed class AuditHttpTests : IDisposable
{
    private const string Log = "http-log";
    private static readonly TenantId TenantA = new(Guid.NewGuid());
    private static readonly TenantId TenantB = new(Guid.NewGuid());
    private readonly DevelopmentSigner signer = new("k1");
    private readonly DevelopmentCommitmentKey key = new();
    private readonly MemoryStore store = new();

    public void Dispose() => signer.Dispose();

    private async Task<(WebApplication App, HttpClient Http)> StartAsync(bool auditEnabled, int maxLeaves = 100_000)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddSingleton<ICredentialAuthenticator>(new Credentials());
        if (auditEnabled)
            builder.Services.AddSingleton(new GetAuditProof(store, key, Log, maxLeaves));
        builder.Services.AddTriwayPayApi();
        var app = builder.Build();
        app.MapTriwayPayApi();
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.Single()) });
    }

    private Guid Add(TenantId tenant)
    {
        var id = Guid.NewGuid();
        store.Add(new PendingAuditEvent(Log, AuditIngestion.TenantPseudonym(tenant.Value, key), id.ToString("N"),
            "PaymentCaptured", 1, DateTimeOffset.UnixEpoch, new string('a', 64)));
        return id;
    }

    private Task Checkpoint() => new CreateCheckpoint(store, signer, TimeProvider.System).ExecuteAsync(Log);

    private static async Task<HttpResponseMessage> GetAsync(HttpClient http, Guid id, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/audit/proofs/{id}");
        if (token != null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await http.SendAsync(request);
    }

    [Fact]
    public async Task ReturnsAProofThatVerifiesOfflineAndIsNeverCached()
    {
        var (app, http) = await StartAsync(true);
        using var _ = http;
        await using var __ = app;
        Add(TenantB);
        var id = Add(TenantA);
        await Checkpoint();

        using var response = await GetAsync(http, id, "audit-a");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
        var bytes = Convert.FromBase64String(root.GetProperty("event").GetString()!);
        var wire = root.GetProperty("proof");
        var proof = new Proof(wire.GetProperty("kind").GetString()!, wire.GetProperty("position").GetInt32(),
            wire.GetProperty("size").GetInt32(), [.. wire.GetProperty("nodes").EnumerateArray().Select(n => n.GetString()!)]);
        var checkpoint = JsonSerializer.Deserialize<Checkpoint>(root.GetProperty("checkpoint").GetRawText(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(VerificationResult.Valid, OfflineVerifier.Verify(bytes, proof, checkpoint,
            new Dictionary<string, byte[]> { [signer.KeyId] = signer.PublicKey }));
        Assert.DoesNotContain("PRIVATE", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnotherTenantsEventAndAnInvalidIdLookLikeNotFound()
    {
        var (app, http) = await StartAsync(true);
        using var _ = http;
        await using var __ = app;
        var other = Add(TenantB);
        await Checkpoint();

        using var cross = await GetAsync(http, other, "audit-a");
        using var unknown = await GetAsync(http, Guid.NewGuid(), "audit-a");
        using var malformed = await http.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/v1/audit/proofs/not-a-guid")
        { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", "audit-a") } });

        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
        Assert.Equal(await cross.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
        Assert.Equal(await cross.Content.ReadAsStringAsync(), await malformed.Content.ReadAsStringAsync());
        Assert.Equal(cross.Content.Headers.ContentType, malformed.Content.Headers.ContentType);
    }

    [Fact]
    public async Task TwoAuthenticatedTenantsEachSeeOnlyTheirOwnEvents()
    {
        var (app, http) = await StartAsync(true);
        using var _ = http;
        await using var __ = app;
        var idA = Add(TenantA);
        var idB = Add(TenantB);
        await Checkpoint();

        using var ownA = await GetAsync(http, idA, "audit-a");
        using var ownB = await GetAsync(http, idB, "audit-b");
        using var crossA = await GetAsync(http, idB, "audit-a");
        using var crossB = await GetAsync(http, idA, "audit-b");

        Assert.Equal(HttpStatusCode.OK, ownA.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ownB.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, crossA.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, crossB.StatusCode);
    }

    [Fact]
    public async Task EveryStatusOfTheRouteIsNeverCached()
    {
        var (app, http) = await StartAsync(true);
        using var _ = http;
        await using var __ = app;
        var pending = Add(TenantA);
        var responses = new List<HttpResponseMessage>
        {
            await GetAsync(http, pending, null),
            await GetAsync(http, pending, "payments-only"),
            await GetAsync(http, Guid.NewGuid(), "audit-a"),
            await GetAsync(http, pending, "audit-a"),
            await http.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/v1/audit/proofs/not-a-guid")
            { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", "audit-a") } })
        };
        await Checkpoint();
        store.Tamper(0);
        responses.Add(await GetAsync(http, pending, "audit-a"));

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound,
            HttpStatusCode.Conflict, HttpStatusCode.NotFound, HttpStatusCode.InternalServerError],
            responses.Select(r => r.StatusCode));
        Assert.All(responses, r =>
        {
            Assert.Equal("no-store", r.Headers.CacheControl?.ToString());
            r.Dispose();
        });
    }

    [Fact]
    public async Task ALogBeyondTheReconstructionLimitIsServiceUnavailable()
    {
        var (app, http) = await StartAsync(true, maxLeaves: 1);
        using var _ = http;
        await using var __ = app;
        Add(TenantA);
        var id = Add(TenantA);
        await Checkpoint();

        using var response = await GetAsync(http, id, "audit-a");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task AnEventNotYetCheckpointedIsConflictWithTheLag()
    {
        var (app, http) = await StartAsync(true);
        using var _ = http;
        await using var __ = app;
        var id = Add(TenantA);

        using var response = await GetAsync(http, id, "audit-a");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(1, body.RootElement.GetProperty("eventsBehind").GetInt32());
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("payments-only", HttpStatusCode.Forbidden)]
    public async Task RequiresTheAuditReadScope(string? token, HttpStatusCode expected)
    {
        var (app, http) = await StartAsync(true);
        using var _ = http;
        await using var __ = app;

        using var response = await GetAsync(http, Guid.NewGuid(), token);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task ReportsNotImplementedWhenAuditingIsNotRegistered()
    {
        var (app, http) = await StartAsync(false);
        using var _ = http;
        await using var __ = app;

        using var response = await GetAsync(http, Guid.NewGuid(), "audit-a");

        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    private sealed class Credentials : ICredentialAuthenticator
    {
        public Task<AuthenticatedContext?> AuthenticateAsync(string bearerToken, CancellationToken ct)
        {
            string[] scopes = bearerToken switch
            {
                "audit-a" or "audit-b" => [Scopes.AuditRead],
                "payments-only" => [Scopes.PaymentsRead],
                _ => []
            };
            if (scopes.Length == 0)
                return Task.FromResult<AuthenticatedContext?>(null);
            var tenantId = bearerToken == "audit-b" ? TenantB : TenantA;
            var client = new ApiClient(tenantId, Guid.NewGuid(), "fixture-reference", scopes, null);
            return Task.FromResult<AuthenticatedContext?>(new(Principal.FromAuthenticatedIdentity(tenantId, client.ClientId),
                client, new Tenant(tenantId, TenantStatus.Active)));
        }
    }

    private sealed class MemoryStore : IAuditLogStore
    {
        private readonly List<(PendingAuditEvent Input, byte[] Bytes, byte[] Hash)> rows = [];
        private StoredCheckpoint? latest;

        public void Tamper(int index)
        {
            var row = rows[index];
            var altered = (byte[])row.Bytes.Clone();
            altered[^3] ^= 1;
            rows[index] = row with { Bytes = altered };
        }

        public void Add(PendingAuditEvent input)
        {
            var bytes = input.At(rows.Count(r => r.Input.Tenant == input.Tenant) + 1).Encode();
            rows.Add((input, bytes, AuditEvent.LeafHash(bytes)));
        }

        public Task<AuditPosition> AppendAsync(PendingAuditEvent input, CancellationToken token = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<long>> FindDuplicatesAsync(string logId, string tenant, CancellationToken token = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SequenceGap>> FindGapsAsync(string logId, string tenant, CancellationToken token = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<AuditLeaf>> ReadLeavesAsync(string logId, int limit, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<AuditLeaf>>(rows.Take(limit).Select((r, i) => new AuditLeaf(i, r.Bytes, r.Hash)).ToList());

        public Task<AuditLeaf?> FindEventAsync(string logId, string tenant, string eventId, CancellationToken token = default)
        {
            int index = rows.FindIndex(r => r.Input.Tenant == tenant && r.Input.EventId == eventId);
            return Task.FromResult<AuditLeaf?>(index < 0 ? null : new AuditLeaf(index, rows[index].Bytes, rows[index].Hash));
        }

        public Task<StoredCheckpoint?> LatestAsync(string logId, CancellationToken token = default) => Task.FromResult(latest);

        public Task SaveAsync(StoredCheckpoint next, CancellationToken token = default)
        {
            latest = next;
            return Task.CompletedTask;
        }
    }
}
