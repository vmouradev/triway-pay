namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class OutboxRetryPolicy
{
    private readonly Func<double> jitter;
    private readonly int maxAttempts;

    public OutboxRetryPolicy(Func<double>? jitter = null, int maxAttempts = 20)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);
        this.jitter = jitter ?? Random.Shared.NextDouble;
        this.maxAttempts = maxAttempts;
    }

    public TimeSpan? NextDelay(int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempt);
        if (attempt >= maxAttempts)
            return null;

        var sample = jitter();
        if (sample is not (>= 0 and <= 1))
            throw new InvalidOperationException("Jitter must be between zero and one.");

        // The eighth failure already reaches the cap. Bound the shift before doubling.
        var seconds = Math.Min(3600, 30 << Math.Min(attempt - 1, 7));
        return TimeSpan.FromSeconds(seconds * (1 + sample) / 2);
    }
}
