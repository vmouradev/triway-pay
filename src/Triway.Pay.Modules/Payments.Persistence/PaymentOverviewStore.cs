using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PaymentOverviewStore(DbContextOptions<PaymentsDbContext> options) : IPaymentOverviewStore
{
    private sealed record Row(string State, string Currency, long Count, long CapturedMinor);

    public async Task<IReadOnlyList<PaymentGroup>> GroupAsync(TenantId tenant, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT state AS "State", currency AS "Currency", count(*) AS "Count",
                   coalesce(sum(amount_minor) FILTER (WHERE state = 'Captured'), 0)::bigint AS "CapturedMinor"
            FROM payments
            WHERE tenant_id = {tenant.Value}
            GROUP BY state, currency
            """).ToListAsync(ct);
        return rows.Select(row => new PaymentGroup(ParseState(row.State),
            row.Currency, row.Count, row.CapturedMinor)).ToArray();
    }

    // Fail closed: an unknown stored state must surface as an error, never be silently skipped or guessed.
    private static PaymentState ParseState(string value) =>
        Enum.TryParse<PaymentState>(value, false, out var state) && Enum.IsDefined(state) && !char.IsDigit(value[0])
            ? state
            : throw new InvalidDataException("Unknown payment state stored in payments.");
}
