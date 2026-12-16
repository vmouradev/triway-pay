using System.Text;
using Triway.Pay.Modules.Reconciliation.Adapters;
using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Reconciliation.Tests;

public sealed class ReconciliationTests
{
    private const string Header = "version,provider,from,to,reference,date,currency,amount_minor,total_minor\n";
    private const string Prefix = "1,SIM,2026-01-01,2026-01-31,";
    private const string Row = Prefix + "A,2026-01-02,BRL,10,10";
    private static readonly Guid Tenant = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly IStatementReader Reader = new SyntheticCsvReader();

    private static Result<Statement, ImportError> Read(string rows) =>
        Reader.Read(Tenant, Encoding.UTF8.GetBytes(Header + rows));

    private static Statement Valid(string rows = Row) =>
        Read(rows).Switch(s => s, e => throw new InvalidOperationException(e.ToString()));

    private static ImportError Invalid(string rows) =>
        Read(rows).Switch<ImportError>(_ => throw new InvalidOperationException(), e => e);

    [Fact]
    public void ReplayKeepsOneSnapshotAndDifferentContentChangesIdentity()
    {
        var first = Valid();
        var again = Valid();
        Assert.Equal(first.StatementId, again.StatementId);
        Assert.Equal(first.Fingerprint, again.Fingerprint);
        Assert.NotEqual(first.StatementId, Valid(Row.Replace("SIM", "SIM2")).StatementId);
        var imports = new StatementImports(Tenant).Add(first).Value;
        Assert.Same(imports, imports.Add(again).Value);
        Assert.Single(Assert.Single(imports.Statements).Lines);
    }

    [Fact]
    public void SignedLinesBalanceSeparatelyAndRetainOpaqueEvidence()
    {
        var statement = Valid(Row.Replace(",10,10", ",10,6") + "\n" +
            Prefix + "B,2026-01-03,BRL,-4,6\n" + Prefix + "C,2026-01-03,USD,9,9\n");
        Assert.Equal(6, statement.DeclaredTotals["BRL"]);
        Assert.Equal(9, statement.DeclaredTotals["USD"]);
        Assert.Equal(LineType.Credit, statement.Lines[0].Type);
        Assert.Equal(LineType.Debit, statement.Lines[1].Type);
        Assert.Equal(-4, statement.Lines[1].AmountMinor);
        Assert.Equal(new EvidenceRef(statement.StatementId, 3), statement.Lines[1].Evidence);
    }

    [Fact]
    public void OffsettingCurrencyErrorsCannotPassOrReturnPartialData()
    {
        Assert.Equal(new ImportError(ImportFailure.TotalMismatch, 2),
            Invalid(Row.Replace(",10,10", ",10,9") + "\n" + Prefix + "B,2026-01-02,USD,4,5"));
        Assert.Equal(ImportFailure.TotalMismatch, Invalid(Row + "\n" +
            Prefix + "B,2026-01-02,BRL,9223372036854775807,10").Failure);
    }

    [Theory]
    [InlineData("=X")]
    [InlineData("+X")]
    [InlineData("-X")]
    [InlineData("@X")]
    [InlineData(" \t=X")]
    [InlineData("\"X\"")]
    [InlineData("")]
    public void RejectsUnsafeTextInBothColumns(string text)
    {
        Assert.Equal(3, Invalid(Row + "\n" + Row.Replace(",A,", $",{text},")).Line);
        Assert.Equal(2, Invalid(Row.Replace("SIM", text)).Line);
    }

    [Theory]
    [InlineData("A,2026-02-01,BRL,1,1")]
    [InlineData("A,2026-01-32,BRL,1,1")]
    [InlineData("A,2026-01-02,BRL,1.0,1")]
    [InlineData("A,2026-01-02,BRL,9223372036854775808,1")]
    [InlineData("A,2026-01-02,BRL,1,1,")]
    [InlineData("A,2026-01-02,brl,1,1")]
    [InlineData("A,2026-01-02,BRL,1\0,1")]
    [InlineData("A,2026-01-02,BRL,0,0")]
    [InlineData("A,2026-01-02,BRL,1,1")]
    public void InvalidSecondRowHasPhysicalLineNumber(string tail) =>
        Assert.Equal(3, Invalid(Row + "\n" + Prefix + tail).Line);

    [Fact]
    public void LimitsAndInvalidUtf8AreTyped()
    {
        Assert.Equal(ImportFailure.ByteLimit, Reader.Read(Tenant, new byte[1_048_577]).Error.Failure);
        Assert.Equal(ImportFailure.FieldLimit, Invalid(Row.Replace("SIM", new string('X', 65))).Failure);
        Assert.Equal(new ImportError(ImportFailure.RowLimit, 10002),
            Invalid(string.Join("\n", Enumerable.Repeat(Row, 10001))));
        Assert.Equal(new ImportError(ImportFailure.Encoding, 3),
            Reader.Read(Tenant, [.. Encoding.UTF8.GetBytes(Header + Row + "\n"), 255]).Error);
        Assert.Equal(ImportFailure.Header, Reader.Read(Tenant, "bad"u8).Error.Failure);
    }

    [Fact]
    public void RandomBytesAndMutatedRecordsAlwaysReturnTypedResults()
    {
        var random = new Random(18);
        for (var i = 0; i < 1000; i++)
        {
            var bytes = Encoding.UTF8.GetBytes(Header + Row);
            if (i % 2 == 0) random.NextBytes(bytes);
            else bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            Assert.True(Reader.Read(Tenant, bytes).Switch(s => s.Lines.Length == 1, e => e.Line >= 1));
        }
    }

    [Fact]
    public void FileOnlyEvidenceStillIdentifiesTheCaseAndTenantInAuditAndAdjustment()
    {
        // Duplicate lines are the file-only evidence case that can still be approved (no single line to cite).
        var rows = string.Join("\n", new[] { "A", "A", "B", "B" }.Select(r => Prefix + r + ",2026-01-02,BRL,10,40"));
        var cases = Matcher.Run(Valid(rows), []).Value.Cases;
        var review = new ReviewCase(cases[0]).Start("op").Value;
        var resolved = review.Approve("op2", "missing", -10, "BRL").Value;
        Assert.Equal(Tenant, resolved.History[0].Case.TenantId);
        Assert.Equal("A", resolved.History[1].Case.Reference);
        Assert.Equal(cases[0].Id, resolved.Adjustment!.Case);
        Assert.NotEqual(cases[1].Id, cases[0].Id);
        Assert.Null(resolved.Adjustment.Evidence.Line);
    }

    [Fact]
    public void InvisibleTextCannotAuthorizeAdjustment()
    {
        var discrepancy = Assert.Single(Matcher.Run(Valid(), []).Value.Cases);
        var review = new ReviewCase(discrepancy).Start("op").Value;
        Assert.Equal(ReviewError.InvalidActor, review.Approve("\u200B", "delta", 1, "BRL").Error);
        Assert.Equal(ReviewError.InvalidReason, review.Approve("op", "\uFEFF", 1, "BRL").Error);
    }

    [Fact]
    public void IntermediateSumMayExceedInt64AndRecover()
    {
        var statement = Valid(Prefix + "A,2026-01-02,BRL,9223372036854775807,1\r\n" +
            Prefix + "B,2026-01-02,BRL,2,1\r\n" + Prefix + "C,2026-01-02,BRL,-9223372036854775808,1");
        Assert.Equal(1, statement.DeclaredTotals["BRL"]);
    }

    private static LedgerCandidate Candidate(string reference, long amount = 10, string currency = "BRL") =>
        new(Tenant, reference, currency, amount, new DateOnly(2026, 1, 2));

    [Fact]
    public void TenantBoundaryRejectsMixedInput()
    {
        var other = Guid.NewGuid();
        Assert.Equal(ImportFailure.TenantMismatch, new StatementImports(other).Add(Valid()).Error);
        Assert.Equal(MatchFailure.TenantMismatch,
            Matcher.Run(Valid(), [Candidate("A") with { TenantId = other }]).Error);
    }

    [Fact]
    public void OnlyUniqueExactPairsMatchAcrossPermutations()
    {
        string[] refs = ["A", "B", "C", "D", "E", "F", "F"];
        LedgerCandidate[] candidates = [Candidate("A"), Candidate("B", 11), Candidate("C", 10, "USD"),
            Candidate("E"), Candidate("E", 12), Candidate("F"), Candidate("G")];
        var random = new Random(16);
        for (var i = 0; i < 100; i++)
        {
            random.Shuffle(refs);
            random.Shuffle(candidates);
            var statement = Valid(string.Join("\n", refs.Select(r => Prefix + r + ",2026-01-02,BRL,10,70")));
            var result = Matcher.Run(statement, candidates).Value;
            var match = Assert.Single(result.Matches);
            Assert.Equal(Candidate("A"), match.Candidate);
            Assert.Equal("A", match.Line.Reference);
            Assert.Equal(MatchRule.ReferenceCurrencyAmount, match.Rule);
            Assert.Equal(100, match.ConfidencePercent);
            Assert.Equal(new[] { "B", "C", "D", "E", "F", "G" }, result.Cases.Select(c => c.Reference));
            Assert.Equal(new[] { DiscrepancyKind.ValorDivergente, DiscrepancyKind.MoedaDivergente,
                DiscrepancyKind.LinhaSemCandidato, DiscrepancyKind.Ambiguo,
                DiscrepancyKind.DuplicadaNoExtrato, DiscrepancyKind.CandidatoSemLinha },
                result.Cases.Select(c => c.Kind));
            Assert.Equal(new long[] { 10, 12 }, result.Cases[3].Candidates.Select(c => c.AmountMinor));
            Assert.Equal(2, result.Cases[4].Lines.Length);
        }
    }

    [Fact]
    public void TheActorWhoStartedTheReviewCannotApproveIt()
    {
        var discrepancy = Assert.Single(Matcher.Run(Valid(), [Candidate("A", 12)]).Value.Cases);
        var review = new ReviewCase(discrepancy).Start("op").Value;

        Assert.Equal(ReviewError.SelfApproval, review.Approve("op", "delta", -2, "BRL").Error);
        Assert.Equal(ReviewState.Resolved, review.Reject("op").Value.State);
        Assert.Equal(ReviewState.Resolved, review.Approve("op2", "delta", -2, "BRL").Value.State);
    }

    [Fact]
    public void ACaseWithoutStatementLineCanOnlyBeRejected()
    {
        var discrepancy = Matcher.Run(Valid(), [Candidate("ORPHAN", 5)]).Value.Cases
            .Single(c => c.Kind == DiscrepancyKind.CandidatoSemLinha);
        var review = new ReviewCase(discrepancy).Start("op").Value;

        Assert.Equal(ReviewError.InvalidAdjustment, review.Approve("op2", "delta", 5, "BRL").Error);
        Assert.Equal(ReviewState.Resolved, review.Reject("op2").Value.State);
    }

    [Theory]
    [InlineData(-3)]
    [InlineData(2)]
    [InlineData(-1)]
    public void AValueDifferenceCanOnlyBeSettledByExactlyThatDifference(long amount)
    {
        var discrepancy = Assert.Single(Matcher.Run(Valid(), [Candidate("A", 12)]).Value.Cases);
        Assert.Equal(DiscrepancyKind.ValorDivergente, discrepancy.Kind);
        var review = new ReviewCase(discrepancy).Start("op").Value;

        Assert.Equal(ReviewError.InvalidAdjustment, review.Approve("op2", "delta", amount, "BRL").Error);
    }

    [Fact]
    public void ReviewRequiresValidTransitionsActorAndReasonAndOnlyReturnsData()
    {
        var discrepancy = Assert.Single(Matcher.Run(Valid(), [Candidate("A", 12)]).Value.Cases);
        var initial = new ReviewCase(discrepancy);
        Assert.Equal(ReviewError.InvalidTransition, initial.Approve("op", "delta", -2, "BRL").Error);
        Assert.Equal(ReviewError.InvalidTransition, initial.Reject("op").Error);
        Assert.Equal(ReviewError.InvalidActor, initial.Start(" ").Error);
        var review = initial.Start("op").Value;
        Assert.Equal(ReviewError.InvalidTransition, review.Start("op").Error);
        Assert.Equal(ReviewError.InvalidReason, review.Approve("op", " ", -2, "BRL").Error);
        Assert.Equal(ReviewError.InvalidActor, review.Approve("", "delta", -2, "BRL").Error);
        Assert.Equal(ReviewError.InvalidAdjustment, review.Approve("op", "delta", -2, "USD").Error);
        var resolved = review.Approve("op2", "delta", -2, "BRL").Value;
        Assert.Equal(ReviewState.Resolved, resolved.State);
        Assert.Equal(new Adjustment(-2, "BRL", "delta", "op2", discrepancy.Id, discrepancy.Evidence), resolved.Adjustment);
        Assert.Equal(new[] { "op", "op2" }, resolved.History.Select(a => a.Actor));
        Assert.Equal(Resolution.Aprovado, resolved.History[1].Decision);
        Assert.Equal("delta", resolved.History[1].Reason);
        Assert.Equal(ReviewError.InvalidTransition, resolved.Reject("op").Error);
        var rejected = review.Reject("op").Value;
        Assert.Null(rejected.Adjustment);
        Assert.Equal(Resolution.Rejeitado, rejected.History[1].Decision);
        Assert.Equal(ReviewError.InvalidTransition, rejected.Approve("op", "delta", -2, "BRL").Error);
        Assert.Empty(initial.History);
    }
}
