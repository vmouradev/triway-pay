using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Reconciliation.Application;

namespace Triway.Pay.App;

public sealed class ReconciliationViews(ListReviewCases list, IReconciliationStore store,
    ILogger<ReconciliationViews> logger) : AppViews(logger)
{
    public Task<ReconciliationListView?> ListAsync(HttpContext http)
    {
        var query = http.Request.Query;
        var state = query["state"].ToString();
        return ReadAsync(http, async (tenant, ct) =>
        {
            var page = await list.ExecuteAsync(tenant.Value, state == "" ? null : state,
                query.TryGetValue("cursor", out var cursor) ? cursor.ToString() : null, 25, ct);
            return new ReconciliationListView(state, page);
        });
    }

    public Task<ReviewInput?> DetailAsync(HttpContext http, Guid id) =>
        ReadAsync(http, (tenant, ct) => store.FindAsync(tenant.Value, id, ct));

    public static string Kind(string kind) => kind switch
    {
        "LinhaSemCandidato" => "Linha sem candidato",
        "DuplicadaNoExtrato" => "Referência duplicada no extrato",
        "CandidatoSemLinha" => "Pagamento sem linha no extrato",
        "ValorDivergente" => "Valor divergente",
        "MoedaDivergente" => "Moeda divergente",
        "Ambiguo" => "Mais de um pagamento candidato",
        _ => kind
    };
}

public sealed record ReconciliationListView(string State, CasePage? Page)
{
    public string? Next => Page?.NextCursor is { } cursor
        ? "/app/reconciliation" + QueryString.Create("state", State).Add("cursor", cursor).ToString()
        : null;
}
