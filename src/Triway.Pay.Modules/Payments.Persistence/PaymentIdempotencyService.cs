using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Persistence;

/// <summary>Persistência interna para um tenant já autenticado e autorizado pelo chamador.</summary>
public sealed partial class PaymentIdempotencyService : IPaymentCreator, IPaymentReader
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private readonly DbContextOptions<PaymentsDbContext> _options;
    private readonly PooledReads _reads;
    private readonly PaymentPolicy _policy;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _retention;
    private readonly bool _isJournalEnabled;

    public PaymentIdempotencyService(
        DbContextOptions<PaymentsDbContext> options, PaymentPolicy policy, TimeProvider clock, TimeSpan retention,
        bool isJournalEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        _options = options;
        _reads = new(options);
        _policy = policy;
        _clock = clock;
        _retention = retention;
        _isJournalEnabled = isJournalEnabled;
    }

    internal Guid NewPaymentId(TenantId tenantId, string operation, string idempotencyKey) =>
        _isJournalEnabled ? PaymentIdentity.For(tenantId, operation, idempotencyKey) : Guid.NewGuid();

    public async Task<CreatePaymentResult> CreateAsync(TenantId tenantId, string operation, string idempotencyKey,
        CreatePaymentRequest request, CancellationToken cancellationToken = default)
    {
        var result = await CreateSingleAsync(tenantId, operation, idempotencyKey, request, cancellationToken);
        PaymentIngestMetrics.DatabaseResult(result);
        return result;
    }

    internal async Task<CreatePaymentResult> CreateSingleAsync(TenantId tenantId, string operation, string idempotencyKey,
        CreatePaymentRequest request, CancellationToken cancellationToken)
    {
        Validate(tenantId, operation, idempotencyKey, request);

        var keyDigest = SHA256.HashData(Utf8.GetBytes(idempotencyKey));
        var requestDigest = HashRequest(request);
        await using var db = new PaymentsDbContext(_options);
        var matchingKey = db.IdempotencyRecords.AsNoTracking()
            .Where(row => row.TenantId == tenantId.Value && row.Operation == operation && row.KeyDigest == keyDigest);

        var previous = await matchingKey.SingleOrDefaultAsync(cancellationToken);
        if (previous is not null)
            return Replay(previous, requestDigest);

        var amount = Money.Create(request.AmountMinor, request.Currency);
        if (_policy.IsAboveLimit(amount))
            return new(CreatePaymentOutcome.RejectedByPolicy, null);

        var paymentId = NewPaymentId(tenantId, operation, idempotencyKey);
        var order = new PaymentOrder(paymentId, tenantId, amount, _policy, _clock);
        var expiresAt = _clock.GetUtcNow().ToUniversalTime() + _retention;

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        // A chave primária composta é a autoridade. A FK diferida exige o pagamento no mesmo commit.
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO idempotency_records
                (tenant_id, operation, key_digest, request_digest, response_ref, status, expires_at)
            VALUES ({tenantId.Value}, {operation}, {keyDigest}, {requestDigest}, {paymentId}, 'Completed', {expiresAt})
            ON CONFLICT ON CONSTRAINT pk_idempotency_records DO NOTHING
            """, cancellationToken);

        if (inserted == 0)
        {
            // Em READ COMMITTED, a consulta seguinte enxerga o commit que venceu o INSERT.
            return Replay(await matchingKey.SingleAsync(cancellationToken), requestDigest);
        }

        db.Payments.Add(new PaymentRow
        {
            TenantId = order.TenantId.Value,
            Id = order.Id,
            AmountMinor = order.Amount.AmountMinor,
            Currency = order.Amount.Currency,
            State = order.State,
            Version = order.Version,
            MerchantReference = request.MerchantReference
        });
        await db.SaveChangesAsync(cancellationToken);

        var created = new IntegrationEvent(Guid.NewGuid(), "PaymentCreated", 1, order.TenantId.Value, order.Id,
            order.Version, _clock.GetUtcNow().ToUniversalTime(), null, null, "{}");
        await OutboxWriter.InsertAsync(db, created, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new(CreatePaymentOutcome.Succeeded, order.Id);
    }

    internal static void Validate(TenantId tenantId, string operation, string idempotencyKey,
        CreatePaymentRequest request)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Currency);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Method);
    }

    private static CreatePaymentResult Replay(IdempotencyRecord previous, byte[] requestDigest) =>
        previous.RequestDigest.AsSpan().SequenceEqual(requestDigest)
            ? new(CreatePaymentOutcome.Succeeded, previous.ResponseRef)
            : new(CreatePaymentOutcome.Conflict, null);

    public async Task<PaymentOrder?> FindAsync(TenantId tenantId, Guid paymentId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var lease = await _reads.LeaseAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT amount_minor, currency, state, version FROM payments WHERE tenant_id = $1 AND id = $2
            """, lease.Connection) { Parameters = { new() { Value = tenantId.Value }, new() { Value = paymentId } } };
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;

        return PaymentOrder.Rehydrate(paymentId, tenantId, Money.Create(reader.GetInt64(0), reader.GetString(1)),
            Enum.Parse<PaymentState>(reader.GetString(2)), reader.GetInt64(3), _clock);
    }

    public async Task<PaymentDetail?> FindDetailAsync(TenantId tenantId, Guid paymentId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var db = new PaymentsDbContext(_options);
        var row = await db.Database.SqlQuery<DetailRow>($"""
            SELECT p.id AS "Id", p.state AS "State", p.amount_minor AS "AmountMinor",
                   p.currency AS "Currency", p.created_at AS "CreatedAt", p.merchant_ref AS "MerchantReference",
                   t.occurred_at AS "ChangedAt"
            FROM payments p
            LEFT JOIN payment_transitions t ON t.tenant_id = p.tenant_id
                AND t.payment_id = p.id AND t.version = p.version
            WHERE p.tenant_id = {tenantId.Value} AND p.id = {paymentId}
            """).SingleOrDefaultAsync(ct);

        return row is null ? null : new PaymentDetail(row.Id, Enum.Parse<PaymentState>(row.State),
            row.AmountMinor, row.Currency, row.CreatedAt, row.ChangedAt, row.MerchantReference);
    }

    private sealed record DetailRow(Guid Id, string State, long AmountMinor, string Currency,
        DateTimeOffset CreatedAt, string? MerchantReference, DateTimeOffset? ChangedAt);

    private static byte[] HashRequest(CreatePaymentRequest request)
    {
        // Formato canônico: amountMinor em int64 little-endian, currency e method em UTF-8
        // com comprimento em bytes (inteiro de 7 bits por byte, bit alto indica continuação).
        // merchantReference tem um byte de presença (0 ou 1), seguido da string no mesmo formato
        // quando presente. Strings são exatas, sem normalização. Null e vazio geram bytes distintos.
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Utf8, leaveOpen: true);
        writer.Write(request.AmountMinor);
        writer.Write(request.Currency);
        writer.Write(request.Method);
        writer.Write(request.MerchantReference is not null);
        if (request.MerchantReference is not null)
            writer.Write(request.MerchantReference);
        writer.Flush();
        return SHA256.HashData(bytes.ToArray());
    }
}
