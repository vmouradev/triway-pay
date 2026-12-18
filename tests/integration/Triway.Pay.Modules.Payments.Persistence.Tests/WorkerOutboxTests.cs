using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class WorkerOutboxTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(19)]
    public async Task InvalidEnvelopeInBatchConsumesOneAttemptWithoutPublication(int attempts)
    {
        using var db = new RecordingConnection { Attempts = attempts };
        var publisher = new InMemoryEventPublisher();
        var relay = new OutboxRelay(db.Options, publisher, TimeProvider.System);

        await Assert.ThrowsAsync<ArgumentException>(() => relay.DispatchBatchAsync(db.Tenant, 10));

        Assert.Empty(publisher.Published);
        var update = Assert.Single(db.Writes);
        Assert.Contains("attempts = attempts + 1", update.Sql);
        Assert.Contains(nameof(ArgumentException), update.Values);
        Assert.Contains(db.EventId, update.Values);
        Assert.Contains(db.Tenant.Value, update.Values);
        Assert.Equal(attempts < 19, update.Values[1] is DateTimeOffset);
        Assert.Equal(attempts == 19, update.Values[2] is DateTimeOffset);
        Assert.Equal(attempts, update.Values[^1]);
        Assert.Equal(1, db.Commits);
    }

    [Theory]
    [InlineData(PaymentState.Unknown, "PaymentUnknown")]
    [InlineData(PaymentState.Captured, "PaymentCaptured")]
    [InlineData(PaymentState.Declined, null)]
    public async Task OutcomeAndItsNotificationUseOneInsert(PaymentState state, string? notification)
    {
        using var db = new RecordingConnection();
        var store = new PaymentAttemptStore(db.Options, TimeProvider.System);
        var attempt = new PaymentAttempt(Guid.NewGuid(), Guid.NewGuid(), new("payment-test"));
        var transition = new PaymentTransition(PaymentState.Processing, state, "psp.create", state.ToString(),
            DateTimeOffset.UtcNow, db.EventId, 2);

        var paymentId = Guid.NewGuid();
        Assert.True(await store.TryRecordOutcomeAsync(db.Tenant, paymentId, attempt, transition, default));

        var inserts = db.Writes.Where(w => w.Sql.StartsWith("INSERT INTO outbox", StringComparison.Ordinal)).ToList();
        var outcome = Assert.Single(inserts, w => !w.Values.Contains("JournalPosted"));
        Assert.Equal(notification == null ? 11 : 22, outcome.Values.Length);
        Assert.Contains("PaymentOutcomeRecorded", outcome.Values);
        Assert.Contains(db.EventId, outcome.Values);
        Assert.Contains(db.Tenant.Value, outcome.Values);
        if (notification != null)
        {
            Assert.Contains(notification, outcome.Values);
            Assert.Contains(db.EventId.ToString("D"), outcome.Values);
            var notificationId = Assert.IsType<Guid>(outcome.Values[11]);
            Assert.NotEqual(Guid.Empty, notificationId);
            Assert.NotEqual(db.EventId, notificationId);
            Assert.Equal(db.Tenant.Value, outcome.Values[12]);
            Assert.Equal(paymentId, outcome.Values[15]);
            Assert.Equal(transition.Version, outcome.Values[16]);
        }
        Assert.Equal(state == PaymentState.Captured, inserts.Any(w => w.Values.Contains("JournalPosted")));
        Assert.Equal(1, db.Commits);
    }

    private sealed class RecordingConnection : DbConnection
    {
        public TenantId Tenant { get; } = new(Guid.NewGuid());
        public Guid EventId { get; } = Guid.NewGuid();
        public int Attempts { get; init; }
        public int Commits { get; set; }
        public List<(string Sql, object?[] Values)> Writes { get; } = [];
        public DbContextOptions<PaymentsDbContext> Options =>
            new DbContextOptionsBuilder<PaymentsDbContext>().UseNpgsql(this).Options;
        private ConnectionState state;
        [AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "test";
        public override string DataSource => "test";
        public override string ServerVersion => "17.0";
        public override ConnectionState State => state;
        public override void Open() => state = ConnectionState.Open;
        public override void Close() => state = ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new Transaction(this, isolationLevel);
        protected override DbCommand CreateDbCommand() => new Command(this);
    }

    private sealed class Transaction(RecordingConnection db, IsolationLevel isolation) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => isolation;
        protected override DbConnection DbConnection => db;
        public override void Commit() => db.Commits++;
        public override void Rollback() { }
    }

    private sealed class Command(RecordingConnection db) : DbCommand
    {
        [AllowNull] public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = db;
        protected override DbTransaction? DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection { get; } = new NpgsqlCommand().Parameters;
        protected override DbParameter CreateDbParameter() => new NpgsqlParameter();
        public override void Cancel() { }
        public override void Prepare() => throw new NotSupportedException();
        public override object ExecuteScalar() => throw new NotSupportedException();

        public override int ExecuteNonQuery()
        {
            Assert.NotNull(DbTransaction);
            db.Writes.Add((CommandText, Parameters.Cast<DbParameter>().Select(p => p.Value).ToArray()));
            return 1;
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            var table = new DataTable();
            if (CommandText.Contains("FROM outbox", StringComparison.Ordinal))
            {
                string[] names = ["EventId", "Type", "SchemaVersion", "TenantId", "AggregateId", "AggregateVersion",
                    "OccurredAtUtc", "CorrelationId", "CausationId", "Payload", "Attempts"];
                object[] values = [db.EventId, "PaymentCreated", 1, db.Tenant.Value, Guid.NewGuid(), 0L,
                    DateTimeOffset.UtcNow, "test", "test", "[]", db.Attempts];
                for (var i = 0; i < names.Length; i++)
                    table.Columns.Add(names[i], values[i].GetType());
                table.Rows.Add(values);
            }
            else
            {
                Assert.Contains("FROM payments", CommandText);
                table.Columns.Add("AmountMinor", typeof(long));
                table.Columns.Add("Currency", typeof(string));
                table.Rows.Add(100L, "BRL");
            }
            return table.CreateDataReader();
        }
    }
}
