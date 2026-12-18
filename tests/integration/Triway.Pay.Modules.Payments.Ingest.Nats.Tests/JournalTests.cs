using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NATS.Client.JetStream.Models;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Ingest.Nats.Tests;

public sealed class JournalTests
{
    internal static PaymentIngestRecord Record(string? reference = "ação 日本語") =>
        new(Guid.NewGuid(), new(Guid.NewGuid()), "payments.create", Guid.NewGuid().ToString("N"),
            new(12345, "BRL", "pix", reference), DateTimeOffset.UtcNow);

    [Fact]
    public async Task RegistrationIsSingletonAndUnprovisionedAppendFailsClosed()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationManager { ["PaymentIngest:Journal:Nats:Url"] = "nats://localhost:4222" };
        services.AddNatsPaymentIngestJournal(config);
        await using var provider = services.BuildServiceProvider();
        var journal = provider.GetRequiredService<IPaymentIngestJournal>();
        Assert.Same(journal, provider.GetRequiredService<IPaymentIngestJournal>());
        Assert.Single(provider.GetServices<IHostedService>());
        await Assert.ThrowsAsync<PaymentIngestJournalUnavailableException>(() => journal.AppendAsync(Record(), default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => journal.AppendAsync(Record(), new(true)));
    }

    [Fact]
    public void ShortPullUsesClientMinimumAndPreservesBatchSize()
    {
        var options = NatsPaymentIngestJournal.FetchOptions(7, TimeSpan.FromMilliseconds(300));
        Assert.Equal(7, options.MaxMsgs);
        Assert.Equal(TimeSpan.FromSeconds(1), options.Expires);
        Assert.Equal(TimeSpan.FromSeconds(30),
            NatsPaymentIngestJournal.FetchOptions(7, TimeSpan.FromMinutes(2)).IdleHeartbeat);
    }

    [Fact]
    public void DuplicatePubAckConfirmsPayment()
    {
        var ack = new PubAckResponse { Stream = "payments", Seq = 1, Duplicate = true };
        NatsPaymentIngestJournal.ValidateAck(ack, "payments");
    }

    [Fact]
    public void FailedOrUnexpectedPubAckMeansUnavailable()
    {
        var ack = new PubAckResponse { Stream = "payments", Seq = 1 };
        Assert.Throws<PaymentIngestJournalUnavailableException>(() =>
            NatsPaymentIngestJournal.ValidateAck(ack, "another"));
        ack.Error = new ApiError { Code = 503 };
        Assert.Throws<PaymentIngestJournalUnavailableException>(() =>
            NatsPaymentIngestJournal.ValidateAck(ack, "payments"));
    }

    [Fact]
    public void VersionOneRoundTripsAllFields()
    {
        foreach (var reference in new[] { "ação 日本語 🚀", null, new string('x', 8192) })
        {
            var record = Record(reference);
            var bytes = IngestEnvelope.Encode(record);
            using var json = JsonDocument.Parse(bytes);
            Assert.Equal(1, json.RootElement.GetProperty("v").GetInt32());
            Assert.Equal(record, IngestEnvelope.Decode(bytes));
        }
    }

    [Fact]
    public void UnknownVersionIsRejected()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { v = 2, record = Record() });
        Assert.Throws<JsonException>(() => IngestEnvelope.Decode(bytes));
    }

    [Theory]
    [InlineData("Url", null)]
    [InlineData("Url", "http://localhost")]
    [InlineData("Url", "nats://localhost:0")]
    [InlineData("StreamName", "a.b")]
    [InlineData("ConsumerName", " ")]
    [InlineData("Subject", "a.*")]
    [InlineData("Subject", "a..b")]
    [InlineData("DlqSubject", ">")]
    [InlineData("DlqSubject", "test.payments")]
    [InlineData("MaxBytes", "-1")]
    [InlineData("DuplicateWindowSeconds", "0")]
    [InlineData("Replicas", "6")]
    [InlineData("AckWaitSeconds", "bad")]
    [InlineData("MaxDeliver", "0")]
    public void InvalidConfigurationFailsWithoutPrintingValues(string key, string? value)
    {
        const string prefix = "PaymentIngest:Journal:Nats:";
        var config = new ConfigurationManager { [prefix + "Url"] = "nats://localhost:4222",
            [prefix + "Subject"] = "test.payments" };
        config[prefix + key] = value;
        var error = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddNatsPaymentIngestJournal(config));
        Assert.Contains(prefix + key, error.Message);
        Assert.DoesNotContain("://", error.ToString());
    }
}
