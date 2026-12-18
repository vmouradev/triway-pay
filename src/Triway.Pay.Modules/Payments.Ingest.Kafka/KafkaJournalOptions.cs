using System.Globalization;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Configuration;

namespace Triway.Pay.Modules.Payments.Ingest.Kafka;

internal sealed class KafkaJournalOptions
{
    private const string Prefix = "PaymentIngest:Journal:Kafka:";

    public string BootstrapServers { get; }
    public string Topic { get; }
    public string RetryTopic { get; }
    public string DlqTopic { get; }
    public string ConsumerGroup { get; }
    public int Partitions { get; }
    public short ReplicationFactor { get; }
    public int MinInSyncReplicas { get; }
    public long RetentionMs { get; }
    public int LingerMs { get; }
    public int BatchBytes { get; }
    public int AckTimeoutSeconds { get; }
    public int MaxDeliver { get; }

    public KafkaJournalOptions(IConfiguration configuration)
    {
        BootstrapServers = configuration[Prefix + nameof(BootstrapServers)] ?? "";
        if (!BootstrapServers.Split(',').All(IsBroker))
            throw Invalid(nameof(BootstrapServers));

        Topic = Name(nameof(Topic), "payments.ingest");
        RetryTopic = Name(nameof(RetryTopic), "payments.ingest.retry");
        DlqTopic = Name(nameof(DlqTopic), "payments.ingest.dlq");
        ConsumerGroup = Name(nameof(ConsumerGroup), "payment_drain");
        if (RetryTopic == Topic)
            throw Invalid(nameof(RetryTopic));
        if (DlqTopic == Topic || DlqTopic == RetryTopic)
            throw Invalid(nameof(DlqTopic));

        Partitions = (int)Number(nameof(Partitions), 1, int.MaxValue);
        ReplicationFactor = (short)Number(nameof(ReplicationFactor), 1, short.MaxValue);
        MinInSyncReplicas = (int)Number(nameof(MinInSyncReplicas), ReplicationFactor / 2 + 1, ReplicationFactor);
        RetentionMs = Number(nameof(RetentionMs), -1, long.MaxValue);
        LingerMs = (int)Number(nameof(LingerMs), 5, 900000);
        BatchBytes = (int)Number(nameof(BatchBytes), 1000000, int.MaxValue);
        AckTimeoutSeconds = (int)Number(nameof(AckTimeoutSeconds), 30, int.MaxValue / 1000);
        MaxDeliver = (int)Number(nameof(MaxDeliver), -1, int.MaxValue);
        if (LingerMs >= AckTimeoutSeconds * 1000)
            throw Invalid(nameof(LingerMs));

        string Name(string key, string fallback)
        {
            var name = configuration[Prefix + key] ?? fallback;
            return name is not ("." or "..") && name.Length is > 0 and <= 249 &&
                name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') ? name : throw Invalid(key);
        }

        long Number(string key, long fallback, long max)
        {
            var raw = configuration[Prefix + key];
            if (raw is null)
                return fallback;
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                && ((value > 0 && value <= max) || (value == 0 && key == nameof(LingerMs))
                    || (value == -1 && fallback == -1)))
                return value;
            throw Invalid(key);
        }
    }

    private static bool IsBroker(string address)
    {
        var split = address.LastIndexOf(':');
        return split > 0 && Uri.CheckHostName(address[..split]) != UriHostNameType.Unknown
            && (!address[..split].Contains(':') || address.StartsWith('[') && address[split - 1] == ']')
            && ushort.TryParse(address.AsSpan(split + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && port > 0;
    }

    private static InvalidOperationException Invalid(string key) => new($"Invalid configuration for {Prefix}{key}.");

    public bool IsDurableRedpandaTopic(string? writeCaching) =>
        writeCaching == "false" && MinInSyncReplicas == ReplicationFactor / 2 + 1;

    public ProducerConfig Producer() => new()
    {
        BootstrapServers = BootstrapServers,
        AllowAutoCreateTopics = false,
        Acks = Acks.All,
        EnableIdempotence = true,
        LingerMs = LingerMs,
        BatchSize = BatchBytes,
        MessageTimeoutMs = AckTimeoutSeconds * 1000
    };

    public ConsumerConfig Consumer() => new()
    {
        BootstrapServers = BootstrapServers,
        AllowAutoCreateTopics = false,
        GroupId = ConsumerGroup,
        AutoOffsetReset = AutoOffsetReset.Earliest,
        EnableAutoCommit = true,
        AutoCommitIntervalMs = 1000,
        EnableAutoOffsetStore = false
    };

    public IEnumerable<TopicSpecification> Topics() =>
        new[] { Topic, RetryTopic, DlqTopic }.Select(name => new TopicSpecification
        {
            Name = name,
            NumPartitions = Partitions,
            ReplicationFactor = ReplicationFactor,
            Configs = new()
            {
                ["min.insync.replicas"] = MinInSyncReplicas.ToString(CultureInfo.InvariantCulture),
                ["retention.ms"] = RetentionMs.ToString(CultureInfo.InvariantCulture),
                ["retention.bytes"] = "-1",
                ["cleanup.policy"] = "delete",
                ["flush.messages"] = "1"
            }
        });
}
