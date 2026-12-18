using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Audit;
using Triway.Pay.Modules.Audit.Application;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class AuditLogTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private readonly string log = Guid.NewGuid().ToString("N");
    private readonly IAuditLogStore store = new PostgresAuditLogStore(fixture.Options);
    private readonly DevelopmentCommitmentKey key = new();
    private readonly Guid tenant = Guid.NewGuid();

    private IntegrationEvent Message() => new(Guid.NewGuid(), "PaymentCaptured", 1, tenant,
        Guid.NewGuid(), 2, DateTimeOffset.UtcNow, "private", null, "{}");

    private PendingAuditEvent Pending() => AuditIngestion.Map(Message(), log, key);

    [Fact]
    public async Task ConcurrentAppendsAreGaplessAndReplayDoesNotAllocate()
    {
        var events = Enumerable.Range(1, 20).Select(_ => Pending()).ToArray();
        var positions = await Task.WhenAll(events.Concat(events).Select(e => store.AppendAsync(e)));
        Assert.Equal(positions.Take(20), positions.Skip(20));
        Assert.Equal(Enumerable.Range(1, 20).Select(i => (long)i), positions.Take(20).Select(x => x.Seq).Order());
        Assert.Equal(Enumerable.Range(0, 20), positions.Take(20).Select(x => x.LeafIndex).Order());
        var first = events[0];
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.AppendAsync(first with { Tenant = Pending().ContentCommitment }));
        await Assert.ThrowsAsync<ArgumentException>(() => store.AppendAsync(Pending() with { Type = "bad type" }));
        Assert.Equal(21, (await store.AppendAsync(Pending())).Seq);
        Assert.Empty(await store.FindGapsAsync(log, first.Tenant));
        Assert.Empty(await store.FindDuplicatesAsync(log, first.Tenant));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.AppendAsync(first with { Type = "RefundConfirmed" }));
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            ALTER TABLE audit_log_events DISABLE TRIGGER audit_events_immutable;
            DELETE FROM audit_log_events WHERE log_id = {log} AND seq IN (1, 4, 5, 21);
            ALTER TABLE audit_log_events ENABLE TRIGGER audit_events_immutable;
            """);
        Assert.Equal([new SequenceGap(1, 1), new(4, 5), new(21, 21)], await store.FindGapsAsync(log, first.Tenant));
    }

    [Fact]
    public async Task BatchAppendIsGaplessAndReplaysKeepTheirPosition()
    {
        var first = Enumerable.Range(1, 20).Select(_ => Pending()).ToArray();
        var positions = await store.AppendBatchAsync(first);
        Assert.Equal(Enumerable.Range(1, 20).Select(i => (long)i), positions.Select(x => x.Seq));
        Assert.Equal(Enumerable.Range(0, 20), positions.Select(x => x.LeafIndex));

        var mixed = new[] { first[0], first[1], Pending(), Pending() };
        var next = await store.AppendBatchAsync(mixed);
        Assert.Equal(positions.Take(2), next.Take(2));
        Assert.Equal([21L, 22L], next.Skip(2).Select(x => x.Seq));
        Assert.Equal([20, 21], next.Skip(2).Select(x => x.LeafIndex));
        Assert.Empty(await store.FindGapsAsync(log, first[0].Tenant));
        Assert.Empty(await store.FindDuplicatesAsync(log, first[0].Tenant));
        Assert.Empty(await store.AppendBatchAsync([]));
    }

    [Fact]
    public async Task BatchAssignsTheSamePositionsAsSequentialAppendsAcrossTenants()
    {
        var tenants = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        IntegrationEvent For(Guid owner) => new(Guid.NewGuid(), "PaymentCaptured", 1, owner, Guid.NewGuid(), 2,
            DateTimeOffset.UtcNow, "private", null, "{}");
        IntegrationEvent[] Plan() => [.. Enumerable.Range(0, 30).Select(index => For(tenants[index * 7 % 3]))];
        var otherLog = Guid.NewGuid().ToString("N");
        await store.AppendBatchAsync(Enumerable.Range(0, 4).Select(_ => AuditIngestion.Map(For(tenants[0]), log, key)).ToArray());
        await store.AppendBatchAsync(Enumerable.Range(0, 4).Select(_ => AuditIngestion.Map(For(tenants[0]), otherLog, key)).ToArray());

        var sequential = new List<AuditPosition>();
        foreach (var message in Plan())
            sequential.Add(await store.AppendAsync(AuditIngestion.Map(message, otherLog, key)));
        var batch = await store.AppendBatchAsync([.. Plan().Select(message => AuditIngestion.Map(message, log, key))]);

        Assert.Equal(sequential, batch);
        Assert.Equal(34, (await store.ReadLeavesAsync(log, 100)).Count);
        foreach (var owner in tenants)
        {
            var pseudonym = AuditIngestion.Map(For(owner), log, key).Tenant;
            Assert.Empty(await store.FindGapsAsync(log, pseudonym));
            Assert.Empty(await store.FindDuplicatesAsync(log, pseudonym));
        }
    }

    [Fact]
    public async Task EventRepeatedInsideOneBatchKeepsTheFirstPositionAndConflictsWhenDifferent()
    {
        var first = Pending();
        var positions = await store.AppendBatchAsync([first, Pending(), first]);

        Assert.Equal(positions[0], positions[2]);
        Assert.Equal(2, (await store.ReadLeavesAsync(log, 10)).Count);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.AppendBatchAsync([Pending(), first with { Type = "RefundConfirmed" }, first with { Type = "Other" }]));
        Assert.Equal(2, (await store.ReadLeavesAsync(log, 10)).Count);
    }

    [Fact]
    public async Task BatchWithAConflictingEventAppendsNothing()
    {
        var existing = Pending();
        await store.AppendAsync(existing);
        var fresh = Pending();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.AppendBatchAsync([fresh, existing with { Type = "RefundConfirmed" }]));

        Assert.Single(await store.ReadLeavesAsync(log, 10));
        Assert.Null(await store.FindEventAsync(log, fresh.Tenant, fresh.EventId));
    }

    [Fact]
    public async Task IngestionHandlesABatchLikeIndividualEvents()
    {
        var messages = Enumerable.Range(1, 5).Select(_ => Message()).ToArray();
        IEventHandler handler = new AuditIngestion(store, key, new IntegrationEventCatalog([]), log);

        await handler.HandleBatchAsync(messages, default);
        await handler.HandleBatchAsync(messages, default);

        Assert.Equal(5, (await store.ReadLeavesAsync(log, 10)).Count);
        Assert.Empty(await store.FindGapsAsync(log, AuditIngestion.TenantPseudonym(tenant, key)));
    }

    [Fact]
    public async Task IngestionBindsPrivateContentAndPseudonymizesTenant()
    {
        var message = Message();
        IEventHandler handler = new AuditIngestion(store, key, new IntegrationEventCatalog([]), log);
        await handler.HandleAsync(message, default);
        await handler.HandleAsync(message, default);
        var bytes = Assert.Single(await store.ReadLeavesAsync(log, 2)).CanonicalBytes;
        var text = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain(tenant.ToString("N"), text.Replace("-", ""));
        Assert.DoesNotContain(message.AggregateId.ToString("N"), text.Replace("-", ""));
        Assert.DoesNotContain("private", text);
        var value = JsonSerializer.Deserialize<AuditEvent>(bytes, JsonSerializerOptions.Web)!;
        Assert.Equal(AuditIngestion.Map(message, log, key).At(1), value);
        Assert.Equal(Pending().Tenant, value.Tenant);
        Assert.NotEqual(Pending().ContentCommitment, value.ContentCommitment);
        var other = AuditIngestion.Map(message, log, new DevelopmentCommitmentKey());
        Assert.NotEqual(other.Tenant, value.Tenant);
        Assert.NotEqual(other.ContentCommitment, value.ContentCommitment);
    }

    [Fact]
    public async Task FindEventIsScopedByLogAndTenant()
    {
        var pending = Pending();
        var position = await store.AppendAsync(pending);

        var found = await store.FindEventAsync(log, pending.Tenant, pending.EventId);
        Assert.Equal(position.LeafIndex, found?.LeafIndex);
        Assert.Equal(pending.At(position.Seq).Encode(), found?.CanonicalBytes);
        Assert.Null(await store.FindEventAsync(log, Pending().ContentCommitment, pending.EventId));
        Assert.Null(await store.FindEventAsync("other-log", pending.Tenant, pending.EventId));
        Assert.Null(await store.FindEventAsync(log, pending.Tenant, Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public async Task StoreRejectsACheckpointLargerThanTheStoredLeaves()
    {
        using var signer = new DevelopmentSigner("test");
        await store.AppendAsync(Pending());
        var forged = Checkpoint.Create(log, 5, new MerkleTree().Root(0), DateTimeOffset.UtcNow, signer);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(new(forged, null)));
        Assert.Null(await store.LatestAsync(log));
    }

    [Fact]
    public async Task StoredProofExtendsTrustedPrefixAndTamperingFailsOffline()
    {
        using var signer = new DevelopmentSigner("test");
        var create = new CreateCheckpoint(store, signer, TimeProvider.System, 3);
        await store.AppendAsync(Pending());
        var first = await create.ExecuteAsync(log);
        await Assert.ThrowsAsync<InvalidOperationException>(() => create.ExecuteAsync(log));
        await store.AppendAsync(Pending());
        Assert.Equal(1, (await store.AppendAsync(Pending() with { Tenant = Pending().ContentCommitment })).Seq);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new CreateCheckpoint(store, signer, TimeProvider.System, 2).ExecuteAsync(log));
        var second = await create.ExecuteAsync(log);
        var saved = (await store.LatestAsync(log))!;
        Assert.Equal(second, saved.Checkpoint);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(new(first, null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(saved));
        var tree = new MerkleTree();
        var leaves = await store.ReadLeavesAsync(log, 3);
        foreach (var leaf in leaves)
            tree.Append(leaf.CanonicalBytes);
        VerificationResult Verify(byte[] bytes) => OfflineVerifier.Verify(bytes, tree.Inclusion(0, 3),
            saved.Checkpoint, new Dictionary<string, byte[]> { [signer.KeyId] = signer.PublicKey }, first, saved.Consistency);
        Assert.Equal(VerificationResult.Valid, Verify(leaves[0].CanonicalBytes));
        await using var db = new PaymentsDbContext(fixture.Options);
        foreach (var sql in new[] { "UPDATE audit_log_events SET seq = seq", "DELETE FROM audit_log_events",
            "UPDATE audit_checkpoints SET size = size", "DELETE FROM audit_checkpoints" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql));
            Assert.Equal("P0001", error.SqlState);
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            ALTER TABLE audit_log_events DISABLE TRIGGER audit_events_immutable;
            UPDATE audit_log_events SET canonical_bytes = set_byte(canonical_bytes, 22,
                CASE WHEN get_byte(canonical_bytes, 22) = 97 THEN 98 ELSE 97 END)
            WHERE log_id = {log} AND leaf_index = 0;
            ALTER TABLE audit_log_events ENABLE TRIGGER audit_events_immutable;
            """);
        Assert.Equal(VerificationResult.InclusionFailed, Verify((await store.ReadLeavesAsync(log, 3))[0].CanonicalBytes));
        await store.AppendAsync(Pending());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new CreateCheckpoint(store, signer, TimeProvider.System, 4).ExecuteAsync(log));
    }
}
