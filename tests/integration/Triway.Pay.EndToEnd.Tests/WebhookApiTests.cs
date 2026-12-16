using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Triway.Pay.Api;
using Triway.Pay.Host;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class WebhookApiTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Path = "/v1/webhook-endpoints";
    private const string Url = "https://8.8.8.8/hook";
    private readonly TenantId _tenant = new(Guid.NewGuid());
    private readonly TenantId _other = new(Guid.NewGuid());
    private readonly Log _log = new();
    private readonly Probe _probe = new();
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

    private async Task Start(bool secrets = true, IKeyEncryptionKey? kek = null, TimeProvider? clock = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration["Psp:Mode"] = secrets ? "Fake" : "disabled";
        var services = builder.Services;
        services.AddSingleton(postgres.Options);
        services.AddSingleton(clock ?? TimeProvider.System);
        services.AddSingleton<IOperationalLog>(_log);
        services.AddSingleton<Triway.Pay.Modules.Audit.IAuditCommitmentKey, Triway.Pay.Modules.Audit.DevelopmentCommitmentKey>();
        services.AddSingleton<IApiCredentialStore, ApiCredentialStore>();
        services.AddSingleton<ApiClientIssuer>();
        services.AddTriwayPayApi();
        HostComposition.AddWebhooks(builder);
        HostComposition.AddOutboxRelay(builder);
        services.RemoveAll<IHostedService>();
        services.AddSingleton<IWebhookTransport>(_probe);
        if (kek != null)
            services.AddSingleton(kek);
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

    private async Task Authorize(TenantId tenant, params string[] scopes)
    {
        var issued = await _app.Services.GetRequiredService<ApiClientIssuer>().IssueAsync(tenant,
            scopes.Length == 0 ? ["webhooks:read", "webhooks:write"] : scopes);
        _http.DefaultRequestHeaders.Authorization = new("Bearer", issued.TakeToken());
    }

    private Task<HttpResponseMessage> Create(string url = Url) =>
        _http.PostAsJsonAsync(Path, new { url, eventTypes = new[] { "PaymentCaptured" } });

    private static async Task<JsonElement> Issued(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Contains(response.Headers.Pragma, p => p.Name == "no-cache");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var prefixed = body.GetProperty("secret").GetProperty("value").GetString()!.StartsWith("whsec_", StringComparison.Ordinal);
        Assert.True(prefixed);
        return body;
    }

    [Fact]
    public async Task RequiresExplicitScopesAndHidesOtherTenants()
    {
        await Start();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Create()).StatusCode);
        await Authorize(_tenant, Scopes.PaymentsWrite);
        Assert.Equal(HttpStatusCode.Forbidden, (await Create()).StatusCode);
        await Authorize(_tenant, "webhooks:read");
        Assert.Equal(HttpStatusCode.Forbidden, (await Create()).StatusCode);
        await Authorize(_tenant, "webhooks:write");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync(Path)).StatusCode);
        var body = await Issued(await Create());
        var path = $"{Path}/{body.GetProperty("id")}";
        var key = body.GetProperty("secret").GetProperty("keyId");
        await Authorize(_other);
        Assert.Empty(await _http.GetFromJsonAsync<JsonElement[]>(Path) ?? throw new InvalidOperationException());
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync(path + "/secrets", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"{path}/secrets/{key}")).StatusCode);
    }

    [Fact]
    public async Task RejectsUnsafeDestinationsAndInvalidJsonBeforeInsertion()
    {
        await Start();
        await Authorize(_tenant);
        foreach (var url in new[] { "http://example.org", "https://10.1.2.3", "https://[::1]", "https://user@example.org" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Create(url)).StatusCode);
        foreach (var json in new[]
        {
            """{"url":"https://example.org","eventTypes":[]}""",
            """{"url":"https://example.org","eventTypes":["bad type"]}""",
            """{"url":"https://example.org","eventTypes":["ok"],"tenantId":"x"}""",
            """{"url":"https://example.org","URL":"https://example.org","eventTypes":["ok"]}"""
        })
            Assert.Equal(HttpStatusCode.BadRequest,
                (await _http.PostAsync(Path, new StringContent(json, Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Create(Url + new string('a', 16384))).StatusCode);
        Assert.Empty((await _http.GetFromJsonAsync<JsonElement[]>(Path))!);
    }

    [Fact]
    public async Task LimitIsAtomicAndPerTenant()
    {
        await Start();
        await Authorize(_tenant);
        var responses = await Task.WhenAll(Enumerable.Range(0, 22).Select(_ => Create("https://hooks.example.invalid")));
        Assert.Equal(20, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(2, responses.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));
        Assert.Equal(20, (await _http.GetFromJsonAsync<JsonElement[]>(Path))!.Length);
        await Authorize(_other);
        await Issued(await Create());
    }

    [Fact]
    public async Task UnavailableSecretsPreventWrites()
    {
        await Start(secrets: false);
        await Authorize(_tenant);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Create()).StatusCode);
        Assert.Empty((await _http.GetFromJsonAsync<JsonElement[]>(Path))!);
        var path = $"{Path}/{Guid.NewGuid()}/secrets";
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _http.PostAsync(path, null)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _http.DeleteAsync(path + "/missing")).StatusCode);
    }

    [Fact]
    public async Task FailedFirstIssueIsGenericAndRotationRepairsEndpoint()
    {
        using var kek = new RecoverableKek();
        await Start(kek: kek);
        await Authorize(_tenant);
        var response = await Create();
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("Webhook secret unavailable", await response.Content.ReadAsStringAsync());
        var endpoint = Assert.Single((await _http.GetFromJsonAsync<JsonElement[]>(Path))!);
        Assert.Equal(new[] { "endpointId", "tenantId" }, Assert.Single(_log.Fields).Keys.Order());
        kek.Available = true;
        await Issued(await _http.PostAsync($"{Path}/{endpoint.GetProperty("id")}/secrets", null));
    }

    [Fact]
    public async Task OneTimeSecretSignsPendingOutboxDeliveryAndOverlapsUntilRetired()
    {
        await Start();
        await Authorize(_tenant);
        var response = await Create();
        var created = await Issued(response);
        var id = created.GetProperty("id").GetGuid();
        var path = $"{Path}/{id}";
        Assert.Equal(path, response.Headers.Location?.OriginalString);
        var secret = created.GetProperty("secret");
        var value = secret.GetProperty("value").GetString()!;
        var kid = secret.GetProperty("keyId").GetString()!;
        foreach (var item in new[] { await _http.GetFromJsonAsync<JsonElement>(path),
                     Assert.Single((await _http.GetFromJsonAsync<JsonElement[]>(Path))!) })
        {
            Assert.Equal(new[] { "disabledAt", "disabledReason", "enabled", "eventTypes", "id", "url" }, item.EnumerateObject().Select(p => p.Name).Order());
            Assert.Equal(Url, item.GetProperty("url").GetString());
            Assert.True(item.GetProperty("enabled").GetBoolean());
            Assert.Equal("PaymentCaptured", item.GetProperty("eventTypes")[0].GetString());
        }

        await using var db = new PaymentsDbContext(postgres.Options);
        var eventId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO outbox (event_id, tenant_id, type, version, aggregate_id, aggregate_version, payload, created_at, next_attempt_at)
            VALUES ({eventId}, {_tenant.Value}, 'PaymentCaptured', 1, {Guid.NewGuid()}, 2, jsonb_build_object(), now(), now())
            """);
        var services = _app.Services;
        Assert.True(await services.GetRequiredService<OutboxRelay>().DispatchNextAsync(_tenant));
        Assert.Equal(id, await db.Database.SqlQuery<Guid>($"""
            SELECT endpoint_id AS "Value" FROM webhook_deliveries
            WHERE tenant_id = {_tenant.Value} AND event_id = {eventId.ToString()} AND state = 'Pending'
            """).SingleAsync());
        Assert.Equal(1, await services.GetRequiredService<WebhookDeliveryProcessor>().RunBatchAsync(_tenant.Value, 1));
        var key = new WebhookKey(kid, WebEncoders.Base64UrlDecode(value[6..]));
        Assert.Equal(WebhookVerificationResult.Valid, Verify(new Ring(key)));

        var keys = path + "/secrets";
        var old = keys + "/" + kid;
        Assert.Equal(HttpStatusCode.Conflict, (await _http.DeleteAsync(old)).StatusCode);
        var rotated = await Issued(await _http.PostAsync(keys, null));
        var next = rotated.GetProperty("secret").GetProperty("value").GetString()!;
        Assert.True(value != next);
        var provider = services.GetRequiredService<IWebhookKeyringProvider>();
        Assert.Equal(WebhookVerificationResult.Valid, Verify((await provider.GetAsync(_tenant.Value, id))!));
        var conflict = await _http.DeleteAsync(old);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.DoesNotContain("whsec_", await conflict.Content.ReadAsStringAsync());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_endpoint_secrets SET created_at = created_at - interval '25 hours'
            WHERE tenant_id = {_tenant.Value} AND endpoint_id = {id}
            """);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync(old)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync(old)).StatusCode);
        Assert.Equal(WebhookVerificationResult.UnknownKey, Verify((await provider.GetAsync(_tenant.Value, id))!));
        Assert.Equal(3, _log.Fields.Count);
        Assert.All(_log.Fields.Take(2), fields => Assert.Equal(new[] { "endpointId", "keyId", "tenantId" }, fields.Keys.Order()));
        Assert.Equal(new[] { "endpointId", "keyId", "retiredMode", "tenantId" }, _log.Fields.Last().Keys.Order());
        Assert.Equal("Scheduled", _log.Fields.Last()["retiredMode"]);
        var leaked = _log.Messages.Any(s => s.Contains(value) || s.Contains(next) || s.Contains(Url));
        Assert.False(leaked);

        WebhookVerificationResult Verify(IWebhookKeyring ring) =>
            new WebhookVerifier(ring, TimeProvider.System).Verify(eventId.ToString(), _probe.Body, _probe.Signature);
    }

    [Fact]
    public async Task EnableRequiresWriteAndHidesMissingAndForeignEndpoints()
    {
        await Start();
        await Authorize(_tenant);
        var id = (await Issued(await Create())).GetProperty("id");
        var enable = $"{Path}/{id}/enable";
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"{Path}/{Guid.NewGuid()}/enable", null)).StatusCode);
        await Authorize(_other);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync(enable, null)).StatusCode);
        await Authorize(_tenant, "webhooks:read");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.PostAsync(enable, null)).StatusCode);
    }

    [Fact]
    public async Task ContinuousFailuresNotifyOnlyOtherSubscribersAndEnableRestoresDelivery()
    {
        await Start();
        await Authorize(_tenant);
        _probe.FailingUrl = Url;
        const string notice = "WebhookEndpointDisabled";
        var failed = await Issued(await _http.PostAsJsonAsync(Path, new { url = Url, eventTypes = new[] { "PaymentCaptured", notice } }));
        var id = failed.GetProperty("id").GetGuid();
        var path = $"{Path}/{id}";
        var observer = await Issued(await _http.PostAsJsonAsync(Path, new { url = Url + "/observer", eventTypes = new[] { notice } }));
        var tenant = _tenant.Value;
        var services = _app.Services;
        var relay = services.GetRequiredService<OutboxRelay>();
        var worker = services.GetRequiredService<WebhookDeliveryProcessor>();
        await using var db = new PaymentsDbContext(postgres.Options);

        async Task Capture()
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO outbox (event_id, tenant_id, type, version, aggregate_id, aggregate_version, payload, created_at, next_attempt_at)
                VALUES ({Guid.NewGuid()}, {tenant}, 'PaymentCaptured', 1, {Guid.NewGuid()}, 2, jsonb_build_object(), now(), now())
                """);
            Assert.True(await relay.DispatchNextAsync(_tenant));
        }

        for (var i = 0; i < 11; i++)
            await Capture();
        Assert.Equal(9, await worker.RunBatchAsync(tenant, 9));
        var enable = path + "/enable";
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsync(enable, null)).StatusCode);
        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_endpoints SET failure_streak_started_at = now() - interval '5 days'
            WHERE tenant_id = {tenant} AND id = {id} AND enabled AND failure_streak_count = 9
            """));
        Assert.Equal(1, await worker.RunBatchAsync(tenant, 1));
        var log = _log.Fields.Last();
        Assert.Equal(new[] { "endpointId", "reason", "tenantId" }, log.Keys.Order());
        Assert.Equal("ConsecutiveFailures", log["reason"]);
        Assert.Equal(id.ToString(), log["endpointId"]);
        Assert.Equal(tenant.ToString(), log["tenantId"]);
        var read = await _http.GetFromJsonAsync<JsonElement>(path);
        var listed = Assert.Single((await _http.GetFromJsonAsync<JsonElement[]>(Path))!, x => x.GetProperty("id").GetGuid() == id);
        Assert.Equal(read.GetRawText(), listed.GetRawText());
        Assert.False(read.GetProperty("enabled").GetBoolean());
        Assert.Equal("ConsecutiveFailures", read.GetProperty("disabledReason").GetString());
        var disabledAt = read.GetProperty("disabledAt").GetDateTimeOffset();
        Assert.Equal(1, await worker.RunBatchAsync(tenant, 5));
        var history = await _http.GetFromJsonAsync<JsonElement>(path + "/deliveries?state=Failed");
        var failures = history.GetProperty("items");
        Assert.Equal(11, failures.GetArrayLength());
        var post = $"{path}/deliveries/{failures[0].GetProperty("id")}/redeliver";
        Assert.Equal(HttpStatusCode.Conflict, (await _http.PostAsync(post, null)).StatusCode);

        Assert.True(await relay.DispatchNextAsync(_tenant));
        await Capture();
        Assert.Equal(1, await worker.RunBatchAsync(tenant, 5));
        using var envelope = JsonDocument.Parse(_probe.Body);
        var message = envelope.RootElement;
        Assert.Equal(notice, message.GetProperty("type").GetString());
        var data = message.GetProperty("data");
        Assert.Equal(new[] { "disabledAt", "endpointId", "reason" }, data.EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal(id, data.GetProperty("endpointId").GetGuid());
        Assert.Equal(disabledAt, data.GetProperty("disabledAt").GetDateTimeOffset());
        Assert.Equal("ConsecutiveFailures", data.GetProperty("reason").GetString());
        Assert.DoesNotContain(Url, message.GetRawText());
        Verify(observer, message);

        var enabled = await _http.PostAsync(enable, null);
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        var summary = await enabled.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(summary.GetProperty("enabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("disabledAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("disabledReason").ValueKind);
        var repeated = await _http.PostAsync(enable, null);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(summary.GetRawText(), await repeated.Content.ReadAsStringAsync());
        Assert.True(await db.Database.SqlQuery<bool>($"""
            SELECT failure_streak_count = 0 AND failure_streak_started_at IS NULL AS "Value"
            FROM webhook_endpoints WHERE tenant_id = {tenant} AND id = {id}
            """).SingleAsync());
        _probe.FailingUrl = null;
        await Capture();
        Assert.Equal(1, await worker.RunBatchAsync(tenant, 5));
        using var resumed = JsonDocument.Parse(_probe.Body);
        Assert.Equal("PaymentCaptured", resumed.RootElement.GetProperty("type").GetString());
        Verify(failed, resumed.RootElement);

        void Verify(JsonElement registration, JsonElement body)
        {
            var secret = registration.GetProperty("secret");
            var key = new WebhookKey(secret.GetProperty("keyId").GetString()!,
                WebEncoders.Base64UrlDecode(secret.GetProperty("value").GetString()![6..]));
            Assert.Equal(WebhookVerificationResult.Valid, new WebhookVerifier(new Ring(key), TimeProvider.System)
                .Verify(body.GetProperty("eventId").GetString()!, _probe.Body, _probe.Signature));
        }
    }

    private sealed class Ring(WebhookKey key) : IWebhookKeyring
    {
        public WebhookKey GetCurrentSigningKey() => key;
        public WebhookKey? FindVerificationKey(string keyId) => keyId == key.KeyId ? key : null;
    }

    private sealed class Probe : IWebhookTransport
    {
        public string? FailingUrl;
        public byte[] Body = [];
        public string Signature = "";
        public Task<WebhookSendResult> SendAsync(ValidatedDestination destination, string eventId,
            ReadOnlyMemory<byte> body, string signatureHeader, CancellationToken cancellationToken)
        {
            Body = body.ToArray();
            Signature = signatureHeader;
            return Task.FromResult(destination.Uri.OriginalString == FailingUrl
                ? WebhookSendResult.PermanentFailure : WebhookSendResult.Delivered);
        }
    }

    private sealed class Log : IOperationalLog
    {
        public readonly ConcurrentQueue<IReadOnlyDictionary<string, string>> Fields = new();
        public readonly ConcurrentQueue<string> Messages = new();
        public void Error(string eventName, IReadOnlyDictionary<string, string> fields)
        {
            Fields.Enqueue(fields);
            Messages.Enqueue(eventName + string.Join(" ", fields.Values));
        }
    }

    [Fact]
    public async Task ImmediateRetirementRejectsOldSignaturesAndSignsNextDeliveryWithCurrent()
    {
        await Start();
        await Authorize(_tenant);
        var created = await Issued(await Create());
        var id = created.GetProperty("id").GetGuid();
        var path = $"{Path}/{id}/secrets";
        var old = $"{path}/{created.GetProperty("secret").GetProperty("keyId")}";
        var immediate = old + "?immediate=true";
        Assert.Equal(HttpStatusCode.Conflict, (await _http.DeleteAsync(immediate)).StatusCode);

        var services = _app.Services;
        var provider = services.GetRequiredService<IWebhookKeyringProvider>();
        var original = (await provider.GetAsync(_tenant.Value, id))!;
        var signature = new WebhookSigner(original, TimeProvider.System).Sign("evt", [42]);
        var current = (await Issued(await _http.PostAsync(path, null))).GetProperty("secret");
        await Authorize(_other);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync(immediate)).StatusCode);
        await Authorize(_tenant, "webhooks:read");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.DeleteAsync(immediate)).StatusCode);
        await Authorize(_tenant, "webhooks:write");
        foreach (var invalid in new[] { "1", "", "yes", "true&immediate=false" })
            Assert.Equal(HttpStatusCode.BadRequest, (await _http.DeleteAsync(old + "?immediate=" + invalid)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _http.DeleteAsync(old)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _http.DeleteAsync(old + "?immediate=false")).StatusCode);
        Assert.Equal(WebhookVerificationResult.Valid, await VerifyOld());
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync(immediate)).StatusCode);
        Assert.Equal("Immediate", _log.Fields.Last()["retiredMode"]);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync(immediate)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync(path + "/missing?immediate=true")).StatusCode);
        Assert.Equal(WebhookVerificationResult.UnknownKey, await VerifyOld());

        await services.GetRequiredService<IWebhookDeliveryStore>().EnqueueAsync(
            new(_tenant.Value, "evt", Url, [42], DateTimeOffset.UnixEpoch, id));
        Assert.Equal(1, await services.GetRequiredService<WebhookDeliveryProcessor>().RunBatchAsync(_tenant.Value, 1));
        var key = new WebhookKey(current.GetProperty("keyId").GetString()!,
            WebEncoders.Base64UrlDecode(current.GetProperty("value").GetString()![6..]));
        Assert.Equal(WebhookVerificationResult.Valid,
            new WebhookVerifier(new Ring(key), TimeProvider.System).Verify("evt", _probe.Body, _probe.Signature));

        async Task<WebhookVerificationResult> VerifyOld() =>
            new WebhookVerifier((await provider.GetAsync(_tenant.Value, id))!, TimeProvider.System)
                .Verify("evt", [42], signature);
    }

    private sealed class OffsetClock(int hours) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddHours(hours);
    }

    [Theory]
    [InlineData(23, 2, HttpStatusCode.Conflict)]
    [InlineData(25, -2, HttpStatusCode.NoContent)]
    [InlineData(167, 2, HttpStatusCode.NoContent)]
    [InlineData(169, -2, HttpStatusCode.NotFound)]
    public async Task RetirementUsesDatabaseTimeDespiteClockSkew(int ageHours, int skewHours, HttpStatusCode expected)
    {
        await Start(clock: new OffsetClock(skewHours));
        await Authorize(_tenant);
        var created = await Issued(await Create());
        var id = created.GetProperty("id").GetGuid();
        var path = $"{Path}/{id}/secrets";
        var old = created.GetProperty("secret").GetProperty("keyId").GetString()!;
        await Issued(await _http.PostAsync(path, null));
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_endpoint_secrets SET created_at = now() - {TimeSpan.FromHours(ageHours)}
                - CASE WHEN key_id = {old} THEN interval '1 day' ELSE interval '0' END
            WHERE tenant_id = {_tenant.Value} AND endpoint_id = {id}
            """);
        Assert.Equal(expected, (await _http.DeleteAsync($"{path}/{old}")).StatusCode);
    }

    [Fact]
    public async Task RepeatedExpiredDeletesReturn404WithoutLoggingOrRetiring()
    {
        await Start();
        await Authorize(_tenant);
        var created = await Issued(await Create());
        var id = created.GetProperty("id").GetGuid();
        var path = $"{Path}/{id}/secrets";
        await Issued(await _http.PostAsync(path, null));
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_endpoint_secrets SET created_at = created_at - {WebhookSecretPolicy.MaxOverlap}
            WHERE tenant_id = {_tenant.Value} AND endpoint_id = {id}
            """);
        var old = created.GetProperty("secret").GetProperty("keyId");
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"{path}/{old}?immediate=true")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"{path}/{old}")).StatusCode);
        Assert.Equal(2, _log.Fields.Count);
        Assert.DoesNotContain(_log.Fields, fields => fields.ContainsKey("retiredMode"));
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM webhook_endpoint_secrets
            WHERE tenant_id = {_tenant.Value} AND endpoint_id = {id}
              AND retired_at IS NULL AND retired_mode IS NULL
            """).SingleAsync());
        Assert.Single(await _app.Services.GetRequiredService<IWebhookSecretStore>()
            .ListValidKeysAsync(_tenant.Value, id));
    }

    [Fact]
    public async Task RotationIsCappedAtFiveValidKeysPerEndpointWith409()
    {
        await Start();
        await Authorize(_tenant);
        var endpoint = await Issued(await Create());
        var secrets = $"{Path}/{endpoint.GetProperty("id")}/secrets";
        for (var i = 0; i < 4; i++)
            await Issued(await _http.PostAsync(secrets, null));
        var rejected = await _http.PostAsync(secrets, null);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.DoesNotContain("whsec_", await rejected.Content.ReadAsStringAsync());
        var keys = await _app.Services.GetRequiredService<IWebhookSecretStore>()
            .ListValidKeysAsync(_tenant.Value, Guid.Parse(endpoint.GetProperty("id").GetString()!));
        Assert.Equal(5, keys.Length);
    }

    [Fact]
    public async Task SuspendedTenantCannotReenableDisabledEndpoint()
    {
        await Start();
        await Authorize(_tenant, "webhooks:write");
        var id = (await Issued(await Create())).GetProperty("id").GetGuid();
        var tenant = _tenant.Value;
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_endpoints SET enabled = false, disabled_at = now()
            WHERE tenant_id = {tenant} AND id = {id};
            UPDATE tenants SET status = 'Suspended' WHERE id = {tenant};
            """);

        using var response = await _http.PostAsync($"{Path}/{id}/enable", null);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(await db.Database.SqlQuery<bool>($"""
            SELECT enabled AS "Value" FROM webhook_endpoints WHERE tenant_id = {tenant} AND id = {id}
            """).SingleAsync());
    }

    [Fact]
    public async Task SuspendedTenantIsDeniedOnEveryWebhookRoute()
    {
        await Start();
        await Authorize(_tenant);
        var endpoint = await Issued(await Create());
        var id = endpoint.GetProperty("id").GetString();
        var keyId = endpoint.GetProperty("secret").GetProperty("keyId").GetString();
        await using (var db = new PaymentsDbContext(postgres.Options))
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tenants SET status = 'Suspended' WHERE id = {_tenant.Value}");
        foreach (var response in new[]
        {
            await Create("https://example.org/suspended"),
            await _http.PostAsync($"{Path}/{id}/enable", null),
            await _http.GetAsync(Path),
            await _http.GetAsync($"{Path}/{id}"),
            await _http.PostAsync($"{Path}/{id}/secrets", null),
            await _http.DeleteAsync($"{Path}/{id}/secrets/{keyId}")
        })
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private sealed class RecoverableKek : IKeyEncryptionKey, IDisposable
    {
        private readonly DevelopmentKeyEncryptionKey _inner = new("Development");
        public bool Available;
        public Task<WrappedDataKey> WrapAsync(ReadOnlyMemory<byte> dek, string context, CancellationToken ct) =>
            Available ? _inner.WrapAsync(dek, context, ct) : throw new InvalidOperationException();
        public Task<byte[]> UnwrapAsync(string kekId, ReadOnlyMemory<byte> wrappedDek, string context, CancellationToken ct) =>
            _inner.UnwrapAsync(kekId, wrappedDek, context, ct);
        public void Dispose() => _inner.Dispose();
    }

    [Fact]
    public async Task DeliveryRoutesRequireTheirOwnScopesAndActiveTenant()
    {
        await Start();
        var list = $"{Path}/{Guid.NewGuid()}/deliveries";
        var post = $"{list}/{Guid.NewGuid()}/redeliver";
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync(list)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsync(post, null)).StatusCode);
        await Authorize(_tenant, "webhooks:read");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.PostAsync(post, null)).StatusCode);
        await Authorize(_tenant, "webhooks:write");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync(list)).StatusCode);
        await Authorize(_tenant);
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tenants SET status = 'Suspended' WHERE id = {_tenant.Value}");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync(list)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.PostAsync(post, null)).StatusCode);
    }

    [Fact]
    public async Task DeliveryCursorWorksOverHttpWithoutSecretInfrastructure()
    {
        await Start(secrets: false);
        await Authorize(_tenant);
        var id = Guid.NewGuid();
        var tenant = _tenant.Value;
        var services = _app.Services;
        await services.GetRequiredService<IWebhookEndpointStore>().AddAsync(
            WebhookEndpoint.Restore(id, tenant, Url, ["PaymentCaptured"], true, DateTimeOffset.UnixEpoch));
        var store = services.GetRequiredService<IWebhookDeliveryStore>();
        var older = await store.EnqueueAsync(new(tenant, "older", Url, [1], DateTimeOffset.UnixEpoch, id));
        var newer = await store.EnqueueAsync(new(tenant, "newer", Url, [2], DateTimeOffset.UnixEpoch.AddDays(1), id));
        var path = $"{Path}/{id}/deliveries?limit=1";
        var first = await _http.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(newer, Assert.Single(first.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var cursor = first.GetProperty("nextCursor").GetString();
        var second = await _http.GetFromJsonAsync<JsonElement>($"{path}&cursor={cursor}");
        Assert.Equal(older, Assert.Single(second.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync($"{path}&state=Pending&cursor={cursor}")).StatusCode);
    }

    [Fact]
    public async Task DeliveryHistoryIsScopedAndRedeliverySignsOriginalBytesWithCurrentKey()
    {
        await Start();
        await Authorize(_tenant);
        var id = (await Issued(await Create())).GetProperty("id").GetGuid();
        var other = (await Issued(await Create())).GetProperty("id").GetGuid();
        var list = $"{Path}/{id}/deliveries";
        var services = _app.Services;
        var store = services.GetRequiredService<IWebhookDeliveryStore>();
        var worker = services.GetRequiredService<WebhookDeliveryProcessor>();
        var delivery = await store.EnqueueAsync(new(_tenant.Value, "evt", Url, [42], DateTimeOffset.UnixEpoch, id));
        var post = $"{list}/{delivery}/redeliver";
        Assert.Equal(HttpStatusCode.Conflict, (await _http.PostAsync(post, null)).StatusCode);
        Assert.Equal(1, await worker.RunBatchAsync(_tenant.Value, 1));
        await Authorize(_other);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(list)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync(post, null)).StatusCode);
        await Authorize(_tenant);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"{Path}/{other}/deliveries/{delivery}/redeliver", null)).StatusCode);
        foreach (var query in new[] { "limit=0", "limit=101", "limit=x", "cursor=bogus", "cursor=!", "cursor=", "state=1", "state=unknown" })
            Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync($"{list}?{query}")).StatusCode);
        var page = await _http.GetFromJsonAsync<JsonElement>(list + "?state=Delivered");
        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(new[] { "attempts", "createdAt", "eventId", "id", "lastResult", "nextAttemptAt", "redeliveryCount", "state", "updatedAt" },
            item.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(delivery, item.GetProperty("id").GetGuid());
        Assert.DoesNotContain(Url, page.GetRawText());
        var secret = (await Issued(await _http.PostAsync($"{Path}/{id}/secrets", null))).GetProperty("secret");
        var key = new WebhookKey(secret.GetProperty("keyId").GetString()!,
            WebEncoders.Base64UrlDecode(secret.GetProperty("value").GetString()![6..]));
        for (var count = 1; count <= 10; count++)
        {
            var response = await _http.PostAsync(post, null);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var pending = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Pending", pending.GetProperty("state").GetString());
            Assert.Equal(count, pending.GetProperty("redeliveryCount").GetInt32());
            Assert.Equal(delivery, pending.GetProperty("id").GetGuid());
            Assert.Equal(new[] { "deliveryId", "endpointId", "tenantId" }, _log.Fields.Last().Keys.Order());
            Assert.Equal(1, await worker.RunBatchAsync(_tenant.Value, 1));
            Assert.Equal(new byte[] { 42 }, _probe.Body);
            Assert.Equal(WebhookVerificationResult.Valid,
                new WebhookVerifier(new Ring(key), TimeProvider.System).Verify("evt", _probe.Body, _probe.Signature));
        }
        Assert.Equal(HttpStatusCode.Conflict, (await _http.PostAsync(post, null)).StatusCode);
    }
}
