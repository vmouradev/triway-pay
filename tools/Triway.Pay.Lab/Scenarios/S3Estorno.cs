namespace Triway.Pay.Lab.Scenarios;

public sealed class S3Estorno : ICenario
{
    public string Id => "S3";
    public string Nome => "estorno total e parcial, repeticao idempotente";
    public bool RequerPspLocal => true;

    public async Task ExecutarAsync(CenarioContexto ctx, Recorder r, CancellationToken ct)
    {
        var merchant = await ctx.LocalMerchantAsync(ct);
        var created = await merchant.CreatePaymentAsync(2005, "lab-s3-" + Guid.NewGuid().ToString("N"), "lab-s3", ct: ct);
        var id = created.Id();
        if (id is null) { r.Check("pagamento criado", false, $"status={created.Status}"); return; }
        var captured = await CenarioContexto.WaitAsync(async () =>
            (await merchant.GetAsync($"/v1/payments/{id}", ct)).Text("state") == "captured", TimeSpan.FromSeconds(45), ct);
        r.Check("pagamento de 2005 capturado", captured);
        if (!captured) return;

        var key1 = "lab-s3-r1-" + Guid.NewGuid().ToString("N");
        var first = await Refund(merchant, id.Value, 1000, key1, ct);
        r.Equal("estorno parcial de 1000 aceito (202)", 202, first.Status);
        var repeat = await Refund(merchant, id.Value, 1000, key1, ct);
        r.Check("repeticao com a mesma chave devolve o mesmo estorno", repeat.Status == 202 && repeat.Id() == first.Id(),
            $"status={repeat.Status}");
        var conflict = await Refund(merchant, id.Value, 900, key1, ct);
        r.Equal("mesma chave com valor diferente => 409", 409, conflict.Status);

        r.Check("estorno parcial confirmado", await Confirmed(merchant, first.Id(), ct));
        r.Equal("pagamento partiallyRefunded", "partiallyRefunded", (await merchant.GetAsync($"/v1/payments/{id}", ct)).Text("state"));

        var over = await Refund(merchant, id.Value, 1100, "lab-s3-over-" + Guid.NewGuid().ToString("N"), ct);
        r.Equal("estorno acima do saldo (1100 > 1005) => 422", 422, over.Status);

        var second = await Refund(merchant, id.Value, 1005, "lab-s3-r2-" + Guid.NewGuid().ToString("N"), ct);
        r.Equal("estorno do saldo restante (1005) aceito", 202, second.Status);
        r.Check("estorno total confirmado", await Confirmed(merchant, second.Id(), ct));
        r.Equal("pagamento refunded", "refunded", (await merchant.GetAsync($"/v1/payments/{id}", ct)).Text("state"));

        var extra = await Refund(merchant, id.Value, 100, "lab-s3-extra-" + Guid.NewGuid().ToString("N"), ct);
        r.Equal("estorno apos o total => 422", 422, extra.Status);

        var sum = await ctx.Rows.QueryAsync(
            "SELECT sum(amount_minor)::text FROM refunds WHERE payment_id = @arg AND state = 'Confirmed'", null, id, ct);
        r.Equal("soma dos estornos confirmados = valor capturado", "2005", sum.FirstOrDefault());
    }

    private static Task<ApiResponse> Refund(Caller c, Guid payment, long amount, string key, CancellationToken ct) =>
        c.SendAsync(HttpMethod.Post, $"/v1/payments/{payment}/refunds", new { amountMinor = amount, currency = "BRL" }, key, ct: ct);

    private static Task<bool> Confirmed(Caller c, Guid? refund, CancellationToken ct) =>
        CenarioContexto.WaitAsync(async () =>
            refund is { } id && (await c.GetAsync($"/v1/refunds/{id}", ct)).Text("state") == "confirmed",
            TimeSpan.FromSeconds(45), ct);
}
