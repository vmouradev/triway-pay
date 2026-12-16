using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PaymentListStore(DbContextOptions<PaymentsDbContext> options) : IPaymentListStore
{
    private sealed record Row(Guid Id, string State, long AmountMinor, string Currency, DateTimeOffset CreatedAt);

    public async Task<IReadOnlyList<PaymentSummary>> ListAsync(TenantId tenant, PaymentState? state,
        PaymentPosition? after, int take, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        var query = db.Database.SqlQuery<Row>($"""
            SELECT id AS "Id", state AS "State", amount_minor AS "AmountMinor",
                   currency AS "Currency", created_at AS "CreatedAt"
            FROM payments WHERE tenant_id = {tenant.Value}
            """);
        if (state.HasValue)
        {
            var name = state.Value.ToString();
            query = query.Where(row => row.State == name);
        }
        if (after != null)
            query = query.Where(row => EF.Functions.LessThan(ValueTuple.Create(row.CreatedAt, row.Id),
                ValueTuple.Create(after.CreatedAt, after.Id)));

        var rows = await query.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .Take(take).ToListAsync(ct);
        return rows.Select(row => new PaymentSummary(row.Id, Enum.Parse<PaymentState>(row.State),
            row.AmountMinor, row.Currency, row.CreatedAt)).ToArray();
    }
}
