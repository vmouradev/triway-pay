using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Reconciliation.Tests;

public sealed class AdjustmentPolicyTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Importer = Guid.NewGuid();
    private static readonly Guid Reviewer = Guid.NewGuid();

    [Fact]
    public void DefaultsToTenThousandAndAcceptsTheDocumentedRange()
    {
        Assert.Equal(10_000, AdjustmentLimit.Parse(null).MaxMinor);
        Assert.Equal(1, AdjustmentLimit.Parse("1").MaxMinor);
        Assert.Equal(10_000_000, AdjustmentLimit.Parse("10000000").MaxMinor);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("10000001")]
    [InlineData("+5")]
    [InlineData(" 5")]
    [InlineData("5 ")]
    [InlineData("1.5")]
    [InlineData("1,000")]
    [InlineData("abc")]
    [InlineData("99999999999999999999")]
    public void InvalidConfigurationFailsClearly(string value) =>
        Assert.Contains("Reconciliation:Adjustment:MaxMinor",
            Assert.Throws<AdjustmentConfigurationException>(() => AdjustmentLimit.Parse(value)).Message);

    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(100, -100, true)]
    [InlineData(100, 101, false)]
    [InlineData(100, -101, false)]
    [InlineData(100, long.MinValue, false)]
    [InlineData(100, long.MaxValue, false)]
    public void LimitUsesTheAbsoluteValue(long max, long amount, bool allowed) =>
        Assert.Equal(allowed, AdjustmentLimit.Parse(max.ToString()).Allows(amount));

    [Fact]
    public async Task TheConfiguredLimitIsHandedToTheStoreSoReplaysAreJudgedFirst()
    {
        var store = new FakeStore();
        var limit = AdjustmentLimit.Parse("100");
        Assert.Equal(DecisionOutcome.Resolved, await new DecideReviewCase(store, limit).ExecuteAsync(Tenant, Reviewer,
            Guid.NewGuid(), new("Aprovado", "ajuste", 500, "BRL"), default));
        Assert.Same(limit, Assert.Single(store.Limits));
    }

    [Theory]
    [InlineData(ResolveOutcome.OverLimit, DecisionOutcome.OverLimit)]
    [InlineData(ResolveOutcome.CurrencyMismatch, DecisionOutcome.CurrencyMismatch)]
    [InlineData(ResolveOutcome.AboveLineAmount, DecisionOutcome.AboveLineAmount)]
    [InlineData(ResolveOutcome.LineAmountOutOfRange, DecisionOutcome.LineAmountOutOfRange)]
    [InlineData(ResolveOutcome.Conflict, DecisionOutcome.Conflict)]
    public async Task StoreRefusalsMapToTheirOwnOutcomes(ResolveOutcome refusal, DecisionOutcome expected) =>
        Assert.Equal(expected, await new DecideReviewCase(new FakeStore { Result = refusal }, AdjustmentLimit.Parse(null))
            .ExecuteAsync(Tenant, Reviewer, Guid.NewGuid(), new("Aprovado", "ajuste", 5, "BRL"), default));

    [Fact]
    public async Task RejectionIsNeverLimitedAndCarriesNoAdjustment()
    {
        var store = new FakeStore();
        var decide = new DecideReviewCase(store, AdjustmentLimit.Parse("1"));
        Assert.Equal(DecisionOutcome.Resolved, await decide.ExecuteAsync(Tenant, Reviewer, Guid.NewGuid(),
            new("Rejeitado", null, null, null), default));
        Assert.Null(Assert.Single(store.Resolved).Adjustment);
    }

    [Fact]
    public async Task StoreRefusalOfAnAlreadyAdjustedLineSurfacesAsItsOwnOutcome()
    {
        var store = new FakeStore { Result = ResolveOutcome.LineAlreadyAdjusted };
        var decide = new DecideReviewCase(store, AdjustmentLimit.Parse(null));
        Assert.Equal(DecisionOutcome.LineAlreadyAdjusted, await decide.ExecuteAsync(Tenant, Reviewer, Guid.NewGuid(),
            new("Aprovado", "ajuste", 5, "BRL"), default));
    }

    private sealed class FakeStore : IReconciliationStore
    {
        public List<ReviewCase> Resolved { get; } = [];
        public List<AdjustmentLimit> Limits { get; } = [];
        public ResolveOutcome Result { get; init; } = ResolveOutcome.Resolved;

        public Task<ReviewInput?> FindAsync(Guid tenant, Guid id, CancellationToken ct)
        {
            var line = new StatementLine("A", new(2026, 1, 2), "BRL", 10, new("hash", 2));
            return Task.FromResult<ReviewInput?>(new(new(Tenant, "hash", "A"), Importer,
                DiscrepancyKind.LinhaSemCandidato, [line]));
        }

        public Task<ResolveOutcome> ResolveAsync(Guid tenant, Guid id, Guid actor, ReviewCase resolved,
            AdjustmentLimit limit, CancellationToken ct)
        {
            Resolved.Add(resolved);
            Limits.Add(limit);
            return Task.FromResult(Result);
        }

        public Task<ImportReceipt?> FindImportAsync(Guid tenant, string fingerprint, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<ImportReceipt> ImportAsync(Statement statement, Guid actor, ReviewCase[] reviews, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<List<CaseSummary>> ListAsync(Guid tenant, string? state, Guid? after, int take, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
