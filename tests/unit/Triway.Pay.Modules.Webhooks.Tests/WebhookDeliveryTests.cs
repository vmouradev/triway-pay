using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Webhooks.Tests;

public sealed class WebhookDeliveryTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private static WebhookDelivery Create(byte[] body) =>
        new(Guid.NewGuid(), "evt_1", "https://example.org", body, Now);

    [Theory]
    [InlineData(WebhookSendResult.Delivered, WebhookDeliveryState.Delivered)]
    [InlineData(WebhookSendResult.PermanentFailure, WebhookDeliveryState.Failed)]
    [InlineData(WebhookSendResult.Blocked, WebhookDeliveryState.Failed)]
    [InlineData(WebhookSendResult.RetryableFailure, WebhookDeliveryState.Exhausted)]
    public void TerminalResultsCannotBeReopened(WebhookSendResult result, WebhookDeliveryState state)
    {
        var item = Create([1]);
        Assert.Equal(WebhookDeliveryState.Pending, item.State);
        Assert.Equal(Now, item.NextAttemptAtUtc);
        Assert.Null(item.LastResult);
        item.Record(result, Now, new WebhookRetryPolicy(() => 1, 1));
        Assert.Equal(state, item.State);
        Assert.Equal(result, item.LastResult);
        Assert.Equal(1, item.Attempts);
        Assert.Null(item.NextAttemptAtUtc);
        Assert.Throws<InvalidOperationException>(() => item.Defer(Now, TimeSpan.FromMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => item.Record(result, Now, new(() => 1)));
    }

    [Fact]
    public void DeferralPreservesAttemptsAndRejectsEarlySend()
    {
        var item = Create([1]);
        var policy = new WebhookRetryPolicy(() => 1);
        item.Record(WebhookSendResult.RetryableFailure, Now, policy);
        Assert.Equal(Now.AddSeconds(30), item.NextAttemptAtUtc);
        Assert.Throws<InvalidOperationException>(() => item.Record(WebhookSendResult.Delivered, Now, policy));
        item.Defer(Now.AddSeconds(30), TimeSpan.FromSeconds(5));
        Assert.Equal(Now.AddSeconds(35), item.NextAttemptAtUtc);
        Assert.Equal(Now.AddSeconds(30), item.UpdatedAtUtc);
        Assert.Equal(1, item.Attempts);
        Assert.Equal(WebhookSendResult.RetryableFailure, item.LastResult);
    }

    [Fact]
    public void FreezesBytesAndEnforcesSizeAndIdentifier()
    {
        var bytes = new byte[262144];
        var item = Create(bytes);
        bytes[0] = 1;
        Assert.Equal(0, item.Body.Span[0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(new byte[262145]));
        Assert.Throws<ArgumentException>(() => new WebhookDelivery(Guid.NewGuid(), "bad.id", "url", bytes, Now));
    }

    [Fact]
    public void RejectsUrlsLongerThanTheIndexableLimit()
    {
        var tooLong = "https://example.org/" + new string('a', 2048);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WebhookDelivery(Guid.NewGuid(), "evt", tooLong, [1], DateTimeOffset.UnixEpoch));
        _ = new WebhookDelivery(Guid.NewGuid(), "evt", "https://example.org/" + new string('a', 2028), [1],
            DateTimeOffset.UnixEpoch);
    }
}
