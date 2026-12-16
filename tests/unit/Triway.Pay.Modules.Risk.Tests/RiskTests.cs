using static Triway.Pay.Modules.Risk.EventKind;

namespace Triway.Pay.Modules.Risk.Tests;

public class RiskTests
{
    internal static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    internal static readonly RiskIdentity A = new(new Guid(1,0,0,new byte[8]), new Guid(2,0,0,new byte[8]));
    internal static readonly RiskIdentity B = new(A.SubjectId, A.SubjectId);
    internal sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static RiskPolicy Policy(int review = 40, int quota = 6) =>
        new($"demo-v1-{review}", new Dictionary<string,long> { ["BRL"] = 10000, ["USD"] = 20000 },
            TimeSpan.FromMinutes(1), 3, 3, 2, 50, quota, review);

    private static SecurityEvent Event(EventKind kind = PaymentAttempt, RiskIdentity? id = null,
        int second = 0, long? amount = null, string? currency = null) =>
        new(id ?? A, kind, Start.AddSeconds(second), amount, currency);

    [Fact]
    public void PoliciesWithTheSameVersionButDifferentParametersHaveDifferentFingerprints()
    {
        var limits = new Dictionary<string, long> { ["BRL"] = 1000 };
        var a = new RiskPolicy("v1", limits, TimeSpan.FromSeconds(60), 2, 2, 2, 50, 6, 40);
        Assert.Equal(a.Fingerprint, new RiskPolicy("v1", limits, TimeSpan.FromSeconds(60), 2, 2, 2, 50, 6, 40).Fingerprint);
        Assert.NotEqual(a.Fingerprint, new RiskPolicy("v1", limits, TimeSpan.FromSeconds(60), 2, 2, 2, 50, 7, 40).Fingerprint);
        Assert.NotEqual(a.Fingerprint, new RiskPolicy("v1", new Dictionary<string, long> { ["BRL"] = 1001 },
            TimeSpan.FromSeconds(60), 2, 2, 2, 50, 6, 40).Fingerprint);
        Assert.Equal(64, a.Fingerprint.Length);
    }

    [Fact]
    public void QuotaSurvivesHistoryTruncationAndIsIsolated()
    {
        var clock = new Clock { Now = Start.AddMinutes(1) };
        var engine = new RiskEngine(Policy(), new InMemoryRiskWindowStore(3, 3), clock);
        for (int i = 0; i < 6; i++)
            Assert.NotEqual(RiskLevel.Block, engine.Evaluate(Event()).Level);
        var blocked = engine.Evaluate(Event());
        Assert.Equal(RiskLevel.Block, blocked.Level);
        Assert.Contains(blocked.Signals, s => s.Code == "quota.exceeded");
        Assert.Empty(engine.Evaluate(Event(id: B)).Signals);
        Assert.Empty(engine.Evaluate(Event(id: new(A.TenantId, A.TenantId))).Signals);
        Assert.Empty(engine.Evaluate(Event(second: 60)).Signals);
    }

    [Fact]
    public void MaxScoreOnlyReviewsAndReplayIsStable()
    {
        RiskAssessment Replay(RiskIdentity identity)
        {
            var engine = new RiskEngine(Policy(), new InMemoryRiskWindowStore(), new Clock());
            foreach (var kind in new[] { AuthFailure, AuthFailure, AuthFailure, PaymentAttempt, PaymentAttempt })
                engine.Evaluate(Event(kind, identity));
            return engine.Evaluate(Event(PaymentAttempt, identity, amount: 10001, currency: "BRL"));
        }
        var result = Replay(A);
        Assert.Equal(RiskLevel.Review, result.Level);
        Assert.Equal(100, result.Score);
        Assert.Equal(["amount.high", "auth.burst", "payment.velocity"], result.Signals.Select(s => s.Code));
        Assert.Equal(Start, result.EvaluatedAt);
        Assert.Equal(64, result.Digest.Length);
        Assert.Equal(result.Digest, Replay(A).Digest);
        Assert.NotEqual(result.Digest, Replay(B).Digest);
    }

    [Fact]
    public void RulesRespectThresholdsAndCurrency()
    {
        var p = Policy();
        Assert.Null(RiskRules.Amount(Event(amount: 10000, currency: "BRL"), p));
        Assert.Null(RiskRules.Amount(Event(amount: 10001, currency: "USD"), p));
        Assert.Null(RiskRules.Amount(Event(amount: 99999, currency: "EUR"), p));
        Assert.NotNull(RiskRules.Amount(Event(RefundRequest, amount: 10001, currency: "BRL"), p));
        Assert.Null(RiskRules.RefundRate(1, 0, p));
        Assert.Null(RiskRules.RefundRate(2, 3, p));
        Assert.NotNull(RiskRules.RefundRate(2, 2, p));
        Assert.Null(RiskRules.Velocity(2, p));
        Assert.NotNull(RiskRules.Velocity(3, p));
        Assert.Null(RiskRules.AuthBurst(2, p));
        Assert.NotNull(RiskRules.AuthBurst(3, p));
        Assert.Null(RiskRules.Quota(6, p));
        Assert.NotNull(RiskRules.Quota(7, p));
    }

    [Fact]
    public void SlidingWindowCrossesFixedBoundaryAndExcludesLeftEdge()
    {
        var clock = new Clock { Now = Start.AddMinutes(2) };
        var engine = new RiskEngine(Policy(), new InMemoryRiskWindowStore(), clock);
        engine.Evaluate(Event(second: 59));
        engine.Evaluate(Event(second: 59));
        Assert.Equal(RiskLevel.Review, engine.Evaluate(Event(second: 60)).Level);
        Assert.Empty(engine.Evaluate(Event(second: 119)).Signals);
        Assert.Throws<ArgumentException>(() => engine.Evaluate(Event(second: 118)));
        Assert.Throws<ArgumentException>(() => engine.Evaluate(Event(second: 121)));
    }

    [Fact]
    public void BoundedStoreRefusesToEvictActiveSubjects()
    {
        var engine = new RiskEngine(Policy(), new InMemoryRiskWindowStore(1, 3),
            new Clock { Now = Start.AddMinutes(1) });
        engine.Evaluate(Event());
        Assert.Throws<InvalidOperationException>(() => engine.Evaluate(Event(id: B)));
        Assert.Empty(engine.Evaluate(Event(id: B, second: 60)).Signals);
    }

    [Fact]
    public void LateEventsCannotReopenAnEvictedQuota()
    {
        var engine = new RiskEngine(Policy(quota: 1), new InMemoryRiskWindowStore(2, 3),
            new Clock { Now = Start.AddMinutes(2) });
        engine.Evaluate(Event(second: 60));
        engine.Evaluate(Event(id: B));
        engine.Evaluate(Event(id: new(A.TenantId, A.TenantId), second: 120));
        Assert.Equal(RiskLevel.Block, engine.Evaluate(Event(second: 61)).Level);
        Assert.Throws<ArgumentException>(() => engine.Evaluate(Event(id: B, second: 1)));
    }

    [Fact]
    public void ConcurrentQuotaIsAtomic()
    {
        var engine = new RiskEngine(Policy(), new InMemoryRiskWindowStore(), new Clock());
        var levels = Enumerable.Range(0, 32).AsParallel().Select(i => engine.Evaluate(Event()).Level).ToArray();
        Assert.Equal(26, levels.Count(level => level == RiskLevel.Block));
    }

    [Fact]
    public void TruncationDropsOldestEventAndPolicyCopiesLimits()
    {
        var limits = new Dictionary<string, long> { ["BRL"] = 100 };
        var policy = new RiskPolicy("v1", limits, TimeSpan.FromSeconds(60), 2, 2, 2, 50, 6, 40);
        limits.Clear();
        Assert.NotNull(RiskRules.Amount(Event(amount: 101, currency: "BRL"), policy));
        var engine = new RiskEngine(policy, new InMemoryRiskWindowStore(1, 2), new Clock());
        engine.Evaluate(Event());
        engine.Evaluate(Event(AuthFailure));
        Assert.Empty(engine.Evaluate(Event()).Signals);
        Assert.Equal("payment.velocity", Assert.Single(engine.Evaluate(Event()).Signals).Code);
    }

    [Fact]
    public void RejectsInvalidConfigurationAndEvents()
    {
        Assert.ThrowsAny<ArgumentException>(() => Policy(0));
        Assert.ThrowsAny<ArgumentException>(() => Policy(101));
        Assert.ThrowsAny<ArgumentException>(() => Policy(quota: 0));
        Assert.ThrowsAny<ArgumentException>(() => new RiskPolicy("v1", new Dictionary<string,long> { ["USD"] = 1 },
            TimeSpan.FromDays(2), 1, 1, 1, 1, 1, 1));
        Assert.ThrowsAny<ArgumentException>(() => new RiskIdentity(Guid.Empty, A.SubjectId));
        Assert.ThrowsAny<ArgumentException>(() => Event(amount: 1));
        Assert.ThrowsAny<ArgumentException>(() => Event(amount: -1, currency: "BRL"));
        Assert.ThrowsAny<ArgumentException>(() => Event(amount: 1, currency: "brl"));
        Assert.ThrowsAny<ArgumentException>(() => Event((EventKind)99));
    }
}
