using System.Text.Json;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Tests;

public sealed class IntegrationEventTests
{
    private static readonly DateTimeOffset UtcNow = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"nested\":{}}")]
    [InlineData("{\"value\":\"synthetic\"}")]
    public void RejectsMalformedOrUnapprovedPayload(string payload) =>
        Assert.Throws<ArgumentException>(() => NewEvent(payload));

    [Fact]
    public void RejectsInvalidEnvelope()
    {
        var id = Guid.NewGuid();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new IntegrationEvent(Guid.Empty, "PaymentCreated", 1, id, id, 0, UtcNow, null, null, "{}"));
        Assert.Throws<ArgumentException>(() =>
            new IntegrationEvent(id, " ", 1, id, id, 0, UtcNow, null, null, "{}"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new IntegrationEvent(id, "PaymentCreated", 0, id, id, 0, UtcNow, null, null, "{}"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new IntegrationEvent(id, "PaymentCreated", 1, Guid.Empty, id, 0, UtcNow, null, null, "{}"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new IntegrationEvent(id, "PaymentCreated", 1, id, Guid.Empty, 0, UtcNow, null, null, "{}"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new IntegrationEvent(id, "PaymentCreated", 1, id, id, -1, UtcNow, null, null, "{}"));
        Assert.Throws<ArgumentException>(() =>
            new IntegrationEvent(id, "PaymentCreated", 1, id, id, 0,
                UtcNow.ToOffset(TimeSpan.FromHours(1)), null, null, "{}"));
        Assert.Throws<ArgumentException>(() =>
            new IntegrationEvent(id, "PaymentCreated", 1, id, id, 0, UtcNow, "bad\ntrace", null, "{}"));
    }

    [Fact]
    public void ValidEnvelopeRoundTripsAndInvalidJsonEnvelopeIsRejected()
    {
        var original = NewEvent("{ }");
        var json = JsonSerializer.Serialize(original);
        Assert.Equal(original, JsonSerializer.Deserialize<IntegrationEvent>(json));
        Assert.Throws<ArgumentOutOfRangeException>(() => JsonSerializer.Deserialize<IntegrationEvent>("{}"));
    }

    private static IntegrationEvent NewEvent(string payload) =>
        new(Guid.NewGuid(), "PaymentCreated", 1, Guid.NewGuid(), Guid.NewGuid(), 0,
            UtcNow, "trace-1", "cause-1", payload);
}
