using System.Diagnostics;
using Confluent.Kafka;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Ingest.Kafka;

internal sealed class KafkaIngestConsumer(KafkaJournalOptions options) : IDisposable
{
    private const int Window = 2048;
    private readonly Lock gate = new();
    private readonly Dictionary<TopicPartition, Queue<Pending>> partitions = new();
    private readonly List<Pending> poisoned = [];
    private IConsumer<string, byte[]>? client;

    internal sealed record Delivery(PaymentIngestRecord? Record, int Attempt, TopicPartitionOffset Position);

    private sealed class Pending(Delivery delivery, DateTimeOffset due, Message<string, byte[]>? poison = null)
    {
        public Message<string, byte[]>? Poison { get; } = poison;
        public Delivery Current { get; private set; } = delivery;
        public bool IsComplete { get; set; }
        public DateTimeOffset Due { get; private set; } = due;
        private bool IsLeased { get; set; }

        public Delivery Lease(DateTimeOffset now)
        {
            if (IsLeased)
                Current = Current with { Attempt = checked(Current.Attempt + 1) };
            Due = now.AddSeconds(30);
            IsLeased = true;
            return Current;
        }
    }

    private IConsumer<string, byte[]> Subscribe()
    {
        var consumer = new ConsumerBuilder<string, byte[]>(options.Consumer())
            .SetPartitionsRevokedHandler((_, revoked) =>
            {
                foreach (var partition in revoked)
                    partitions.Remove(partition.TopicPartition);
            })
            .Build();
        consumer.Subscribe([options.Topic, options.RetryTopic]);
        return consumer;
    }

    public async Task<IReadOnlyList<IPaymentIngestEntry>> FetchAsync(int maxCount, TimeSpan maxWait,
        Func<Delivery, IPaymentIngestEntry> entry, CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        var entries = new List<IPaymentIngestEntry>();
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                client ??= Subscribe();
                var now = DateTimeOffset.UtcNow;
                foreach (var queue in partitions.Values)
                {
                    foreach (var item in queue)
                    {
                        if (!item.IsComplete && item.Poison is null && item.Due <= now)
                            entries.Add(entry(item.Lease(now)));
                        if (entries.Count == maxCount)
                            return entries;
                    }
                }

                for (var read = 0; read < Window && entries.Count < maxCount; read++)
                {
                    var result = client.Consume(TimeSpan.Zero);
                    if (result is null)
                        break;
                    try
                    {
                        var pending = Track(result);
                        if (pending.Poison is not null)
                            poisoned.Add(pending);
                        else if (pending.Due <= now)
                            entries.Add(entry(pending.Lease(now)));
                    }
                    catch
                    {
                        Reset();
                        throw;
                    }
                }
            }
            var remaining = maxWait - timer.Elapsed;
            if (entries.Count != 0 || remaining <= TimeSpan.Zero)
                break;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(20, remaining.TotalMilliseconds)), cancellationToken);
        } while (timer.Elapsed < maxWait);
        return entries;
    }

    private Pending Track(ConsumeResult<string, byte[]> result)
    {
        var message = result.Message;
        Pending pending;
        try
        {
            var record = IngestEnvelope.Decode(message.Value);
            if (message.Key != record.PaymentId.ToString("D"))
                throw new InvalidDataException("Invalid payment ingest key.");
            var delivery = new Delivery(record, IngestEnvelope.Attempt(message.Headers), result.TopicPartitionOffset);
            pending = new Pending(delivery, IngestEnvelope.Due(message.Headers));
        }
        catch (Exception failure) when (failure is System.Text.Json.JsonException or InvalidDataException
            or FormatException or ArgumentException or OverflowException)
        {
            pending = new Pending(new Delivery(null, 1, result.TopicPartitionOffset), DateTimeOffset.MinValue, message);
        }

        if (!partitions.TryGetValue(result.TopicPartition, out var queue))
            partitions.Add(result.TopicPartition, queue = new());
        queue.Enqueue(pending);
        if (queue.Count == Window)
            client!.Pause([result.TopicPartition]);
        return pending;
    }

    internal IReadOnlyList<(Delivery Delivery, Message<string, byte[]> Message)> PendingPoison()
    {
        lock (gate)
            return poisoned.Where(p => !p.IsComplete).Select(p => (p.Current, p.Poison!)).ToArray();
    }

    internal void EnsureCurrent(Delivery delivery)
    {
        lock (gate)
        {
            if (!partitions.TryGetValue(delivery.Position.TopicPartition, out var queue) ||
                !queue.Any(p => !p.IsComplete && ReferenceEquals(p.Current, delivery)))
                throw new InvalidOperationException("Stale payment ingest delivery.");
        }
    }

    public void Commit(Delivery delivery)
    {
        lock (gate)
        {
            var partition = delivery.Position.TopicPartition;
            if (!partitions.TryGetValue(partition, out var queue) ||
                queue.FirstOrDefault(p => ReferenceEquals(p.Current, delivery)) is not { IsComplete: false } item)
                throw new InvalidOperationException("Stale payment ingest delivery.");
            item.IsComplete = true;
            poisoned.RemoveAll(p => p.IsComplete);
            if (!queue.Peek().IsComplete)
                return;
            var last = queue.TakeWhile(p => p.IsComplete).Last().Current.Position.Offset;
            try
            {
                client!.StoreOffset(new TopicPartitionOffset(partition, last + 1));
                if (queue.Count >= Window)
                    client.Resume([partition]);
                while (queue.TryPeek(out var head) && head.IsComplete)
                    queue.Dequeue();
            }
            catch
            {
                Reset();
                throw;
            }
        }
    }

    private void Reset()
    {
        var consumer = client;
        client = null;
        partitions.Clear();
        poisoned.Clear();
        using (consumer)
            consumer?.Close();
    }

    public void Dispose()
    {
        lock (gate)
            Reset();
    }
}
