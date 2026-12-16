namespace Triway.Pay.Modules.Webhooks.Application;

public sealed class WebhookRetryPolicy
{
    private static readonly int[] ScheduleSeconds = [30, 120, 600, 1800, 7200, 21600, 43200, 86400];
    private readonly Func<double> _jitter;
    public int MaxAttempts { get; }

    public WebhookRetryPolicy(Func<double> jitter, int maxAttempts = 9)
    {
        ArgumentNullException.ThrowIfNull(jitter);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);
        _jitter = jitter;
        MaxAttempts = maxAttempts;
    }

    // Attempt 1 is the initial POST. Equal jitter keeps the delay in [50%, 100%] of the capped interval.
    public TimeSpan? NextDelay(WebhookSendResult result, int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempt);
        if (result != WebhookSendResult.RetryableFailure || attempt >= MaxAttempts)
            return null;

        var sample = _jitter();
        if (sample is not (>= 0 and <= 1))
            throw new InvalidOperationException("Jitter must be between zero and one.");

        var seconds = ScheduleSeconds[Math.Min(attempt, ScheduleSeconds.Length) - 1];
        return TimeSpan.FromSeconds(seconds * (1 + sample) / 2);
    }
}
