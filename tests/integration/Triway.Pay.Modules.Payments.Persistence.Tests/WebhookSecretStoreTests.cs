using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using Triway.Pay.Modules.Webhooks.Vault;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class WebhookSecretStoreTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>, IDisposable
{
    private readonly DevelopmentKeyEncryptionKey kek = new("Development");
    private readonly Clock clock = new();
    private readonly Guid endpoint = Guid.NewGuid();
    private IWebhookSecretStore Store => new WebhookSecretStore(fixture.Options, new WebhookSecretCipher(kek), clock);

    public void Dispose() => kek.Dispose();

    private async Task<Guid> AddEndpoint()
    {
        var tenant = Guid.NewGuid();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'test')");
        await new WebhookEndpointStore(fixture.Options).AddAsync(WebhookEndpoint.Restore(
            endpoint, tenant, "https://example.org/", ["test"], true, clock.Now));
        return tenant;
    }

    [Fact]
    public async Task OnlyIssuanceRevealsSecretAndStoredEnvelopeSignsCorrectly()
    {
        var tenant = await AddEndpoint();
        var logs = new List<string>();
        var options = new DbContextOptionsBuilder<PaymentsDbContext>(fixture.Options)
            .LogTo(logs.Add).Options;
        var store = new WebhookSecretStore(options, new WebhookSecretCipher(kek), clock);
        var issued = await store.CreateAsync(tenant, endpoint);
        Assert.True(issued.ToString() == "IssuedWebhookSecret [REDACTED]");
        Assert.True(JsonSerializer.Serialize(issued) == JsonSerializer.Serialize(new { issued.KeyId }));
        var secret = issued.TakeSecret();
        Assert.Equal(32, secret.Length);
        Assert.Throws<InvalidOperationException>(() => issued.TakeSecret());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.CreateAsync(tenant, endpoint));
        var key = Assert.Single(await store.ListValidKeysAsync(tenant, endpoint));
        Assert.True(key.ToString() == "WebhookKey { Secret = [REDACTED] }");
        Assert.True(new WebhookSigner(new Ring(key), clock).Sign("evt", [1]) ==
            new WebhookSigner(new Ring(new WebhookKey(issued.KeyId, secret)), clock).Sign("evt", [1]));

        var row = await StoredRow(tenant);
        using var json = JsonDocument.Parse(row);
        Assert.Equal(11, json.RootElement.EnumerateObject().Count());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("retired_mode").ValueKind);
        AssertAbsent(row, secret);
        Assert.NotEmpty(logs);
        var log = string.Join(' ', logs);
        Assert.False(log.Contains(Convert.ToBase64String(secret), StringComparison.Ordinal));
        Assert.False(log.Contains(Convert.ToHexString(secret), StringComparison.OrdinalIgnoreCase));
        foreach (var name in new[] { "ciphertext", "nonce", "tag", "wrapped_dek" })
        {
            var bytes = Binary(json, name);
            Assert.False(log.Contains(Convert.ToHexString(bytes.AsSpan(0, 8)), StringComparison.OrdinalIgnoreCase));
        }
    }

    private async Task<string> StoredRow(Guid tenant)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return await db.Database.SqlQuery<string>($"""
            SELECT row_to_json(s)::text AS "Value" FROM webhook_endpoint_secrets s
            WHERE tenant_id = {tenant} AND endpoint_id = {endpoint}
            """).SingleAsync();
    }

    private static byte[] Binary(JsonDocument json, string name) =>
        Convert.FromHexString(json.RootElement.GetProperty(name).GetString()![2..]);

    private static void AssertAbsent(string row, byte[] secret)
    {
        using var json = JsonDocument.Parse(row);
        Assert.False(row.Contains(Convert.ToBase64String(secret), StringComparison.Ordinal));
        Assert.False(row.Contains(Convert.ToHexString(secret), StringComparison.OrdinalIgnoreCase));
        foreach (var name in new[] { "ciphertext", "nonce", "tag", "wrapped_dek" })
        {
            var bytes = Binary(json, name);
            Assert.False(bytes.AsSpan().IndexOf(secret) >= 0);
            Assert.False(bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(Convert.ToBase64String(secret))) >= 0);
        }
    }

    [Fact]
    public async Task VaultTransitBindsStoredDekToContextAndOpensOldEnvelopeAfterRotation()
    {
        var token = Guid.NewGuid().ToString("N");
        await using var container = new ContainerBuilder("hashicorp/vault:2.2.2")
            .WithEnvironment("VAULT_DEV_ROOT_TOKEN_ID", token)
            .WithEntrypoint("sh", "-c")
            .WithCommand("exec vault server -dev -dev-listen-address=0.0.0.0:8200 >/dev/null 2>&1")
            .WithPortBinding(8200, true)
            .WithCreateParameterModifier(p => p.HostConfig!.PortBindings!["8200/tcp"][0].HostIP = "127.0.0.1")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r =>
                r.ForPort(8200).ForPath("/v1/sys/health")))
            .Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await container.StartAsync(timeout.Token);
        var address = $"http://127.0.0.1:{container.GetMappedPublicPort(8200)}";
        using var admin = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(5) };
        admin.DefaultRequestHeaders.Add("X-Vault-Token", token);
        using var mount = await admin.PostAsJsonAsync("/v1/sys/mounts/transit", new { type = "transit" });
        mount.EnsureSuccessStatusCode();
        using var vault = new VaultTransitKeyEncryptionKey(new(address, "hooks", token, "Testing"));
        await vault.EnsureKeyAsync();
        await vault.EnsureKeyAsync();
        var tenant = await AddEndpoint();
        var store = new WebhookSecretStore(fixture.Options, new WebhookSecretCipher(vault), clock);
        var issued = await store.CreateAsync(tenant, endpoint);
        var row = await StoredRow(tenant);
        using var json = JsonDocument.Parse(row);
        var wrapped = Binary(json, "wrapped_dek");
        Assert.True(wrapped.AsSpan().StartsWith("vault:v1:"u8));
        Assert.True(json.RootElement.GetProperty("kek_id").GetString() == "vault:hooks");
        var context = $"tenant:{tenant:N}/endpoint:{endpoint:N}";
        await Assert.ThrowsAsync<WebhookSecretException>(() => vault.UnwrapAsync("vault:hooks", wrapped,
            $"tenant:{Guid.NewGuid():N}/endpoint:{endpoint:N}"));
        await Assert.ThrowsAsync<WebhookSecretException>(() => vault.UnwrapAsync("vault:hooks", wrapped,
            $"tenant:{tenant:N}/endpoint:{Guid.NewGuid():N}"));
        using var rotate = await admin.PostAsync("/v1/transit/keys/hooks/rotate", null);
        rotate.EnsureSuccessStatusCode();
        var dek = await vault.UnwrapAsync("vault:hooks", wrapped, context);
        var secret = issued.TakeSecret();
        try
        {
            AssertAbsent(row, secret);
            AssertAbsent(row, dek);
            var key = Assert.Single(await store.ListValidKeysAsync(tenant, endpoint));
            Assert.True(new WebhookSigner(new Ring(key), clock).Sign("evt", [1]) ==
                new WebhookSigner(new Ring(new WebhookKey(issued.KeyId, secret)), clock).Sign("evt", [1]));
            Assert.True((await vault.WrapAsync(dek, context)).Bytes.AsSpan().StartsWith("vault:v2:"u8));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            CryptographicOperations.ZeroMemory(dek);
        }
        using var denied = new VaultTransitKeyEncryptionKey(new(address, "hooks", Guid.NewGuid().ToString("N"), "Testing"));
        var error = await Assert.ThrowsAsync<WebhookSecretException>(() => denied.UnwrapAsync("vault:hooks", wrapped, context));
        Assert.Null(error.InnerException);
        Assert.Equal("Webhook secret unavailable.", error.Message);

        using var existing = await admin.PostAsJsonAsync("/v1/transit/keys/plain", new { derived = false });
        existing.EnsureSuccessStatusCode();
        using var plain = new VaultTransitKeyEncryptionKey(new(address, "plain", token, "Testing"));
        await Assert.ThrowsAsync<WebhookSecretException>(() => plain.EnsureKeyAsync());
    }

    [Fact]
    public async Task RetirementRequiresFullOverlapAndMatchingTenant()
    {
        var tenant = await AddEndpoint();
        var other = await AddEndpoint();
        var old = await Store.CreateAsync(tenant, endpoint);
        Assert.Empty(await Store.ListValidKeysAsync(other, endpoint));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.RotateAsync(other, endpoint));
        var independent = await Store.CreateAsync(other, endpoint);
        clock.Now = clock.Now.AddDays(2);
        var current = await Store.RotateAsync(tenant, endpoint);
        Assert.False(old.TakeSecret().SequenceEqual(current.TakeSecret()));
        clock.Now = clock.Now.AddHours(24).AddSeconds(-1);
        Assert.Equal(RetireSecretOutcome.Conflict, await StoreAt(clock.Now).RetireAsync(tenant, endpoint, old.KeyId, RetirementRequest.Scheduled));
        Assert.Equal([current.KeyId, old.KeyId], (await Store.ListValidKeysAsync(tenant, endpoint)).Select(k => k.KeyId));
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(RetireSecretOutcome.NotFound, await StoreAt(clock.Now).RetireAsync(other, endpoint, old.KeyId, RetirementRequest.Scheduled));
        Assert.Equal(RetireSecretOutcome.Conflict, await StoreAt(clock.Now).RetireAsync(tenant, endpoint, current.KeyId, RetirementRequest.Scheduled));
        Assert.Equal(RetireSecretOutcome.Retired, await StoreAt(clock.Now).RetireAsync(tenant, endpoint, old.KeyId, RetirementRequest.Scheduled));
        Assert.Equal(current.KeyId, Assert.Single(await Store.ListValidKeysAsync(tenant, endpoint)).KeyId);
        Assert.Equal(independent.KeyId, Assert.Single(await Store.ListValidKeysAsync(other, endpoint)).KeyId);
    }

    [Fact]
    public async Task PostgresTimestampPrecisionCannotShortenOverlap()
    {
        var tenant = await AddEndpoint();
        var old = await Store.CreateAsync(tenant, endpoint);
        clock.Now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddTicks(1);
        await Store.RotateAsync(tenant, endpoint);
        clock.Now = clock.Now.AddHours(24).AddTicks(-1);
        Assert.Equal(RetireSecretOutcome.Conflict, await StoreAt(clock.Now).RetireAsync(tenant, endpoint, old.KeyId, RetirementRequest.Scheduled));
        clock.Now = clock.Now.AddMicroseconds(1);
        Assert.Equal(RetireSecretOutcome.Retired, await StoreAt(clock.Now).RetireAsync(tenant, endpoint, old.KeyId, RetirementRequest.Scheduled));
    }

    [Theory]
    [InlineData(168, -1, -2, RetireSecretOutcome.Expired)]
    [InlineData(168, 0, -2, RetireSecretOutcome.Expired)]
    [InlineData(168, 1, 2, RetireSecretOutcome.Retired)]
    [InlineData(24, -1, -2, RetireSecretOutcome.Retired)]
    [InlineData(24, 0, -2, RetireSecretOutcome.Retired)]
    [InlineData(24, 1, 2, RetireSecretOutcome.Conflict)]
    public async Task DatabaseBoundariesMatchDomainDespiteClockSkew(
        int hours, int microseconds, int skewHours, RetireSecretOutcome expected)
    {
        var tenant = await AddEndpoint();
        using var old = await Store.CreateAsync(tenant, endpoint);
        using var next = await Store.RotateAsync(tenant, endpoint);
        await using var db = new PaymentsDbContext(fixture.Options);
        var overlap = TimeSpan.FromHours(hours) - TimeSpan.FromMicroseconds(microseconds);
        var checkedAt = await db.Database.SqlQuery<DateTimeOffset>($"""
            WITH shifted AS (
                UPDATE webhook_endpoint_secrets
                SET created_at = now() - {overlap}
                    - CASE WHEN key_id = {old.KeyId} THEN interval '1 day' ELSE interval '0' END
                WHERE tenant_id = {tenant} AND endpoint_id = {endpoint}
                RETURNING now() AS instant
            )
            SELECT DISTINCT instant AS "Value" FROM shifted
            """).ToListAsync();
        var instant = Assert.Single(checkedAt);
        var successor = instant - overlap;
        var secret = new WebhookSecret(old.KeyId, successor.AddDays(-1), null, successor);
        clock.Now = instant.AddHours(skewHours);
        var store = StoreAt(instant);
        var keys = await store.ListValidKeysAsync(tenant, endpoint);
        Assert.Equal(next.KeyId, keys.First().KeyId);
        Assert.Equal(secret.CanVerify(instant), keys.Any(k => k.KeyId == old.KeyId));
        Assert.Equal(expected == RetireSecretOutcome.Retired, secret.CanRetire(instant, RetirementRequest.Scheduled));
        Assert.Equal(expected, await store.RetireAsync(tenant, endpoint, old.KeyId, RetirementRequest.Scheduled));
        var retiredAt = await db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT retired_at AS "Value" FROM webhook_endpoint_secrets
            WHERE tenant_id = {tenant} AND endpoint_id = {endpoint} AND key_id = {old.KeyId}
            """).SingleAsync();
        Assert.Equal(expected == RetireSecretOutcome.Retired ? instant : (DateTimeOffset?)null, retiredAt);
    }

    private IWebhookSecretStore StoreAt(DateTimeOffset instant) =>
        new WebhookSecretStore(new DbContextOptionsBuilder<PaymentsDbContext>(fixture.Options)
            .AddInterceptors(new FixedStatementTime(instant)).Options, new WebhookSecretCipher(kek), clock);

    // Freeze only the database instant so separate statements can exercise the same microsecond.
    private sealed class FixedStatementTime(DateTimeOffset instant) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("statement_timestamp()", StringComparison.Ordinal))
            {
                command.CommandText = command.CommandText.Replace("statement_timestamp()", "@checked_at");
                command.Parameters.Add(new NpgsqlParameter("checked_at", instant));
            }
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task DatabaseRejectsExpiredAsRetirementMode()
    {
        var tenant = await AddEndpoint();
        using var old = await Store.CreateAsync(tenant, endpoint);
        using var next = await Store.RotateAsync(tenant, endpoint);
        await using var db = new PaymentsDbContext(fixture.Options);
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_endpoint_secrets SET retired_at = now(), retired_mode = 'Expired'
            WHERE tenant_id = {tenant} AND endpoint_id = {endpoint} AND key_id = {old.KeyId}
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal("ck_webhook_retired_mode", error.ConstraintName);
    }

    [Fact]
    public async Task ImmediateRetirementKeepsCurrentAndRecordsMode()
    {
        var tenant = await AddEndpoint();
        clock.Now = DateTimeOffset.UtcNow;
        using var old = await Store.CreateAsync(tenant, endpoint);
        using var current = await Store.RotateAsync(tenant, endpoint);
        Assert.Equal(RetireSecretOutcome.Conflict,
            await Store.RetireAsync(tenant, endpoint, current.KeyId, RetirementRequest.Immediate));
        Assert.Equal(RetireSecretOutcome.Retired,
            await Store.RetireAsync(tenant, endpoint, old.KeyId, RetirementRequest.Immediate));
        Assert.Equal(current.KeyId, Assert.Single(await Store.ListValidKeysAsync(tenant, endpoint)).KeyId);
        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.Equal("Immediate", await db.Database.SqlQuery<string>($"""
            SELECT retired_mode AS "Value" FROM webhook_endpoint_secrets
            WHERE tenant_id = {tenant} AND endpoint_id = {endpoint} AND key_id = {old.KeyId}
            AND retired_at IS NOT NULL
            """).SingleAsync());
    }

    [Fact]
    public async Task MigrationPreservesScheduledHistoryAndRejectsLossOfImmediateMode()
    {
        const string previous = "20261214140000_AddOutboxReplays";
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(await fixture.CreateEmptyDatabaseConnectionStringAsync(),
                postgres => postgres.SetPostgresVersion(17, 0)).Options;
        await using var db = new PaymentsDbContext(options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previous);
        var tenant = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'test')");
        await new WebhookEndpointStore(options).AddAsync(WebhookEndpoint.Restore(
            endpoint, tenant, "https://example.org/", ["test"], true, clock.Now));
        var store = new WebhookSecretStore(options, new WebhookSecretCipher(kek), clock);
        using var old = await store.CreateAsync(tenant, endpoint);
        using var next = await store.RotateAsync(tenant, endpoint);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_endpoint_secrets SET retired_at = statement_timestamp()
            WHERE tenant_id = {tenant} AND endpoint_id = {endpoint} AND key_id = {old.KeyId}
            """);
        await migrator.MigrateAsync();
        Assert.Equal("Scheduled", await db.Database.SqlQuery<string>($"""
            SELECT retired_mode AS "Value" FROM webhook_endpoint_secrets
            WHERE tenant_id = {tenant} AND endpoint_id = {endpoint} AND key_id = {old.KeyId}
            """).SingleAsync());
        await migrator.MigrateAsync(previous);
        await migrator.MigrateAsync();
        clock.Now = DateTimeOffset.UtcNow;
        using var current = await store.RotateAsync(tenant, endpoint);
        Assert.Equal(RetireSecretOutcome.Retired,
            await store.RetireAsync(tenant, endpoint, next.KeyId, RetirementRequest.Immediate));
        var failure = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previous));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.Equal(current.KeyId, Assert.Single(await store.ListValidKeysAsync(tenant, endpoint)).KeyId);
    }

    [Fact]
    public async Task RetirementCheckMatchesPolicy()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var modes = await db.Database.SqlQuery<string>($"""
            SELECT (regexp_matches(pg_get_constraintdef(oid), '''([^'']+)''', 'g'))[1] AS "Value"
            FROM pg_constraint WHERE conrelid = 'webhook_endpoint_secrets'::regclass
            AND conname = 'ck_webhook_retired_mode'
            """).ToListAsync();
        Assert.Equal(Enum.GetNames<RetirementRequest>().Order(), modes.Order());
        var floor = await db.Database.SqlQuery<TimeSpan>($"""
            SELECT (regexp_match(pg_get_constraintdef(oid), '''([^'']+)''::interval'))[1]::interval AS "Value"
            FROM pg_constraint WHERE conrelid = 'webhook_endpoint_secrets'::regclass
            AND conname = 'ck_webhook_retired_time'
            """).SingleAsync();
        Assert.Equal(WebhookSecretPolicy.MinOverlap, floor);
    }

    [Fact]
    public async Task RetiringSuccessorCannotRestartOverlapOrReviveExpiredKeys()
    {
        var tenant = await AddEndpoint();
        var now = DateTimeOffset.UtcNow;
        clock.Now = now.AddDays(-10);
        using var expired = await Store.CreateAsync(tenant, endpoint);
        clock.Now = now - WebhookSecretPolicy.MaxOverlap - TimeSpan.FromHours(1);
        using var valid = await Store.RotateAsync(tenant, endpoint);
        clock.Now = now - WebhookSecretPolicy.MaxOverlap + TimeSpan.FromHours(1);
        using var previous = await Store.RotateAsync(tenant, endpoint);
        clock.Now = now;
        using var current = await Store.RotateAsync(tenant, endpoint);
        Assert.Equal(RetireSecretOutcome.Retired,
            await Store.RetireAsync(tenant, endpoint, valid.KeyId, RetirementRequest.Scheduled));
        Assert.False(await Store.HasValidKeyAsync(tenant, endpoint, expired.KeyId));
        Assert.Equal([current.KeyId, previous.KeyId],
            (await Store.ListValidKeysAsync(tenant, endpoint)).Select(key => key.KeyId));
    }

    [Fact]
    public async Task ExpiredOverlapFreesCapacityWithoutErasingHistory()
    {
        var tenant = await AddEndpoint();
        clock.Now = DateTimeOffset.UtcNow.AddDays(-9);
        using var old = await Store.CreateAsync(tenant, endpoint);
        clock.Now = DateTimeOffset.UtcNow.AddDays(-8);
        using var successor = await Store.RotateAsync(tenant, endpoint);
        Assert.Equal(successor.KeyId, Assert.Single(await Store.ListValidKeysAsync(tenant, endpoint)).KeyId);
        Assert.False(await Store.HasValidKeyAsync(tenant, endpoint, old.KeyId));
        Assert.Equal(RetireSecretOutcome.Expired,
            await Store.RetireAsync(tenant, endpoint, old.KeyId, RetirementRequest.Immediate));
        clock.Now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 4; i++)
        {
            using var rotation = await Store.RotateAsync(tenant, endpoint);
        }
        Assert.Equal(5, (await Store.ListValidKeysAsync(tenant, endpoint)).Length);
        await Assert.ThrowsAsync<WebhookSecretLimitException>(() => Store.RotateAsync(tenant, endpoint));
        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.Equal(6, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM webhook_endpoint_secrets
            WHERE tenant_id = {tenant} AND endpoint_id = {endpoint}
            """).SingleAsync());
    }

    [Fact]
    public async Task ParallelRotationsKeepAllKeysAndSupersedeOriginal()
    {
        var tenant = await AddEndpoint();
        var original = await Store.CreateAsync(tenant, endpoint);
        var rotated = await Task.WhenAll(Store.RotateAsync(tenant, endpoint), Store.RotateAsync(tenant, endpoint));
        var keys = await Store.ListValidKeysAsync(tenant, endpoint);
        Assert.Equal(3, keys.Length);
        Assert.Equal(original.KeyId, keys.Last().KeyId);
        Assert.Contains(keys[0].KeyId, rotated.Select(k => k.KeyId));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddDays(-3);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Ring(WebhookKey key) : IWebhookKeyring
    {
        public WebhookKey GetCurrentSigningKey() => key;
        public WebhookKey? FindVerificationKey(string keyId) => key.KeyId == keyId ? key : null;
    }
}
