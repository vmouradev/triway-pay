namespace Triway.Pay.Modules.Risk;

public sealed class RiskEngine(RiskPolicy policy, IRiskWindowStore store, TimeProvider clock)
{
    public RiskAssessment Evaluate(SecurityEvent current)
    {
        var evaluatedAt = clock.GetUtcNow();
        if (current.OccurredAt > evaluatedAt)
            throw new ArgumentException("Future event.", nameof(current));
        var counts = store.Record(current, policy.Window);
        return new(current.Identity, policy, evaluatedAt,
        [
            RiskRules.Velocity(counts.Payments, policy),
            RiskRules.AuthBurst(counts.Failures, policy),
            RiskRules.Amount(current, policy),
            RiskRules.RefundRate(counts.Refunds, counts.Payments, policy),
            RiskRules.Quota(counts.FixedCount, policy)
        ]);
    }
}
