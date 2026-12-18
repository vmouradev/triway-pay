using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Ingest.Kafka.Tests;

public sealed class JournalTests
{
    internal const string Prefix = "PaymentIngest:Journal:Kafka:";

    internal static PaymentIngestRecord Record() =>
        new(Guid.NewGuid(), new(Guid.NewGuid()), "payments.create", Guid.NewGuid().ToString("N"),
            new(12345, "BRL", "pix", "ação 日本語"), DateTimeOffset.UtcNow);

    [Fact]
    public void KeyAndVersionedEnvelopePreserveIdentityAndAttempt()
    {
        var record = Record();
        var due = DateTimeOffset.UtcNow.AddMinutes(1);
        var message = IngestEnvelope.Message(record, 2, due);
        Assert.Equal(record.PaymentId.ToString("D"), message.Key);
        Assert.Equal(record, IngestEnvelope.Decode(message.Value));
        Assert.Equal(2, IngestEnvelope.Attempt(message.Headers));
        Assert.Equal(due, IngestEnvelope.Due(message.Headers));
        Assert.Throws<JsonException>(() => IngestEnvelope.Decode("""{"v":2}"""u8.ToArray()));
        Assert.Throws<JsonException>(() => IngestEnvelope.Decode("""{"v":1,"record":{}}"""u8.ToArray()));
    }

    [Fact]
    public void OnlyPersistedAckForExpectedTopicConfirmsAppend()
    {
        var result = new DeliveryResult<string, byte[]> { Topic = "main", Status = PersistenceStatus.Persisted, Offset = 0 };
        KafkaPaymentIngestJournal.ValidateAck(result, "main");
        Assert.Throws<PaymentIngestJournalUnavailableException>(() => KafkaPaymentIngestJournal.ValidateAck(result, "other"));
        result.Status = PersistenceStatus.PossiblyPersisted;
        Assert.Throws<PaymentIngestJournalUnavailableException>(() => KafkaPaymentIngestJournal.ValidateAck(result, "main"));
        result.Status = PersistenceStatus.NotPersisted;
        Assert.Throws<PaymentIngestJournalUnavailableException>(() => KafkaPaymentIngestJournal.ValidateAck(result, "main"));
    }

    [Fact]
    public void RedpandaRequiresTheConfiguredMinimumToMatchItsQuorum()
    {
        var config = new ConfigurationManager
        {
            [Prefix + "BootstrapServers"] = "localhost:29092",
            [Prefix + "Partitions"] = "6",
            [Prefix + "ReplicationFactor"] = "3",
            [Prefix + "MinInSyncReplicas"] = "2"
        };
        var options = new KafkaJournalOptions(config);
        Assert.All(options.Topics(), topic =>
        {
            Assert.Equal(6, topic.NumPartitions);
            Assert.Equal(3, topic.ReplicationFactor);
            Assert.Equal("2", topic.Configs["min.insync.replicas"]);
        });
        Assert.True(options.IsDurableRedpandaTopic("false"));
        Assert.False(options.IsDurableRedpandaTopic("true"));
        Assert.False(options.IsDurableRedpandaTopic(null));
        foreach (var minimum in new[] { "1", "3" })
        {
            config[Prefix + "MinInSyncReplicas"] = minimum;
            Assert.False(new KafkaJournalOptions(config).IsDurableRedpandaTopic("false"));
        }
    }

    [Fact]
    public void ConfiguresDurableDeliveryAndManualOffsets()
    {
        var options = new KafkaJournalOptions(new ConfigurationManager
        {
            [Prefix + "BootstrapServers"] = "localhost:9092,broker:9093",
            [Prefix + "LingerMs"] = "8", [Prefix + "BatchBytes"] = "65536",
            [Prefix + "AckTimeoutSeconds"] = "3", [Prefix + "ReplicationFactor"] = "3",
            [Prefix + "MinInSyncReplicas"] = "2", [Prefix + "RetentionMs"] = "86400000"
        });
        var producer = options.Producer();
        Assert.True(producer.EnableIdempotence);
        Assert.False(producer.AllowAutoCreateTopics);
        Assert.False(options.Consumer().AllowAutoCreateTopics);
        Assert.Equal(Acks.All, producer.Acks);
        Assert.Equal(8, producer.LingerMs);
        Assert.Equal(65536, producer.BatchSize);
        Assert.Equal(3000, producer.MessageTimeoutMs);
        Assert.True(options.Consumer().EnableAutoCommit);
        Assert.Equal(1000, options.Consumer().AutoCommitIntervalMs);
        Assert.False(options.Consumer().EnableAutoOffsetStore);
        Assert.Equal(AutoOffsetReset.Earliest, options.Consumer().AutoOffsetReset);
        Assert.Equal(3, options.Topics().Count());
        Assert.All(options.Topics(), topic =>
        {
            Assert.Equal("2", topic.Configs["min.insync.replicas"]);
            Assert.Equal("86400000", topic.Configs["retention.ms"]);
            Assert.Equal("1", topic.Configs["flush.messages"]);
        });
    }

    [Theory]
    [InlineData("BootstrapServers", null)]
    [InlineData("BootstrapServers", "bad://user@host:9092")]
    [InlineData("BootstrapServers", "host:0")]
    [InlineData("BootstrapServers", "host:9092,")]
    [InlineData("Topic", "..")]
    [InlineData("RetryTopic", "main")]
    [InlineData("DlqTopic", "a/b")]
    [InlineData("ConsumerGroup", " ")]
    [InlineData("Partitions", "0")]
    [InlineData("ReplicationFactor", "32768")]
    [InlineData("MinInSyncReplicas", "2")]
    [InlineData("RetentionMs", "0")]
    [InlineData("LingerMs", "900001")]
    [InlineData("BatchBytes", "0")]
    [InlineData("AckTimeoutSeconds", "0")]
    [InlineData("MaxDeliver", "-2")]
    public void RejectsBadConfigurationWithoutEchoingIt(string key, string? value)
    {
        var config = new ConfigurationManager { [Prefix + "BootstrapServers"] = "localhost:9092", [Prefix + "Topic"] = "main" };
        config[Prefix + key] = value;
        var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddKafkaPaymentIngestJournal(config));
        Assert.Contains(Prefix + key, error.Message);
        Assert.DoesNotContain("://", error.Message);
    }

    [Fact]
    public async Task CannotAppendBeforeProvisioning()
    {
        var config = new ConfigurationManager { [Prefix + "BootstrapServers"] = "localhost:9092" };
        await using var services = new ServiceCollection().AddKafkaPaymentIngestJournal(config).BuildServiceProvider();
        var journal = services.GetRequiredService<IPaymentIngestJournal>();
        Assert.Same(journal, services.GetRequiredService<IPaymentIngestJournal>());
        await Assert.ThrowsAsync<PaymentIngestJournalUnavailableException>(() => journal.AppendAsync(Record(), default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => journal.AppendAsync(Record(), new(true)));
    }
}
