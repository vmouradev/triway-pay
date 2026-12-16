namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class OutboxRetryPolicyTests
{
    [Theory]
    [InlineData(1, 0, 15)]
    [InlineData(1, 1, 30)]
    [InlineData(2, 0.5, 45)]
    [InlineData(7, 1, 1920)]
    [InlineData(8, 0, 1800)]
    [InlineData(19, 1, 3600)]
    public void EqualJitterAppliesAfterCapping(int attempt, double sample, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), new OutboxRetryPolicy(() => sample).NextDelay(attempt));

    [Fact]
    public void StopsAtLimitAndLargeAttemptsCannotOverflow()
    {
        Assert.Null(new OutboxRetryPolicy().NextDelay(20));
        var policy = new OutboxRetryPolicy(() => 1, int.MaxValue);
        Assert.Equal(TimeSpan.FromHours(1), policy.NextDelay(int.MaxValue - 1));
        Assert.Null(policy.NextDelay(int.MaxValue));
    }

    [Fact]
    public void RejectsInvalidLimitsAttemptsAndSamples()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OutboxRetryPolicy(maxAttempts: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OutboxRetryPolicy().NextDelay(0));
        Assert.Throws<InvalidOperationException>(() => new OutboxRetryPolicy(() => double.NaN).NextDelay(1));
    }
}
