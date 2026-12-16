using Xunit.Abstractions;
using static Triway.Pay.Modules.Risk.Tests.RiskTests;

namespace Triway.Pay.Modules.Risk.Tests;

public sealed class SyntheticEvaluationTests(ITestOutputHelper output)
{
    private sealed record Scenario(bool Positive, SecurityEvent[] Events);

    // Label the final observation. P = payment, p = second tenant, H = high payment,
    // A = authentication failure, R = refund request.
    private static class SyntheticV1
    {
        public static readonly Scenario[] Train =
        [
            Row(1, false, "P"), Row(2, true, "AAAA"), Row(3, true, "PPPRRRR")
        ];

        public static readonly Scenario[] Tune =
        [
            Row(4, false, "PP"), Row(5, false, "H"), Row(6, true, "PPP"),
            Row(7, true, "AAA"), Row(8, true, "PRR")
        ];

        public static readonly Scenario[] Test =
        [
            Row(9, false, "AP"), Row(10, false, "PPPPPPPp"), Row(11, false, "PH"),
            Row(12, false, "APPP"), Row(13, true, "PPPPPPP"),
            Row(14, true, "PAAA"), Row(15, true, "PPRRR"), Row(16, true, "AH"),
            Row(17, true, "PPPP")
        ];

        private static Scenario Row(int number, bool positive, string sequence)
        {
            var subject = new Guid(100 + number, 0, 0, new byte[8]);
            var events = sequence.Select((symbol, i) =>
            {
                var id = new RiskIdentity(symbol == 'p' ? B.TenantId : A.TenantId, subject);
                var time = Start.AddMinutes(number).AddSeconds(i);
                var kind = symbol == 'A' ? EventKind.AuthFailure :
                    symbol == 'R' ? EventKind.RefundRequest : EventKind.PaymentAttempt;
                return new SecurityEvent(id, kind, time, symbol == 'H' ? 15000 : null,
                    symbol == 'H' ? "BRL" : null);
            }).ToArray();
            return new(positive, events);
        }
    }

    [Fact]
    public void SplitsShareNeitherSubjectsNorEvents()
    {
        var seen = new HashSet<SecurityEvent>();
        var subjects = new HashSet<Guid>();
        foreach (var split in new[] { SyntheticV1.Train, SyntheticV1.Tune, SyntheticV1.Test })
        {
            var events = split.SelectMany(row => row.Events).ToArray();
            Assert.NotEmpty(events);
            Assert.False(seen.Overlaps(events));
            seen.UnionWith(events);
            var ids = events.Select(e => e.Identity.SubjectId);
            Assert.False(subjects.Overlaps(ids));
            subjects.UnionWith(ids);
        }
    }

    private sealed record Counts(int TP, int FP, int TN, int FN)
    {
        public decimal Precision => (decimal)TP / (TP + FP);
        public decimal Recall => (decimal)TP / (TP + FN);
        public decimal Fpr => (decimal)FP / (FP + TN);
    }

    private static Counts Measure(Scenario[] split, RiskPolicy policy)
    {
        int tp = 0, fp = 0, tn = 0, fn = 0;
        foreach (var row in split)
        {
            var clock = new Clock();
            var engine = new RiskEngine(policy, new InMemoryRiskWindowStore(), clock);
            foreach (var e in row.Events[..^1])
            {
                clock.Now = e.OccurredAt;
                engine.Evaluate(e);
            }
            var last = row.Events[^1];
            clock.Now = last.OccurredAt;
            var flagged = engine.Evaluate(last).Level is RiskLevel.Review or RiskLevel.Block;
            switch (flagged, row.Positive)
            {
                case (true, true): tp++; break;
                case (true, false): fp++; break;
                case (false, true): fn++; break;
                case (false, false): tn++; break;
            }
        }
        return new(tp, fp, tn, fn);
    }

    [Fact]
    public void TuneOnAdjustmentOnlyThenRegressionCheckHeldOutSyntheticScenarios()
    {
        var chosen = new[] { 30, 40, 50 }.Select(t => Policy(t)).MinBy(policy =>
        {
            var counts = Measure(SyntheticV1.Tune, policy);
            return counts.FP + counts.FN;
        })!;
        Assert.Equal(40, chosen.ReviewAt);
        var result = Measure(SyntheticV1.Test, chosen);
        output.WriteLine($"SINTÉTICAS v1 TESTE {chosen.Version} {result}");
        Assert.Equal(new Counts(4, 1, 3, 1), result);
        Assert.Equal(0.8m, result.Precision);
        Assert.Equal(0.8m, result.Recall);
        Assert.Equal(0.25m, result.Fpr);
    }
}
