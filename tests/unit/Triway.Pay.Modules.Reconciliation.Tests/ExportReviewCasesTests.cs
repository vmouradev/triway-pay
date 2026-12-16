using System.Text;
using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Reconciliation.Tests;

public sealed class ExportReviewCasesTests
{
    private const string Header = "id,state,currency,amountMinor,statementId,reference\r\n";
    private readonly Guid tenant = Guid.NewGuid();

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+123")]
    [InlineData("-123")]
    [InlineData("@SUM(A1)")]
    [InlineData("\tformula")]
    [InlineData("\rformula")]
    [InlineData(" =cmd")]
    [InlineData("   @SUM(A1)")]
    public async Task ProtectsTextButPreservesSignedMinorUnits(string reference)
    {
        var row = new CaseSummary(Guid.NewGuid(), "hash", reference, "kind", "Resolved", "Aprovado", long.MinValue, "BRL");
        var export = new ExportReviewCases(new ListReviewCases(new Store(tenant, [row])));
        var result = await export.ExecuteAsync(tenant, "Resolved", default);
        Assert.NotNull(result);
        Assert.Equal(Header + $"{row.Id},\"Resolved\",\"BRL\",-9223372036854775808,\"hash\",\"'{reference}\"\r\n",
            Encoding.UTF8.GetString(result.Bytes));
    }

    [Fact]
    public async Task EscapesQuotesCommasAndEmbeddedLines()
    {
        var row = new CaseSummary(Guid.NewGuid(), "=hash", "a,\"b\"\r\nc", "kind", "InReview", null, null, null);
        var export = new ExportReviewCases(new ListReviewCases(new Store(tenant, [row])));
        var result = await export.ExecuteAsync(tenant, null, default);
        Assert.NotNull(result);
        Assert.Equal(Header + $"{row.Id},\"InReview\",,,\"'=hash\",\"a,\"\"b\"\"\r\nc\"\r\n",
            Encoding.UTF8.GetString(result.Bytes));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(10000, false)]
    [InlineData(10001, true)]
    public async Task ReportsOnlyActualOverflow(int total, bool truncated)
    {
        var rows = Enumerable.Range(0, total).Select(i =>
            new CaseSummary(Guid.NewGuid(), "hash", $"ref{i}", "kind", "Resolved", null, null, null)).ToList();
        var export = new ExportReviewCases(new ListReviewCases(new Store(tenant, rows)));
        Assert.Null(await export.ExecuteAsync(tenant, "invalid", default));
        var result = await export.ExecuteAsync(tenant, "Resolved", default);
        Assert.NotNull(result);
        Assert.Equal(Math.Min(total, 10000), result.Count);
        Assert.Equal(truncated, result.Truncated);
        var lines = Encoding.UTF8.GetString(result.Bytes).Split("\r\n");
        Assert.Equal(result.Count + 2, lines.Length);
        Assert.Equal(Header.TrimEnd(), lines[0]);
        Assert.Empty(lines[^1]);
        for (var i = 0; i < result.Count; i++)
            Assert.StartsWith($"{rows[i].Id},", lines[i + 1]);
    }

    private sealed class Store(Guid expectedTenant, List<CaseSummary> rows) : IReconciliationStore
    {
        public Task<List<CaseSummary>> ListAsync(Guid tenant, string? state, Guid? after, int take, CancellationToken ct)
        {
            Assert.Equal(expectedTenant, tenant);
            Assert.InRange(take, 1, 101);
            var start = after == null ? 0 : rows.FindIndex(row => row.Id == after) + 1;
            return Task.FromResult(rows.Skip(start).Where(row => state == null || row.State == state).Take(take).ToList());
        }

        public Task<ImportReceipt?> FindImportAsync(Guid tenant, string fingerprint, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<ImportReceipt> ImportAsync(Statement statement, Guid actor, ReviewCase[] reviews, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<ReviewInput?> FindAsync(Guid tenant, Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<ResolveOutcome> ResolveAsync(Guid tenant, Guid id, Guid actor, ReviewCase resolved, AdjustmentLimit limit, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
