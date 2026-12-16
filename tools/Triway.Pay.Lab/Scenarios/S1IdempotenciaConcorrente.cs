namespace Triway.Pay.Lab.Scenarios;

public sealed class S1IdempotenciaConcorrente : ICenario
{
    private const int Parallel = 20;
    public string Id => "S1";
    public string Nome => "idempotencia concorrente (20 criacoes, mesma chave)";

    public async Task ExecutarAsync(CenarioContexto ctx, Recorder r, CancellationToken ct)
    {
        var merchant = await ctx.NewMerchantAsync(ct);
        var key = "lab-s1-" + Guid.NewGuid().ToString("N");
        var start = new TaskCompletionSource();
        var calls = Enumerable.Range(0, Parallel).Select(async _ =>
        {
            await start.Task;
            return await merchant.CreatePaymentAsync(1500, key, "lab-s1", ct: ct);
        }).ToList();
        start.SetResult();
        var responses = await Task.WhenAll(calls);

        var statuses = responses.GroupBy(x => x.Status).Select(g => $"{g.Key}x{g.Count()}");
        r.Check($"as {Parallel} respostas sao 202", responses.All(x => x.Status == 202), string.Join(" ", statuses));
        var ids = responses.Select(x => x.Id()).Where(x => x is not null).Distinct().ToList();
        r.Equal("um unico id de pagamento nas respostas", 1, ids.Count);

        var page = await merchant.GetAsync("/v1/payments?limit=100", ct);
        var stored = page.Json?.GetProperty("items").GetArrayLength() ?? -1;
        r.Equal("exatamente 1 pagamento persistido para o tenant", 1, stored);

        var different = await merchant.CreatePaymentAsync(1600, key, "lab-s1", ct: ct);
        r.Equal("mesma chave com corpo diferente => 409", 409, different.Status);
        var after = await merchant.GetAsync("/v1/payments?limit=100", ct);
        r.Equal("o 409 nao criou pagamento", 1, after.Json?.GetProperty("items").GetArrayLength() ?? -1);
    }
}
