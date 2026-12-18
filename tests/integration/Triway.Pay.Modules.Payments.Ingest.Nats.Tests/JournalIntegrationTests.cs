using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Ingest.Nats.Tests;

public sealed class JournalIntegrationTests
{
    private sealed class NatsFactAttribute : FactAttribute
    {
        public NatsFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRIWAY_TEST_NATS_URL")))
                Skip = "TRIWAY_TEST_NATS_URL ausente";
        }
    }

    private readonly string stream = "INGEST_" + Guid.NewGuid().ToString("N");
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(300);

    [NatsFact]
    public Task AppendFetchAck() => RunAsync(async (journal, _, token) =>
    {
        var record = JournalTests.Record();
        await journal.AppendAsync(record, token);
        var entry = Assert.Single(await journal.FetchAsync(1, Wait, token));
        Assert.Equal(record, entry.Record);
        Assert.Equal(1, entry.DeliveryAttempt);
        await entry.AckAsync(token);
        Assert.Empty(await journal.FetchAsync(1, ShortWait, token));
    });

    [NatsFact]
    public Task DuplicatePaymentIdIsSuccessfulAndStoredOnce() => RunAsync(async (journal, js, token) =>
    {
        var record = JournalTests.Record();
        await journal.AppendAsync(record, token);
        await journal.AppendAsync(record with { AcceptedAtUtc = record.AcceptedAtUtc.AddMinutes(1) }, token);
        var info = await js.GetStreamAsync(stream, cancellationToken: token);
        Assert.Equal(1L, info.Info.State.Messages);
        var entry = Assert.Single(await journal.FetchAsync(1, Wait, token));
        Assert.Equal(record, entry.Record);
        await entry.AckAsync(token);
    });

    [NatsFact]
    public Task DifferentBodyForTheSameKeyIsStoredSoTheDrainerCanReportTheConflict() => RunAsync(async (journal, js, token) =>
    {
        var record = JournalTests.Record();
        await journal.AppendAsync(record, token);
        await journal.AppendAsync(record with { Request = record.Request with { AmountMinor = record.Request.AmountMinor + 1 } }, token);
        var info = await js.GetStreamAsync(stream, cancellationToken: token);
        Assert.Equal(2L, info.Info.State.Messages);
    });

    [NatsFact]
    public Task NakDelaysRedelivery() => RunAsync(async (journal, _, token) =>
    {
        var record = JournalTests.Record();
        await journal.AppendAsync(record, token);
        var entry = Assert.Single(await journal.FetchAsync(1, Wait, token));
        await entry.RetryLaterAsync(TimeSpan.FromSeconds(1), token);
        Assert.Empty(await journal.FetchAsync(1, ShortWait, token));
        var retry = Assert.Single(await journal.FetchAsync(1, Wait, token));
        Assert.Equal(2, retry.DeliveryAttempt);
        Assert.Equal(record, retry.Record);
        await retry.AckAsync(token);
    });

    [NatsFact]
    public Task RejectPersistsReasonAndOriginalEnvelopeBeforeAck() => RunAsync(async (journal, js, token) =>
    {
        var record = JournalTests.Record();
        await journal.AppendAsync(record, token);
        var entry = Assert.Single(await journal.FetchAsync(1, Wait, token));
        await entry.RejectAsync("conflict", token);
        var dlq = await js.CreateOrUpdateConsumerAsync(stream + "_DLQ", new ConsumerConfig("inspect"), token);
        var message = await dlq.NextAsync<byte[]>(opts: new NatsJSNextOpts { Expires = Wait }, cancellationToken: token);
        using var json = JsonDocument.Parse(message!.Data!);
        Assert.Equal("conflict", json.RootElement.GetProperty("reasonCode").GetString());
        Assert.Equal(record, IngestEnvelope.Decode(JsonSerializer.SerializeToUtf8Bytes(json.RootElement.GetProperty("envelope"))));
        var main = await js.GetStreamAsync(stream, cancellationToken: token);
        Assert.Equal(0L, main.Info.State.Messages);
    });

    [NatsFact]
    public Task FullStreamRefusesNewAndPreservesOld() => RunAsync(async (journal, _, token) =>
    {
        var first = JournalTests.Record(new string('a', 1024));
        await journal.AppendAsync(first, token);
        await Assert.ThrowsAsync<PaymentIngestJournalUnavailableException>(() =>
            journal.AppendAsync(JournalTests.Record(new string('b', 1024)), token));
        var entry = Assert.Single(await journal.FetchAsync(1, Wait, token));
        Assert.Equal(first, entry.Record);
        await entry.AckAsync(token);
    }, 2500);

    private async Task RunAsync(Func<IPaymentIngestJournal, NatsJSContext, CancellationToken, Task> test,
        long maxBytes = 1048576)
    {
        const string prefix = "PaymentIngest:Journal:Nats:";
        var config = new ConfigurationManager
        {
            [prefix + "Url"] = Environment.GetEnvironmentVariable("TRIWAY_TEST_NATS_URL"),
            [prefix + "StreamName"] = stream,
            [prefix + "Subject"] = stream + ".payments",
            [prefix + "DlqSubject"] = stream + ".dead",
            [prefix + "MaxBytes"] = maxBytes.ToString()
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var provider = new ServiceCollection().AddNatsPaymentIngestJournal(config).BuildServiceProvider();
        var journal = Assert.IsType<NatsPaymentIngestJournal>(provider.GetRequiredService<IPaymentIngestJournal>());
        var js = provider.GetRequiredService<NatsJSContext>();
        try
        {
            await journal.ProvisionAsync(timeout.Token);
            await journal.ProvisionAsync(timeout.Token);
            await test(journal, js, timeout.Token);
        }
        finally
        {
            await js.DeleteStreamAsync(stream);
            await js.DeleteStreamAsync(stream + "_DLQ");
        }
    }
}
