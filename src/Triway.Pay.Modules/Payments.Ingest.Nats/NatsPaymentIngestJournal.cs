using System.Security.Cryptography;
using System.Text.Json;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Ingest.Nats;

public sealed class PaymentIngestJournalUnavailableException()
    : Exception("Payment ingest journal unavailable.");

internal sealed class NatsPaymentIngestJournal(NatsJSContext context, NatsJournalOptions options)
    : IPaymentIngestJournal
{
    private volatile INatsJSConsumer? consumer;

    internal async Task ProvisionAsync(CancellationToken cancellationToken)
    {
        await context.CreateStreamAsync(Stream(options.DlqStreamName, options.DlqSubject, StreamConfigRetention.Limits),
            cancellationToken);
        await context.CreateStreamAsync(Stream(options.StreamName, options.Subject, StreamConfigRetention.Workqueue),
            cancellationToken);
        consumer = await context.CreateOrUpdateConsumerAsync(options.StreamName, new ConsumerConfig(options.ConsumerName)
        {
            FilterSubject = options.Subject,
            AckPolicy = ConsumerConfigAckPolicy.Explicit,
            AckWait = options.AckWait,
            MaxDeliver = options.MaxDeliver
        }, cancellationToken);
    }

    private StreamConfig Stream(string name, string subject, StreamConfigRetention retention) =>
        new(name, [subject])
        {
            Storage = StreamConfigStorage.File,
            Retention = retention,
            Discard = StreamConfigDiscard.New,
            MaxBytes = options.MaxBytes,
            DuplicateWindow = options.DuplicateWindow,
            NumReplicas = options.Replicas
        };

    public Task AppendAsync(PaymentIngestRecord record, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (consumer is null)
            throw new PaymentIngestJournalUnavailableException();
        return PublishAsync(options.Subject, options.StreamName, MessageId(record),
            IngestEnvelope.Encode(record), cancellationToken);
    }

    internal static string MessageId(PaymentIngestRecord record)
    {
        var request = record.Request;
        var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new object?[] { request.AmountMinor, request.Currency, request.Method, request.MerchantReference }));
        return $"{record.PaymentId:D}-{Convert.ToHexString(digest, 0, 12)}";
    }

    private async Task PublishAsync(string subject, string stream, string id, byte[] data,
        CancellationToken cancellationToken)
    {
        PubAckResponse ack;
        try
        {
            ack = await context.PublishAsync(subject, data,
                opts: new NatsJSPubOpts { MsgId = id, ExpectedStream = stream }, cancellationToken: cancellationToken);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new PaymentIngestJournalUnavailableException();
        }
        ValidateAck(ack, stream);
    }

    internal static void ValidateAck(PubAckResponse ack, string stream)
    {
        if (ack.Error is not null || ack.Stream != stream || ack.Seq == 0)
            throw new PaymentIngestJournalUnavailableException();
    }

    internal static NatsJSFetchOpts FetchOptions(int maxCount, TimeSpan maxWait) =>
        new()
        {
            MaxMsgs = maxCount,
            Expires = maxWait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : maxWait,
            IdleHeartbeat = maxWait > TimeSpan.FromMinutes(1) ? TimeSpan.FromSeconds(30) : null
        };

    public async Task<IReadOnlyList<IPaymentIngestEntry>> FetchAsync(int maxCount, TimeSpan maxWait,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxWait, TimeSpan.Zero);
        var pull = consumer ?? throw new PaymentIngestJournalUnavailableException();
        var entries = new List<IPaymentIngestEntry>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (maxWait > TimeSpan.Zero)
            deadline.CancelAfter(maxWait);
        var opts = FetchOptions(maxCount, maxWait);
        var messages = maxWait == TimeSpan.Zero
            ? pull.FetchNoWaitAsync<byte[]>(opts, cancellationToken: deadline.Token)
            : pull.FetchAsync<byte[]>(opts, cancellationToken: deadline.Token);
        try
        {
            await foreach (var message in messages)
            {
                message.EnsureSuccess();
                var metadata = message.Metadata ?? throw new InvalidDataException("Missing delivery metadata.");
                entries.Add(new Entry(this, message, metadata));
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return entries;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return entries;
    }

    private Task PublishRejectionAsync(byte[] data, ulong sequence, string reasonCode, CancellationToken token) =>
        PublishAsync(options.DlqSubject, options.DlqStreamName, $"{options.StreamName}-{sequence}",
            IngestEnvelope.Rejection(data, reasonCode), token);

    private sealed class Entry(NatsPaymentIngestJournal journal, INatsJSMsg<byte[]> message, NatsJSMsgMetadata metadata)
        : IPaymentIngestEntry
    {
        public PaymentIngestRecord Record { get; } = IngestEnvelope.Decode(message.Data!);
        public int DeliveryAttempt => checked((int)metadata.NumDelivered);

        public Task AckAsync(CancellationToken cancellationToken) =>
            message.AckAsync(new AckOpts { DoubleAck = true }, cancellationToken).AsTask();

        public Task RetryLaterAsync(TimeSpan delay, CancellationToken cancellationToken) =>
            message.NakAsync(new AckOpts { NakDelay = delay }, cancellationToken).AsTask();

        public async Task RejectAsync(string reasonCode, CancellationToken cancellationToken)
        {
            await journal.PublishRejectionAsync(message.Data!, metadata.Sequence.Stream, reasonCode, cancellationToken);
            await AckAsync(cancellationToken);
        }
    }
}
