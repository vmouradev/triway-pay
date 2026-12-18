using System.Diagnostics;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Triway.Pay.Modules.Payments.Application;
using Xunit.Abstractions;
using static Triway.Pay.Modules.Payments.Ingest.Kafka.Tests.JournalTests;

namespace Triway.Pay.Modules.Payments.Ingest.Kafka.Tests;

public sealed class JournalIntegrationTests(ITestOutputHelper output) : IAsyncLifetime
{
    private sealed class KafkaFactAttribute : FactAttribute
    {
        public KafkaFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRIWAY_TEST_KAFKA_BOOTSTRAP")))
                Skip = "TRIWAY_TEST_KAFKA_BOOTSTRAP ausente";
        }
    }

    private readonly string topic = "ingest-" + Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
    private CancellationToken Token => timeout.Token;
    private ServiceProvider services = null!;
    private KafkaPaymentIngestJournal journal = null!;
    private KafkaJournalOptions options = null!;

    public Task InitializeAsync() => OpenAsync();

    private async Task OpenAsync(int maxDeliver = -1)
    {
        var config = new ConfigurationManager
        {
            [Prefix + "BootstrapServers"] = Environment.GetEnvironmentVariable("TRIWAY_TEST_KAFKA_BOOTSTRAP"),
            [Prefix + "Topic"] = topic, [Prefix + "DlqTopic"] = topic + "-dlq",
            [Prefix + "RetryTopic"] = topic + "-retry", [Prefix + "ConsumerGroup"] = topic,
            [Prefix + "MaxDeliver"] = maxDeliver.ToString(), [Prefix + "Partitions"] = "1"
        };
        services = new ServiceCollection().AddKafkaPaymentIngestJournal(config).BuildServiceProvider();
        options = services.GetRequiredService<KafkaJournalOptions>();
        journal = Assert.IsType<KafkaPaymentIngestJournal>(services.GetRequiredService<IPaymentIngestJournal>());
        await journal.ProvisionAsync(Token);
    }

    public async Task DisposeAsync()
    {
        await services.DisposeAsync();
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = options.BootstrapServers }).Build();
        await admin.DeleteTopicsAsync(options.Topics().Select(t => t.Name));
        timeout.Dispose();
    }

    private async Task<IPaymentIngestEntry> NextAsync() =>
        Assert.Single(await journal.FetchAsync(1, TimeSpan.FromSeconds(15), Token));

    [KafkaFact]
    public async Task AckSurvivesReopeningTheGroup()
    {
        var record = Record();
        await journal.AppendAsync(record, Token);
        var entry = await NextAsync();
        Assert.Equal(record, entry.Record);
        Assert.Equal(1, entry.DeliveryAttempt);
        await entry.AckAsync(Token);
        await services.DisposeAsync();
        await OpenAsync();
        var next = Record();
        await journal.AppendAsync(next, Token);
        Assert.Equal(next, (await NextAsync()).Record);
    }

    [KafkaFact]
    public async Task MalformedMessageGoesToTheDeadLetterAndNeverBlocksTheQueue()
    {
        using (var raw = new ProducerBuilder<string, byte[]>(options.Producer()).Build())
        {
            await raw.ProduceAsync(options.Topic, new Message<string, byte[]> { Key = "x", Value = [1, 2, 3] }, Token);
            await raw.ProduceAsync(options.Topic, new Message<string, byte[]> { Key = "y", Value = "{\"v\":2}"u8.ToArray() }, Token);
        }

        var valid = Record();
        await journal.AppendAsync(valid, Token);

        var entry = await NextAsync();
        Assert.Equal(valid, entry.Record);
        await entry.AckAsync(Token);

        using var dlq = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = options.BootstrapServers, GroupId = "dlq-" + Guid.NewGuid().ToString("N"),
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        dlq.Subscribe(options.DlqTopic);
        var keys = new List<string>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (keys.Count < 2 && DateTime.UtcNow < deadline)
            if (dlq.Consume(TimeSpan.FromSeconds(1)) is { } message)
            {
                Assert.Contains("malformed", System.Text.Encoding.UTF8.GetString(message.Message.Value));
                keys.Add(message.Message.Key);
            }
        Assert.Equal(["x", "y"], keys.Order());

        await services.DisposeAsync();
        await OpenAsync();
        var next = Record();
        await journal.AppendAsync(next, Token);
        Assert.Equal(next, (await NextAsync()).Record);
    }

    [KafkaFact]
    public async Task LaterAckCannotSkipUnfinishedPaymentAfterFailure()
    {
        var first = Record();
        await journal.AppendAsync(first, Token);
        await journal.AppendAsync(Record(), Token);
        Assert.Equal(first, (await NextAsync()).Record);
        await (await NextAsync()).AckAsync(Token);
        await services.DisposeAsync();
        await OpenAsync();
        Assert.Equal(first, (await NextAsync()).Record);
    }

    [KafkaFact]
    public async Task CancelledDlqPublishLeavesSourceUncommitted()
    {
        var record = Record();
        await journal.AppendAsync(record, Token);
        var entry = await NextAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => entry.RejectAsync("conflict", new(true)));
        await services.DisposeAsync();
        await OpenAsync();
        Assert.Equal(record, (await NextAsync()).Record);
    }

    [KafkaFact]
    public async Task RetryDoesNotBlockMainOrEarlierDueRetry()
    {
        var first = Record();
        var next = Record();
        await journal.AppendAsync(first, Token);
        await journal.AppendAsync(next, Token);
        var entry = await NextAsync();
        var timer = Stopwatch.StartNew();
        await entry.RetryLaterAsync(TimeSpan.FromSeconds(3), Token);
        var second = await NextAsync();
        Assert.Equal(next, second.Record);
        await second.RetryLaterAsync(TimeSpan.Zero, Token);
        var immediate = await NextAsync();
        Assert.Equal(next, immediate.Record);
        await immediate.AckAsync(Token);
        Assert.Empty(await journal.FetchAsync(1, TimeSpan.FromMilliseconds(100), Token));
        var retry = await NextAsync();
        Assert.True(timer.Elapsed >= TimeSpan.FromSeconds(3));
        Assert.Equal(2, retry.DeliveryAttempt);
        Assert.Equal(first, retry.Record);
        await retry.AckAsync(Token);
    }

    [KafkaFact]
    public async Task RejectPreservesReasonAndEnvelope()
    {
        var record = Record();
        await journal.AppendAsync(record, Token);
        await (await NextAsync()).RejectAsync("conflict", Token);
        CheckDlq(record, "conflict");
    }

    [KafkaFact]
    public async Task RetryLimitRoutesToDlq()
    {
        await services.DisposeAsync();
        await OpenAsync(1);
        var record = Record();
        await journal.AppendAsync(record, Token);
        await (await NextAsync()).RetryLaterAsync(TimeSpan.Zero, Token);
        CheckDlq(record, "max_deliver");
    }

    private void CheckDlq(PaymentIngestRecord record, string reason)
    {
        using var reader = new ConsumerBuilder<string, byte[]>(options.Consumer()).Build();
        reader.Assign(new TopicPartitionOffset(options.DlqTopic, 0, Offset.Beginning));
        var result = reader.Consume(TimeSpan.FromSeconds(10));
        Assert.Equal(record.PaymentId.ToString("D"), result.Message.Key);
        using var json = JsonDocument.Parse(result.Message.Value);
        Assert.Equal(reason, json.RootElement.GetProperty("reasonCode").GetString());
        Assert.Equal(record, IngestEnvelope.Decode(JsonSerializer.SerializeToUtf8Bytes(json.RootElement.GetProperty("envelope"))));
    }

    [KafkaFact]
    public async Task ConcurrentDurableAppends()
    {
        const int count = 50000;
        const int concurrency = 512;
        await journal.AppendAsync(Record(), Token);
        var timer = Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(0, count),
            new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = Token },
            async (_, token) => await journal.AppendAsync(Record(), token));
        timer.Stop();
        output.WriteLine($"{count} acks, concurrency {concurrency}, {timer.Elapsed.TotalSeconds:F4} s, {count / timer.Elapsed.TotalSeconds:F1} msg/s, sample {IngestEnvelope.Message(Record()).Value.Length} bytes");
    }
}
