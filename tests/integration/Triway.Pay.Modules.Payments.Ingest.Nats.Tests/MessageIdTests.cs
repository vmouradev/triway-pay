using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Ingest.Nats.Tests;

public sealed class MessageIdTests
{
    [Fact]
    public void IdenticalReplayKeepsTheSameIdRegardlessOfAcceptanceTime()
    {
        var record = JournalTests.Record();

        Assert.Equal(NatsPaymentIngestJournal.MessageId(record),
            NatsPaymentIngestJournal.MessageId(record with { AcceptedAtUtc = record.AcceptedAtUtc.AddHours(1) }));
    }

    [Theory]
    [InlineData(1L, "BRL", "pix", null)]
    [InlineData(0L, "USD", "pix", null)]
    [InlineData(0L, "BRL", "card", null)]
    [InlineData(0L, "BRL", "pix", "ref")]
    public void AnyDifferenceInTheBodyChangesTheId(long extraAmount, string currency, string method, string? reference)
    {
        var record = JournalTests.Record();
        var changed = record with
        {
            Request = new CreatePaymentRequest(record.Request.AmountMinor + extraAmount, currency, method, reference)
        };

        Assert.NotEqual(NatsPaymentIngestJournal.MessageId(record), NatsPaymentIngestJournal.MessageId(changed));
    }
}
