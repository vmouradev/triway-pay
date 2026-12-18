using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Ingest.Kafka;

public sealed class PaymentIngestJournalUnavailableException()
    : Exception("Payment ingest journal unavailable.");

internal sealed class KafkaPaymentIngestJournal(KafkaJournalOptions options) : IPaymentIngestJournal, IDisposable
{
    private readonly KafkaIngestConsumer consumer = new(options);
    private volatile IProducer<string, byte[]>? producer;

    internal async Task ProvisionAsync(CancellationToken cancellationToken)
    {
        if (producer is not null)
            return;
        using var admin = new AdminClientBuilder(new AdminClientConfig
        {
            BootstrapServers = options.BootstrapServers,
            AllowAutoCreateTopics = false
        }).Build();
        var topics = options.Topics().ToArray();
        var timeout = TimeSpan.FromSeconds(options.AckTimeoutSeconds);
        try
        {
            await admin.CreateTopicsAsync(topics, new CreateTopicsOptions { RequestTimeout = timeout })
                .WaitAsync(cancellationToken);
        }
        catch (CreateTopicsException error) when (error.Results.All(r => r.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
        {
        }

        var resources = topics.Select(t => new ConfigResource { Type = ResourceType.Topic, Name = t.Name });
        var configs = await admin.DescribeConfigsAsync(resources, new DescribeConfigsOptions { RequestTimeout = timeout })
            .WaitAsync(cancellationToken);
        foreach (var topic in topics)
        {
            var metadata = admin.GetMetadata(topic.Name, timeout).Topics.Single(t => t.Topic == topic.Name);
            var entries = configs.Single(c => c.ConfigResource.Name == topic.Name).Entries;
            var isRedpanda = entries.TryGetValue("write.caching", out var cache);
            if (metadata.Error.IsError || metadata.Partitions.Count != topic.NumPartitions ||
                metadata.Partitions.Any(p => p.Replicas.Length != topic.ReplicationFactor) ||
                (isRedpanda && !options.IsDurableRedpandaTopic(cache!.Value)) ||
                topic.Configs.Any(pair => !(isRedpanda && pair.Key is "min.insync.replicas" or "flush.messages")
                    && (!entries.TryGetValue(pair.Key, out var actual) || actual.Value != pair.Value)))
                throw new InvalidOperationException("Incompatible journal topic configuration.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        producer = new ProducerBuilder<string, byte[]>(options.Producer()).Build();
    }

    public Task AppendAsync(PaymentIngestRecord record, CancellationToken cancellationToken) =>
        PublishAsync(options.Topic, IngestEnvelope.Message(record), cancellationToken);

    private async Task PublishAsync(string topic, Message<string, byte[]> message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var client = producer ?? throw new PaymentIngestJournalUnavailableException();
        try
        {
            var result = await client.ProduceAsync(topic, message, cancellationToken);
            ValidateAck(result, topic);
        }
        catch (KafkaException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new PaymentIngestJournalUnavailableException();
        }
    }

    internal static void ValidateAck(DeliveryResult<string, byte[]> result, string topic)
    {
        if (result.Status != PersistenceStatus.Persisted || result.Topic != topic || result.Offset.Value < 0)
            throw new PaymentIngestJournalUnavailableException();
    }

    public Task<IReadOnlyList<IPaymentIngestEntry>> FetchAsync(int maxCount, TimeSpan maxWait,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxWait, TimeSpan.Zero);
        if (producer is null)
            throw new PaymentIngestJournalUnavailableException();
        return FetchWithDeadLettersAsync(maxCount, maxWait, cancellationToken);
    }

    private async Task<IReadOnlyList<IPaymentIngestEntry>> FetchWithDeadLettersAsync(int maxCount, TimeSpan maxWait,
        CancellationToken cancellationToken)
    {
        var entries = await consumer.FetchAsync(maxCount, maxWait, delivery => new Entry(this, delivery, options),
            cancellationToken);
        try
        {
            foreach (var (delivery, raw) in consumer.PendingPoison())
            {
                var message = new Message<string, byte[]>
                    { Key = raw.Key, Value = IngestEnvelope.Malformed(raw.Value), Headers = raw.Headers };
                await PublishAsync(options.DlqTopic, message, cancellationToken);
                consumer.Commit(delivery);
            }
        }
        catch (PaymentIngestJournalUnavailableException) when (entries.Count != 0)
        {
        }

        return entries;
    }

    private sealed class Entry(KafkaPaymentIngestJournal journal, KafkaIngestConsumer.Delivery delivery,
        KafkaJournalOptions options) : IPaymentIngestEntry
    {
        public PaymentIngestRecord Record => delivery.Record!;
        public int DeliveryAttempt => delivery.Attempt;

        public Task AckAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            journal.consumer.Commit(delivery);
            return Task.CompletedTask;
        }

        public async Task RetryLaterAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
            journal.consumer.EnsureCurrent(delivery);
            if (options.MaxDeliver > 0 && DeliveryAttempt >= options.MaxDeliver)
            {
                await RejectAsync("max_deliver", cancellationToken);
                return;
            }
            var message = IngestEnvelope.Message(Record, checked(DeliveryAttempt + 1), DateTimeOffset.UtcNow + delay);
            await journal.PublishAsync(options.RetryTopic, message, cancellationToken);
            await AckAsync(cancellationToken);
        }

        public async Task RejectAsync(string reasonCode, CancellationToken cancellationToken)
        {
            journal.consumer.EnsureCurrent(delivery);
            var message = IngestEnvelope.Message(Record, DeliveryAttempt);
            message.Value = IngestEnvelope.Rejection(message.Value, reasonCode);
            await journal.PublishAsync(options.DlqTopic, message, cancellationToken);
            await AckAsync(cancellationToken);
        }
    }

    public void Dispose()
    {
        consumer.Dispose();
        Interlocked.Exchange(ref producer, null)?.Dispose();
    }
}
