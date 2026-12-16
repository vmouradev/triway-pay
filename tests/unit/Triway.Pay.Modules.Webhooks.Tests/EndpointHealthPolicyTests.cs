using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Webhooks.Tests;

public sealed class EndpointHealthPolicyTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    [Fact]
    public void NoticeIdIsStableAndIdentifiesOneEndpointAndUtcInstant()
    {
        var endpoint = Guid.NewGuid();
        var id = WebhookEndpointDisabled.EventId(endpoint, Start);
        Assert.Equal(id, WebhookEndpointDisabled.EventId(endpoint, Start));
        Assert.Equal(id, WebhookEndpointDisabled.EventId(endpoint, Start.ToOffset(TimeSpan.FromHours(1))));
        Assert.NotEqual(id, WebhookEndpointDisabled.EventId(Guid.NewGuid(), Start));
        Assert.NotEqual(id, WebhookEndpointDisabled.EventId(endpoint, Start.AddTicks(1)));
        Assert.Equal(8, id.Version);
        Assert.Contains(id.ToString("D")[19], "89ab");
    }

    [Theory]
    [InlineData(9, 144, false)]
    [InlineData(10, 119, false)]
    [InlineData(10, 120, true)]
    [InlineData(11, 121, true)]
    public void RequiresBothThresholds(int failures, int hours, bool expected)
    {
        var streak = new FailureStreak();
        for (var i = 1; i < failures; i++)
            streak = streak.Observe(WebhookDeliveryState.Failed, Start);
        var now = Start.AddHours(hours);
        streak = streak.Observe(WebhookDeliveryState.Exhausted, now);
        Assert.Equal(expected, EndpointHealthPolicy.ShouldDisable(streak, now));
    }

    [Fact]
    public void PendingDoesNotCountAndDeliveredResetsBothFields()
    {
        var streak = new FailureStreak(9, Start);
        var now = Start.AddDays(6);
        Assert.Equal(streak, streak.Observe(WebhookDeliveryState.Pending, now));
        var reset = streak.Observe(WebhookDeliveryState.Delivered, now);
        Assert.Equal(new FailureStreak(), reset);
        Assert.Equal(new FailureStreak(1, now), reset.Observe(WebhookDeliveryState.Failed, now));
    }

    [Fact]
    public void OnlyTheExactV1NoticeIsPublic()
    {
        var id = Guid.NewGuid();
        var json = System.Text.Json.JsonSerializer.Serialize(new { endpointId = id, disabledAt = Start, reason = "ConsecutiveFailures" });
        var catalog = new IntegrationEventCatalog([new WebhookEndpointDisabled()]);
        IntegrationEvent Notice(string body, int version = 1) =>
            new(Guid.NewGuid(), "WebhookEndpointDisabled", version, Guid.NewGuid(), id, 1, Start, null, null, body, catalog);
        Assert.Equal(json, Notice(json).Payload);
        Assert.Equal(json, Notice(json.PadRight(256)).Payload);
        Assert.Throws<ArgumentException>(() => Notice(json.PadRight(257)));
        Assert.Throws<ArgumentException>(() => new IntegrationEvent(Guid.NewGuid(), "PaymentCreated", 1,
            Guid.NewGuid(), id, 1, Start, null, null, json, catalog));
        Assert.Throws<ArgumentException>(() => new IntegrationEvent(Guid.NewGuid(), "PaymentCreated", 1,
            Guid.NewGuid(), id, 1, Start, null, null, "{}".PadRight(65), catalog));
        Assert.Throws<ArgumentException>(() => Notice(json, 2));
        Assert.Throws<ArgumentException>(() => Notice("{}"));
        Assert.Throws<ArgumentException>(() => Notice(json.Replace(id.ToString(), Guid.NewGuid().ToString())));
        Assert.Throws<ArgumentException>(() => Notice(json.Replace("ConsecutiveFailures", "unknown")));
        Assert.Throws<ArgumentException>(() => Notice(json.Replace("1970", "1971")));
        Assert.Throws<ArgumentException>(() => Notice(json.Insert(1, "\"url\":\"hidden\",")));
    }
}
