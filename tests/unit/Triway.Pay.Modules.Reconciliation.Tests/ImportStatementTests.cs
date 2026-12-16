using System.Text;
using Triway.Pay.Modules.Reconciliation.Adapters;
using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Reconciliation.Tests;

public sealed class ImportStatementTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    private static byte[] Csv(string to, params (string Reference, long Amount)[] rows)
    {
        var total = rows.Sum(r => r.Amount);
        return Encoding.UTF8.GetBytes("version,provider,from,to,reference,date,currency,amount_minor,total_minor\n" +
            string.Join("\n", rows.Select(r => $"1,fake,2026-01-01,{to},{r.Reference},2026-01-02,BRL,{r.Amount},{total}")));
    }

    private static LedgerCandidate Candidate(string reference, long amount, Guid? tenant = null) =>
        new(tenant ?? Tenant, reference, "BRL", amount, new(2026, 1, 2));

    private static ImportStatement Importer(Source source, Store store) => new(new SyntheticCsvReader(), store, source);

    [Fact]
    public async Task MatchedLinesCreateNoCaseAndTheRestGoToReviewWithTheirCandidates()
    {
        var source = new Source([Candidate("A", 10), Candidate("B", 5), Candidate("ORPHAN", 7)]);
        var store = new Store();

        var receipt = (await Importer(source, store).ExecuteAsync(Tenant, Actor,
            Csv("2026-01-31", ("A", 10), ("B", 4), ("C", 3)), default)).Value;

        Assert.Equal(3, receipt.LineCount);
        Assert.Equal(["B:ValorDivergente", "C:LinhaSemCandidato", "ORPHAN:CandidatoSemLinha"],
            store.Imported.Select(r => $"{r.Discrepancy.Reference}:{r.Discrepancy.Kind}").ToArray());
        Assert.Equal((Tenant, "fake", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), CandidateLimits.MaxCandidates + 1),
            source.Calls.Single());
    }

    [Theory]
    [InlineData("2026-04-03", true)]
    [InlineData("2026-04-04", false)]
    public async Task PeriodIsLimitedToNinetyThreeDaysBeforeAnyLookupOrWrite(string to, bool accepted)
    {
        var source = new Source([]);
        var store = new Store();

        var result = await Importer(source, store).ExecuteAsync(Tenant, Actor, Csv(to, ("A", 10)), default);

        if (accepted)
            Assert.Single(store.Imported);
        else
        {
            Assert.Equal(ImportFailure.PeriodTooLong, result.Error.Failure);
            Assert.Empty(source.Calls);
            Assert.Empty(store.Imported);
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task MoreThanTheCandidateCapIsRefusedWithoutWriting(int excess, bool accepted)
    {
        var candidates = Enumerable.Range(0, CandidateLimits.MaxCandidates + excess)
            .Select(i => Candidate($"R{i}", 1)).ToArray();
        var store = new Store();

        var result = await Importer(new Source(candidates), store).ExecuteAsync(Tenant, Actor,
            Csv("2026-01-31", ("A", 10)), default);

        Assert.Equal(accepted, store.Imported.Length > 0);
        if (!accepted)
            Assert.Equal(ImportFailure.CandidateLimit, result.Error.Failure);
    }

    [Fact]
    public async Task ReplayReturnsTheStoredReceiptWithoutQueryingOrWriting()
    {
        var existing = new ImportReceipt("HASH", 1, 1);
        var source = new Source([Candidate("A", 10)]);
        var store = new Store { Existing = existing };

        var result = await Importer(source, store).ExecuteAsync(Tenant, Actor, Csv("2026-04-30", ("A", 10)), default);

        Assert.Equal(existing, result.Value);
        Assert.Empty(source.Calls);
        Assert.Empty(store.Imported);
    }

    [Fact]
    public async Task ACandidateOfAnotherTenantIsNeverAccepted()
    {
        var store = new Store();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Importer(
            new Source([Candidate("A", 10, Guid.NewGuid())]), store).ExecuteAsync(Tenant, Actor,
            Csv("2026-01-31", ("A", 10)), default));

        Assert.Empty(store.Imported);
    }

    private sealed class Source(LedgerCandidate[] candidates) : IReconciliationCandidateSource
    {
        public List<(Guid, string, DateOnly, DateOnly, int)> Calls { get; } = [];

        public Task<IReadOnlyList<LedgerCandidate>> ListAsync(Guid tenant, string provider, DateOnly from, DateOnly to,
            int limit, CancellationToken ct)
        {
            Calls.Add((tenant, provider, from, to, limit));
            return Task.FromResult<IReadOnlyList<LedgerCandidate>>(candidates.Take(limit).ToArray());
        }
    }

    private sealed class Store : IReconciliationStore
    {
        public ImportReceipt? Existing { get; init; }
        public ReviewCase[] Imported { get; private set; } = [];

        public Task<ImportReceipt?> FindImportAsync(Guid tenant, string fingerprint, CancellationToken ct) =>
            Task.FromResult(Existing);

        public Task<ImportReceipt> ImportAsync(Statement statement, Guid actor, ReviewCase[] reviews, CancellationToken ct)
        {
            Imported = reviews;
            return Task.FromResult(new ImportReceipt(statement.StatementId, statement.Lines.Length, reviews.Length));
        }

        public Task<List<CaseSummary>> ListAsync(Guid tenant, string? state, Guid? after, int take, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<ReviewInput?> FindAsync(Guid tenant, Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<ResolveOutcome> ResolveAsync(Guid tenant, Guid id, Guid actor, ReviewCase resolved,
            AdjustmentLimit limit, CancellationToken ct) => throw new NotSupportedException();
    }
}
