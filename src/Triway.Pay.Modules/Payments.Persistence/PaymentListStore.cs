using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PaymentListStore(DbContextOptions<PaymentsDbContext> options) : IPaymentListStore
{
    private readonly PooledReads reads = new(options);

    public async Task<IReadOnlyList<PaymentSummary>> ListAsync(TenantId tenant, PaymentState? state,
        PaymentPosition? after, int take, CancellationToken ct)
    {
        await using var lease = await reads.LeaseAsync(ct);
        await using var command = new NpgsqlCommand { Connection = lease.Connection };
        var sql = new StringBuilder("SELECT id, state, amount_minor, currency, created_at FROM payments WHERE tenant_id = $1");
        command.Parameters.Add(new() { Value = tenant.Value });
        if (state.HasValue)
        {
            command.Parameters.Add(new() { Value = state.Value.ToString() });
            sql.Append(" AND state = $").Append(command.Parameters.Count);
        }
        if (after != null)
        {
            command.Parameters.Add(new() { Value = after.CreatedAt });
            command.Parameters.Add(new() { Value = after.Id });
            sql.Append(" AND (created_at, id) < ($").Append(command.Parameters.Count - 1)
                .Append(", $").Append(command.Parameters.Count).Append(')');
        }
        command.Parameters.Add(new() { Value = take });
        command.CommandText = sql.Append(" ORDER BY created_at DESC, id DESC LIMIT $")
            .Append(command.Parameters.Count).ToString();

        await using var reader = await command.ExecuteReaderAsync(ct);
        var items = new List<PaymentSummary>(take);
        while (await reader.ReadAsync(ct))
            items.Add(new(reader.GetGuid(0), Enum.Parse<PaymentState>(reader.GetString(1)), reader.GetInt64(2),
                reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4)));
        return items;
    }
}
