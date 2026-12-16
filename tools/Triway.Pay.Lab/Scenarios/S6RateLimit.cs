namespace Triway.Pay.Lab.Scenarios;

public sealed class S6RateLimit : ICenario
{
    public string Id => "S6";
    public string Nome => "rate limit: 429 com Retry-After sem afetar /health nem outro tenant";

    public async Task ExecutarAsync(CenarioContexto ctx, Recorder r, CancellationToken ct)
    {
        var noisy = await ctx.NewMerchantAsync(ct, "payments:read");
        var quiet = await ctx.NewMerchantAsync(ct, "payments:read");
        var limit = ctx.Options.AuthenticatedLimit;

        ApiResponse? limited = null;
        var sent = 0;
        while (limited is null && sent < limit * 2 + 100)
        {
            var wave = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => noisy.GetAsync("/v1/payments?limit=1", ct)));
            sent += wave.Length;
            limited = wave.FirstOrDefault(x => x.Status == 429);
        }
        r.Check("a cota estourada gera 429", limited is not null, $"requisicoes={sent} cota={limit}");
        if (limited is null) return;
        r.Check("429 traz Retry-After inteiro positivo", int.TryParse(limited.RetryAfter, out var seconds) && seconds > 0,
            "Retry-After=" + limited.RetryAfter);
        r.Equal("o cliente segue limitado", 429, (await noisy.GetAsync("/v1/payments?limit=1", ct)).Status);
        r.Equal("outro tenant nao e afetado", 200, (await quiet.GetAsync("/v1/payments?limit=1", ct)).Status);
        r.Equal("/health/live nao e afetado", 200, (await Health(ctx, "/health/live", ct)));
        r.Equal("/health/ready nao e afetado", 200, (await Health(ctx, "/health/ready", ct)));
    }

    private static async Task<int> Health(CenarioContexto ctx, string path, CancellationToken ct) =>
        (int)(await ctx.Http.GetAsync(path, ct)).StatusCode;
}
