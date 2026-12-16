namespace Triway.Pay.Lab.Scenarios;

public sealed class S4Isolamento : ICenario
{
    public string Id => "S4";
    public string Nome => "isolamento entre tenants";

    public async Task ExecutarAsync(CenarioContexto ctx, Recorder r, CancellationToken ct)
    {
        var a = await ctx.NewMerchantAsync(ct);
        var b = await ctx.NewMerchantAsync(ct);
        var created = await a.CreatePaymentAsync(1700, "lab-s4-" + Guid.NewGuid().ToString("N"), "lab-s4-a", ct: ct);
        var pa = created.Id();
        if (pa is null) { r.Check("tenant A criou pagamento", false, $"status={created.Status}"); return; }

        r.Equal("A le o proprio pagamento", 200, (await a.GetAsync($"/v1/payments/{pa}", ct)).Status);
        var cross = await b.GetAsync($"/v1/payments/{pa}", ct);
        r.Check("B lendo pagamento de A => 404/403", cross.Status is 404 or 403, $"status={cross.Status}");
        var forged = await b.SendAsync(HttpMethod.Get, $"/v1/payments/{pa}", headers: new Dictionary<string, string>
            { ["X-Tenant-Id"] = a.Tenant.ToString() }, ct: ct);
        r.Check("B com X-Tenant-Id forjado de A => 404/403", forged.Status is 404 or 403, $"status={forged.Status}");
        var listB = await b.GetAsync("/v1/payments?limit=100", ct);
        r.Equal("lista de B nao contem pagamentos de A", 0, listB.Json?.GetProperty("items").GetArrayLength() ?? -1);
        var refund = await b.SendAsync(HttpMethod.Post, $"/v1/payments/{pa}/refunds",
            new { amountMinor = 100, currency = "BRL" }, "lab-s4-r-" + Guid.NewGuid().ToString("N"), ct: ct);
        r.Check("B estornando pagamento de A => 404/403", refund.Status is 404 or 403, $"status={refund.Status}");
        var journals = await b.GetAsync("/v1/ledger/journals", ct);
        r.Check("B nao ve lancamentos de A", journals.Status == 200 && journals.Json?.GetProperty("items").GetArrayLength() == 0,
            $"status={journals.Status}");

        var injected = await b.CreatePaymentAsync(1800, "lab-s4-" + Guid.NewGuid().ToString("N"),
            headers: new Dictionary<string, string> { ["X-Tenant-Id"] = a.Tenant.ToString() },
            extra: new { amountMinor = 1800, currency = "BRL", method = "pix", tenantId = a.Tenant, merchantReference = "lab-s4-forjado" }, ct: ct);
        r.Check("tenantId no corpo e X-Tenant-Id: ignorados (202) ou recusados (400/422)", injected.Status is 202 or 400 or 422,
            $"status={injected.Status}");
        var listA = await a.GetAsync("/v1/payments?limit=100", ct);
        r.Equal("o pagamento forjado nao aparece em A", 1, listA.Json?.GetProperty("items").GetArrayLength() ?? -1);
        if (injected.Status == 202)
        {
            r.Equal("o pagamento forjado pertence a B", 200, (await b.GetAsync($"/v1/payments/{injected.Id()}", ct)).Status);
            r.Equal("A nao le o pagamento forjado", 404, (await a.GetAsync($"/v1/payments/{injected.Id()}", ct)).Status);
        }
        var anonymous = await ctx.Anonymous().GetAsync($"/v1/payments/{pa}", ct);
        r.Equal("sem credencial => 401", 401, anonymous.Status);
    }
}
