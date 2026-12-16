namespace Triway.Pay.Lab.Scenarios;

public sealed class S5Credenciais : ICenario
{
    public string Id => "S5";
    public string Nome => "credenciais: emitir, rotacionar com transicao, revogar, escalada negada";

    public async Task ExecutarAsync(CenarioContexto ctx, Recorder r, CancellationToken ct)
    {
        var manager = await ctx.NewMerchantAsync(ct, "credentials:manage", "payments:read");
        var other = await ctx.NewMerchantAsync(ct);

        var issued = await manager.SendAsync(HttpMethod.Post, "/v1/credentials", new { scopes = new[] { "payments:read" } }, ct: ct);
        r.Equal("emissao => 201", 201, issued.Status);
        var child = Child(ctx, manager, issued);
        if (child is null) { r.Check("resposta traz clientId e token", false); return; }
        r.Equal("credencial emitida le pagamentos", 200, (await child.GetAsync("/v1/payments", ct)).Status);
        r.Equal("credencial so de leitura nao gere credenciais (403)", 403,
            (await child.SendAsync(HttpMethod.Post, "/v1/credentials", new { scopes = new[] { "payments:read" } }, ct: ct)).Status);

        var rotated = await manager.SendAsync(HttpMethod.Post, $"/v1/credentials/{child.ClientId}/rotate", new { graceHours = 1 }, ct: ct);
        r.Equal("rotacao => 200", 200, rotated.Status);
        var next = Child(ctx, manager, rotated);
        if (next is null) { r.Check("rotacao devolve nova credencial", false); return; }
        r.Equal("antiga ainda vale na transicao", 200, (await child.GetAsync("/v1/payments", ct)).Status);
        r.Equal("nova vale", 200, (await next.GetAsync("/v1/payments", ct)).Status);

        r.Equal("revogar a antiga => 204", 204,
            (await manager.SendAsync(HttpMethod.Post, $"/v1/credentials/{child.ClientId}/revoke", ct: ct)).Status);
        r.Equal("antiga revogada => 401", 401, (await child.GetAsync("/v1/payments", ct)).Status);
        r.Equal("nova segue valida", 200, (await next.GetAsync("/v1/payments", ct)).Status);
        r.Equal("revogar a nova => 204", 204,
            (await manager.SendAsync(HttpMethod.Post, $"/v1/credentials/{next.ClientId}/revoke", ct: ct)).Status);
        r.Equal("nova revogada => 401", 401, (await next.GetAsync("/v1/payments", ct)).Status);

        foreach (var scope in new[] { "ledger:read", "ops:outbox:read", "credentials:manage", "inexistente:scope" })
        {
            var denied = await manager.SendAsync(HttpMethod.Post, "/v1/credentials", new { scopes = new[] { scope } }, ct: ct);
            var allowed = scope == "credentials:manage"; // delegar o que se possui e permitido (ADR-030)
            r.Check($"emitir escopo '{scope}' " + (allowed ? "permitido (subconjunto)" : "negado (422)"),
                allowed ? denied.Status == 201 : denied.Status == 422, $"status={denied.Status}");
            if (allowed && Child(ctx, manager, denied) is { } created)
                await manager.SendAsync(HttpMethod.Post, $"/v1/credentials/{created.ClientId}/revoke", ct: ct);
        }

        var strong = await ctx.ExtraCredentialAsync(manager, ct, "ledger:read");
        r.Equal("rotacionar credencial com escopo que o chamador nao tem => 404", 404,
            (await manager.SendAsync(HttpMethod.Post, $"/v1/credentials/{strong.ClientId}/rotate", ct: ct)).Status);
        r.Equal("revogar credencial de outro tenant => 404", 404,
            (await other.SendAsync(HttpMethod.Post, $"/v1/credentials/{strong.ClientId}/revoke", ct: ct)).Status);
        r.Equal("a credencial alheia continua valida", 200, (await strong.GetAsync("/v1/ledger/journals", ct)).Status);
    }

    private static Caller? Child(CenarioContexto ctx, Caller owner, ApiResponse response) =>
        response.Id("clientId") is { } id && response.Text("token") is { } token ? ctx.FromToken(owner.Tenant, id, token) : null;
}
