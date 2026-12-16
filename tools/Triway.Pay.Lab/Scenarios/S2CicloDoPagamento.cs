namespace Triway.Pay.Lab.Scenarios;

public sealed class S2CicloDoPagamento : ICenario
{
    public string Id => "S2";
    public string Nome => "ciclo do pagamento com o PSP local";
    public bool RequerPspLocal => true;

    public async Task ExecutarAsync(CenarioContexto ctx, Recorder r, CancellationToken ct)
    {
        var merchant = await ctx.LocalMerchantAsync(ct);
        // final 05 = captura imediata no simulador (tools/Triway.Pay.LocalPsp/Account.cs)
        var created = await merchant.CreatePaymentAsync(1005, "lab-s2-" + Guid.NewGuid().ToString("N"), "lab-s2", ct: ct);
        r.Equal("criacao responde 202", 202, created.Status);
        var id = created.Id();
        if (id is null) { r.Check("resposta traz id", false); return; }

        var captured = await CenarioContexto.WaitAsync(async () =>
            (await merchant.GetAsync($"/v1/payments/{id}", ct)).Text("state") == "captured", TimeSpan.FromSeconds(45), ct);
        var final = await merchant.GetAsync($"/v1/payments/{id}", ct);
        r.Check("estado final captured", captured, "estado=" + final.Text("state"));
        r.Equal("valor preservado", 1005L, final.Json?.GetProperty("amountMinor").GetInt64() ?? -1);

        var posted = await CenarioContexto.WaitAsync(async () =>
            (await Journals(ctx, id.Value, ct)).Count == 1, TimeSpan.FromSeconds(15), ct);
        r.Check("exatamente 1 lancamento de captura no razao", posted, $"lancamentos={(await Journals(ctx, id.Value, ct)).Count}");
        var events = await ctx.Rows.QueryAsync(
            "SELECT event_id::text FROM outbox WHERE aggregate_id = @arg AND type = 'PaymentCaptured'", null, id, ct);
        r.Check("evento PaymentCaptured no outbox", events.Count >= 1, $"eventos={events.Count}");
    }

    internal static Task<IReadOnlyList<string>> Journals(CenarioContexto ctx, Guid payment, CancellationToken ct) =>
        ctx.Rows.QueryAsync("""
            SELECT j.id::text FROM payment_transitions t
            JOIN journals j ON (j.tenant_id, j.source_event_id) = (t.tenant_id, t.event_id)
            WHERE t.payment_id = @arg AND t."to" = 'Captured'
            """, null, payment, ct);
}
