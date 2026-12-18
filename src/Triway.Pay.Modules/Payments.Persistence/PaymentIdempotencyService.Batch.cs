using System.Data;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed record PaymentCreation(TenantId TenantId, string Operation, string IdempotencyKey,
    CreatePaymentRequest Request);

public readonly record struct PaymentBatchEntry(CreatePaymentResult? Result, Exception? Failure);

public sealed partial class PaymentIdempotencyService
{
    private const string InsertWinners = """
        WITH entrada AS (
            SELECT * FROM unnest($1::uuid[], $2::text[], $3::bytea[], $4::bytea[], $5::uuid[], $6::timestamptz[],
                                 $7::bigint[], $8::text[], $9::text[], $10::bigint[], $11::text[], $12::uuid[],
                                 $13::timestamptz[])
            AS e(tenant_id, operation, key_digest, request_digest, payment_id, expires_at, amount_minor, currency,
                 state, version, merchant_ref, event_id, occurred_at)
        ), ganhou AS (
            INSERT INTO idempotency_records
                (tenant_id, operation, key_digest, request_digest, response_ref, status, expires_at)
            SELECT tenant_id, operation, key_digest, request_digest, payment_id, 'Completed', expires_at
            FROM entrada ORDER BY tenant_id, operation, key_digest
            ON CONFLICT ON CONSTRAINT pk_idempotency_records DO NOTHING
            RETURNING tenant_id, operation, key_digest, response_ref
        ), gravou AS (
            INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version, merchant_ref)
            SELECT e.tenant_id, e.payment_id, e.amount_minor, e.currency, e.state, e.version, e.merchant_ref
            FROM entrada e JOIN ganhou g USING (tenant_id, operation, key_digest)
            RETURNING tenant_id, id
        ), emitiu AS (
            INSERT INTO outbox (event_id, tenant_id, type, version, aggregate_id, aggregate_version, correlation_id,
                                causation_id, payload, created_at, next_attempt_at)
            SELECT e.event_id, e.tenant_id, 'PaymentCreated', 1, e.payment_id, e.version, NULL, NULL, '{}'::jsonb,
                   e.occurred_at, e.occurred_at
            FROM entrada e JOIN ganhou g USING (tenant_id, operation, key_digest)
            RETURNING tenant_id, aggregate_id
        )
        SELECT g.tenant_id, g.operation, g.key_digest, g.response_ref,
               (SELECT count(*) FROM gravou p WHERE p.tenant_id = g.tenant_id AND p.id = g.response_ref) AS payments,
               (SELECT count(*) FROM emitiu o WHERE o.tenant_id = g.tenant_id AND o.aggregate_id = g.response_ref) AS events
        FROM ganhou g
        """;

    private const string ReadExisting = """
        SELECT r.tenant_id, r.operation, r.key_digest, r.request_digest, r.response_ref
        FROM unnest($1::uuid[], $2::text[], $3::bytea[]) AS k(tenant_id, operation, key_digest)
        JOIN idempotency_records r USING (tenant_id, operation, key_digest)
        """;

    public async Task<IReadOnlyList<PaymentBatchEntry>> CreateBatchAsync(IReadOnlyList<PaymentCreation> items,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        var now = _clock.GetUtcNow().ToUniversalTime();
        var expiresAt = now + _retention;
        var prepared = new Prepared[items.Count];
        var groups = new Dictionary<(Guid, string, string), Group>();
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            Validate(item.TenantId, item.Operation, item.IdempotencyKey, item.Request);
            var keyDigest = SHA256.HashData(Utf8.GetBytes(item.IdempotencyKey));
            var entry = new Prepared(keyDigest, HashRequest(item.Request));
            try
            {
                var amount = Money.Create(item.Request.AmountMinor, item.Request.Currency);
                if (!_policy.IsAboveLimit(amount))
                    entry.Order = new PaymentOrder(NewPaymentId(item.TenantId, item.Operation, item.IdempotencyKey),
                        item.TenantId, amount, _policy, _clock);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                entry.Failure = failure;
            }

            prepared[index] = entry;
            var groupKey = (item.TenantId.Value, item.Operation, Convert.ToHexString(keyDigest));
            if (!groups.TryGetValue(groupKey, out var group))
                groups[groupKey] = group = new Group(item.TenantId.Value, item.Operation, keyDigest);
            if (group.CandidateIndex < 0 && entry.Order is not null)
                group.CandidateIndex = index;
            group.Indexes.Add(index);
        }

        var candidates = groups.Values.Where(group => group.CandidateIndex >= 0).ToArray();
        await using var db = new PaymentsDbContext(_options);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var batch = new NpgsqlBatch((NpgsqlConnection)db.Database.GetDbConnection())
        {
            Transaction = (NpgsqlTransaction)transaction.GetDbTransaction()
        };
        if (candidates.Length > 0)
            batch.BatchCommands.Add(WinnersCommand(candidates, items, prepared, expiresAt, now));
        batch.BatchCommands.Add(ExistingCommand(groups.Values));

        var winners = new Dictionary<(Guid, string, string), Guid>();
        var existing = new Dictionary<(Guid, string, string), (byte[] RequestDigest, Guid ResponseRef)>();
        await using (var reader = await batch.ExecuteReaderAsync(cancellationToken))
        {
            if (candidates.Length > 0)
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    if (reader.GetInt64(4) != 1 || reader.GetInt64(5) != 1)
                        throw new InvalidOperationException("Batch winner without exactly one payment and event.");
                    winners[(reader.GetGuid(0), reader.GetString(1), Convert.ToHexString(reader.GetFieldValue<byte[]>(2)))] =
                        reader.GetGuid(3);
                }
                await reader.NextResultAsync(cancellationToken);
            }

            while (await reader.ReadAsync(cancellationToken))
                existing[(reader.GetGuid(0), reader.GetString(1), Convert.ToHexString(reader.GetFieldValue<byte[]>(2)))] =
                    (reader.GetFieldValue<byte[]>(3), reader.GetGuid(4));
        }

        await transaction.CommitAsync(cancellationToken);

        var entries = new PaymentBatchEntry[items.Count];
        foreach (var (key, group) in groups)
        {
            var hasRecord = existing.TryGetValue(key, out var record);
            var isOurs = winners.ContainsKey(key);
            foreach (var index in group.Indexes)
            {
                var entry = prepared[index];
                entries[index] = hasRecord && (!isOurs || index > group.CandidateIndex)
                    ? new(Replay(record.RequestDigest, record.ResponseRef, entry.RequestDigest), null)
                    : isOurs && index == group.CandidateIndex
                        ? new(new(CreatePaymentOutcome.Succeeded, entry.Order!.Id), null)
                        : entry.Failure is not null
                            ? new(null, entry.Failure)
                            : new(new(CreatePaymentOutcome.RejectedByPolicy, null), null);
            }
        }

        return entries;
    }

    private static CreatePaymentResult Replay(byte[] storedDigest, Guid responseRef, byte[] requestDigest) =>
        storedDigest.AsSpan().SequenceEqual(requestDigest)
            ? new(CreatePaymentOutcome.Succeeded, responseRef)
            : new(CreatePaymentOutcome.Conflict, null);

    private static NpgsqlBatchCommand WinnersCommand(Group[] candidates, IReadOnlyList<PaymentCreation> items,
        Prepared[] prepared, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        var command = new NpgsqlBatchCommand(InsertWinners);
        var orders = candidates.Select(group => prepared[group.CandidateIndex].Order!).ToArray();
        var requests = candidates.Select(group => items[group.CandidateIndex].Request).ToArray();
        Add(command, NpgsqlDbType.Uuid, candidates.Select(group => group.TenantId).ToArray());
        Add(command, NpgsqlDbType.Text, candidates.Select(group => group.Operation).ToArray());
        Add(command, NpgsqlDbType.Bytea, candidates.Select(group => group.KeyDigest).ToArray());
        Add(command, NpgsqlDbType.Bytea, candidates.Select(group => prepared[group.CandidateIndex].RequestDigest).ToArray());
        Add(command, NpgsqlDbType.Uuid, orders.Select(order => order.Id).ToArray());
        Add(command, NpgsqlDbType.TimestampTz, orders.Select(_ => expiresAt).ToArray());
        Add(command, NpgsqlDbType.Bigint, orders.Select(order => order.Amount.AmountMinor).ToArray());
        Add(command, NpgsqlDbType.Text, orders.Select(order => order.Amount.Currency).ToArray());
        Add(command, NpgsqlDbType.Text, orders.Select(order => order.State.ToString()).ToArray());
        Add(command, NpgsqlDbType.Bigint, orders.Select(order => order.Version).ToArray());
        Add(command, NpgsqlDbType.Text, requests.Select(request => request.MerchantReference).ToArray());
        Add(command, NpgsqlDbType.Uuid, orders.Select(_ => Guid.NewGuid()).ToArray());
        Add(command, NpgsqlDbType.TimestampTz, orders.Select(_ => now).ToArray());
        return command;
    }

    private static NpgsqlBatchCommand ExistingCommand(IEnumerable<Group> groups)
    {
        var all = groups.ToArray();
        var command = new NpgsqlBatchCommand(ReadExisting);
        Add(command, NpgsqlDbType.Uuid, all.Select(group => group.TenantId).ToArray());
        Add(command, NpgsqlDbType.Text, all.Select(group => group.Operation).ToArray());
        Add(command, NpgsqlDbType.Bytea, all.Select(group => group.KeyDigest).ToArray());
        return command;
    }

    private static void Add<T>(NpgsqlBatchCommand command, NpgsqlDbType type, T[] values) =>
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | type, Value = values });

    private sealed class Prepared(byte[] keyDigest, byte[] requestDigest)
    {
        public byte[] KeyDigest { get; } = keyDigest;
        public byte[] RequestDigest { get; } = requestDigest;
        public PaymentOrder? Order { get; set; }
        public Exception? Failure { get; set; }
    }

    private sealed class Group(Guid tenantId, string operation, byte[] keyDigest)
    {
        public Guid TenantId { get; } = tenantId;
        public string Operation { get; } = operation;
        public byte[] KeyDigest { get; } = keyDigest;
        public int CandidateIndex { get; set; } = -1;
        public List<int> Indexes { get; } = [];
    }
}
