using System.Collections.Concurrent;
using System.Diagnostics;
using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using Triway.Pay.Modules.Payments.Application;
using Xunit.Abstractions;
using static Triway.Pay.Modules.Payments.Ingest.Kafka.Tests.JournalTests;

namespace Triway.Pay.Modules.Payments.Ingest.Kafka.Tests;

[Collection("Kafka laboratory")]
public sealed class R3IntegrationTests(ITestOutputHelper output) : IDisposable
{
    private sealed class R3FactAttribute : FactAttribute
    {
        public R3FactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRIWAY_TEST_KAFKA_BOOTSTRAP")))
                Skip = "TRIWAY_TEST_KAFKA_BOOTSTRAP ausente";
        }
    }

    private readonly CancellationTokenSource timeout = new(TimeSpan.FromMinutes(5));
    private CancellationToken Token => timeout.Token;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    private static KafkaJournalOptions Options(string topic, int replicas = 3, int partitions = 6, int minimum = 2) =>
        new(new ConfigurationManager
        {
            [Prefix + "BootstrapServers"] = Environment.GetEnvironmentVariable("TRIWAY_TEST_KAFKA_BOOTSTRAP"),
            [Prefix + "Topic"] = topic, [Prefix + "RetryTopic"] = topic + "-retry",
            [Prefix + "DlqTopic"] = topic + "-dlq", [Prefix + "ConsumerGroup"] = topic,
            [Prefix + "Partitions"] = partitions.ToString(), [Prefix + "ReplicationFactor"] = replicas.ToString(),
            [Prefix + "MinInSyncReplicas"] = minimum.ToString()
        });

    private async Task WithTopicsAsync(Func<KafkaJournalOptions, Task> scenario, int replicas = 3)
    {
        var topic = "lab-" + Guid.NewGuid().ToString("N");
        var options = replicas == 1 ? Options(topic, 1, 1, 1) : Options(topic);
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = options.BootstrapServers }).Build();
        using (var setup = new KafkaPaymentIngestJournal(options))
            await setup.ProvisionAsync(Token);
        try
        {
            await scenario(options);
        }
        finally
        {
            await admin.DeleteTopicsAsync(options.Topics().Select(t => t.Name));
        }
    }

    [R3Fact]
    public Task RejectsExistingIncompatibleTopics() => WithTopicsAsync(async options =>
    {
        foreach (var mismatch in new[] { Options(options.Topic, partitions: 1), Options(options.Topic, 1, 6, 1),
                     Options(options.Topic, minimum: 3) })
        {
            using var journal = new KafkaPaymentIngestJournal(mismatch);
            await Assert.ThrowsAsync<InvalidOperationException>(() => journal.ProvisionAsync(Token));
            await Assert.ThrowsAsync<PaymentIngestJournalUnavailableException>(() => journal.AppendAsync(Record(), Token));
        }
    });

    [R3Fact]
    public Task FourDrainersCommitOnlyCompletePrefixesPerPartition() => WithTopicsAsync(async options =>
    {
        using var reader = new ConsumerBuilder<string, byte[]>(options.Consumer()).Build();
        var expected = new Dictionary<TopicPartition, long>();
        var gaps = new HashSet<Guid>();
        var replay = new HashSet<Guid>();
        using (var journal = new KafkaPaymentIngestJournal(options))
        {
            await journal.ProvisionAsync(Token);
            var ids = await PublishAsync(journal, 600, "prefix");
            for (var index = 0; index < 6; index++)
            {
                var partition = new TopicPartition(options.Topic, index);
                var high = reader.QueryWatermarkOffsets(partition, Wait).High.Value;
                Assert.True(high >= 3);
                expected.Add(partition, index % 2 == 0 ? 1 : high);
                if (index % 2 != 0)
                    continue;
                reader.Assign(new TopicPartitionOffset(partition, 1));
                for (long offset = 1; offset < high; offset++)
                {
                    var message = reader.Consume(Token);
                    Assert.Equal(offset, message.Offset.Value);
                    var id = Guid.Parse(message.Message.Key);
                    if (offset == 1)
                        gaps.Add(id);
                    replay.Add(id);
                }
            }
            reader.Unassign();
            await DrainAsync(journal, ids, gaps);
        }
        foreach (var position in reader.Committed(expected.Keys, Wait))
            Assert.Equal(expected[position.TopicPartition], position.Offset.Value);
        using var reopened = new KafkaPaymentIngestJournal(options);
        await reopened.ProvisionAsync(Token);
        await DrainAsync(reopened, replay, []);
    });

    private async Task<HashSet<Guid>> PublishAsync(KafkaPaymentIngestJournal journal, int count, string phase)
    {
        var ids = new Guid[count];
        var timer = Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(0, count),
            new ParallelOptions { MaxDegreeOfParallelism = 512, CancellationToken = Token },
            async (index, token) =>
            {
                var record = Record();
                await journal.AppendAsync(record, token);
                ids[index] = record.PaymentId;
            });
        timer.Stop();
        output.WriteLine($"{phase}: {count} acks, {timer.Elapsed.TotalSeconds:F4} s, {count / timer.Elapsed.TotalSeconds:F1} msg/s");
        var unique = ids.ToHashSet();
        Assert.Equal(count, unique.Count);
        return unique;
    }

    private async Task DrainAsync(KafkaPaymentIngestJournal journal, HashSet<Guid> ids, HashSet<Guid> gaps)
    {
        var seen = new ConcurrentDictionary<Guid, byte>();
        var remaining = ids.Count;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = 0;

        async Task DrainWorkerAsync()
        {
            var entries = await journal.FetchAsync(1, Wait, Token);
            Assert.Single(entries);
            if (Interlocked.Increment(ref ready) == 4)
                start.SetResult();
            await start.Task.WaitAsync(Wait, Token);
            while (true)
            {
                foreach (var entry in entries)
                {
                    var id = entry.Record.PaymentId;
                    Assert.Contains(id, ids);
                    Assert.True(seen.TryAdd(id, 0), $"Duplicate PaymentId {id}");
                    if (!gaps.Contains(id))
                        await entry.AckAsync(Token);
                    Interlocked.Decrement(ref remaining);
                }
                if (Volatile.Read(ref remaining) == 0)
                    return;
                entries = await journal.FetchAsync(64, TimeSpan.FromMilliseconds(200), Token);
            }
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => DrainWorkerAsync()));
        Assert.True(ids.SetEquals(seen.Keys));
        Assert.Empty(await journal.FetchAsync(1, TimeSpan.FromMilliseconds(500), Token));
        output.WriteLine($"Consumed {seen.Count} unique PaymentIds, 0 duplicates, 0 missing, {gaps.Count} held");
    }

    private sealed class LabFactAttribute : FactAttribute
    {
        public LabFactAttribute(string variable)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRIWAY_TEST_KAFKA_BOOTSTRAP")) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
                Skip = $"Requires isolated R3 lab and {variable}";
        }
    }

    [LabFact("TRIWAY_R3_BENCHMARK")]
    public async Task CompareReplicationAsync()
    {
        output.WriteLine($"Concurrency 512, sample {IngestEnvelope.Message(Record()).Value.Length} bytes");
        for (var run = 1; run <= 3; run++)
        {
            foreach (var replicas in new[] { 1, 3 })
            {
                await WithTopicsAsync(async options =>
                {
                    using var journal = new KafkaPaymentIngestJournal(options);
                    await journal.ProvisionAsync(Token);
                    await journal.AppendAsync(Record(), Token);
                    await PublishAsync(journal, 50000, $"Run {run} RF{replicas} P{options.Partitions}");
                }, replicas);
            }
        }
    }

    [LabFact("TRIWAY_R3_SYNC")]
    public Task BrokerLossAsync() => WithTopicsAsync(async options =>
    {
        var directory = Environment.GetEnvironmentVariable("TRIWAY_R3_SYNC")!;
        var count = int.Parse(Environment.GetEnvironmentVariable("TRIWAY_R3_COUNT")!);
        using var journal = new KafkaPaymentIngestJournal(options);
        await journal.ProvisionAsync(Token);
        var ids = await PublishAsync(journal, count, "before");
        await SignalAsync("kill", "down");
        ids.UnionWith(await PublishAsync(journal, count, "during"));
        await SignalAsync("restart", "healthy");
        ids.UnionWith(await PublishAsync(journal, count, "after"));
        Assert.Equal(3 * count, ids.Count);
        using var reader = new ConsumerBuilder<string, byte[]>(options.Consumer()).Build();
        var total = Enumerable.Range(0, options.Partitions)
            .Sum(index => reader.QueryWatermarkOffsets(new TopicPartition(options.Topic, index), Wait).High.Value);
        Assert.Equal(ids.Count, total);
        await DrainAsync(journal, ids, []);

        async Task SignalAsync(string request, string response)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, request), "", Token);
            while (!File.Exists(Path.Combine(directory, response)))
                await Task.Delay(100, Token);
        }
    });

    public void Dispose() => timeout.Dispose();
}
