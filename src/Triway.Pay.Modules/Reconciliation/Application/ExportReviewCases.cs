using System.Globalization;
using System.Text;

namespace Triway.Pay.Modules.Reconciliation.Application;

public sealed record CaseExport(byte[] Bytes, int Count, bool Truncated);

public sealed class ExportReviewCases(ListReviewCases list)
{
    public const int MaxRows = 10_000;
    private const int PageSize = 100;

    public async Task<CaseExport?> ExecuteAsync(Guid tenant, string? state, CancellationToken ct)
    {
        var csv = new StringBuilder("id,state,currency,amountMinor,statementId,reference\r\n");
        var count = 0;
        string? cursor = null;
        do
        {
            var page = await list.ExecuteAsync(tenant, state, cursor, Math.Min(PageSize, MaxRows - count), ct);
            if (page == null)
                return null;

            foreach (var row in page.Items)
            {
                csv.Append(row.Id).Append(',').Append(Cell(row.State)).Append(',')
                    .Append(Cell(row.Currency)).Append(',').Append(row.AmountMinor?.ToString(CultureInfo.InvariantCulture))
                    .Append(',').Append(Cell(row.StatementId)).Append(',').Append(Cell(row.Reference)).Append("\r\n");
                count++;
            }
            cursor = page.NextCursor;
        } while (cursor != null && count < MaxRows);

        return new(Encoding.UTF8.GetBytes(csv.ToString()), count, cursor != null);
    }

    private static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "";
        // Leading spaces are skipped: some spreadsheets still evaluate " =cmd".
        var first = value.TrimStart(' ');
        var prefix = first.Length > 0 && first[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n' ? "'" : "";
        return $"\"{prefix}{value.Replace("\"", "\"\"")}\"";
    }
}
