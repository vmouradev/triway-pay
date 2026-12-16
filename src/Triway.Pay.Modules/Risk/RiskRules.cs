namespace Triway.Pay.Modules.Risk;

public enum RiskRule { Velocity, Authentication, Amount, RefundRate, Quota }
public enum Severity { Medium, High, Critical }

public sealed record RiskSignal(RiskRule Rule, Severity Severity, int Contribution, string Explanation, string Code);

public static class RiskRules
{
    public static RiskSignal? Velocity(int payments, RiskPolicy policy) =>
        payments >= policy.VelocityAt
            ? new(RiskRule.Velocity, Severity.High, 40, "Rajada de tentativas de pagamento.", "payment.velocity")
            : null;

    public static RiskSignal? AuthBurst(int failures, RiskPolicy policy) =>
        failures >= policy.AuthAt
            ? new(RiskRule.Authentication, Severity.High, 50, "Rajada de falhas de autenticação na janela.", "auth.burst")
            : null;

    public static RiskSignal? Amount(SecurityEvent current, RiskPolicy policy) =>
        current.Currency != null && policy.Limits.TryGetValue(current.Currency, out var limit) && current.AmountMinor > limit
            ? new(RiskRule.Amount, Severity.Medium, 30, "Valor acima do limite da moeda.", "amount.high")
            : null;

    public static RiskSignal? RefundRate(int refunds, int payments, RiskPolicy policy) =>
        refunds >= policy.MinimumRefunds && 100L * refunds >= policy.RefundPercent * ((long)refunds + payments)
            ? new(RiskRule.RefundRate, Severity.High, 45, "Fração elevada de pedidos de estorno.", "refund.rate")
            : null;

    public static RiskSignal? Quota(long count, RiskPolicy policy) =>
        count > policy.Quota
            ? new(RiskRule.Quota, Severity.Critical, 100, "Quota de eventos do sujeito excedida.", "quota.exceeded")
            : null;
}
