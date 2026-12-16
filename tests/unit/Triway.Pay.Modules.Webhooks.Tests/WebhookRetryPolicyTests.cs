using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.Modules.Webhooks.Tests;

public sealed class WebhookRetryPolicyTests
{
    [Theory]
    [InlineData(WebhookSendResult.Delivered)]
    [InlineData(WebhookSendResult.Blocked)]
    [InlineData(WebhookSendResult.PermanentFailure)]
    public void TerminalResultsNeverRetry(WebhookSendResult result) =>
        Assert.Null(new WebhookRetryPolicy(() => throw new InvalidOperationException()).NextDelay(result, 1));

    [Fact]
    public void CountsInitialSendAndAppliesEqualJitterToTheLongSchedule()
    {
        var policy = new WebhookRetryPolicy(() => 1);
        Assert.Equal(9, policy.MaxAttempts);
        var minimum = new WebhookRetryPolicy(() => 0);
        int[] seconds = [30, 120, 600, 1800, 7200, 21600, 43200, 86400];
        for (var attempt = 1; attempt <= seconds.Length; attempt++)
        {
            var delay = TimeSpan.FromSeconds(seconds[attempt - 1]);
            Assert.Equal(delay, policy.NextDelay(WebhookSendResult.RetryableFailure, attempt));
            Assert.Equal(delay / 2, minimum.NextDelay(WebhookSendResult.RetryableFailure, attempt));
        }
        Assert.Null(policy.NextDelay(WebhookSendResult.RetryableFailure, 9));
        Assert.Null(policy.NextDelay(WebhookSendResult.RetryableFailure, int.MaxValue));
    }

    [Fact]
    public void CustomLimitRepeatsLastIntervalWithoutOverflow()
    {
        var policy = new WebhookRetryPolicy(() => 0.5, int.MaxValue);
        Assert.Equal(TimeSpan.FromHours(18), policy.NextDelay(WebhookSendResult.RetryableFailure, int.MaxValue - 1));
        Assert.Null(policy.NextDelay(WebhookSendResult.RetryableFailure, int.MaxValue));
    }

    [Fact]
    public void RejectsInvalidAttemptNumbers()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WebhookRetryPolicy(() => 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WebhookRetryPolicy(() => 0).NextDelay(WebhookSendResult.RetryableFailure, 0));
    }
}
