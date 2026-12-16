using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.App;

public sealed class PaymentViews(IPaymentLister lister, IPaymentReader reader,
    IPaymentOverviewReader overview, ILogger<PaymentViews> logger) : AppViews(logger)
{
    public Task<PaymentOverview?> OverviewAsync(HttpContext http) =>
        ReadAsync<PaymentOverview>(http, async (tenant, ct) => await overview.ReadAsync(tenant, ct));

    public Task<PaymentListView?> ListAsync(HttpContext http)
    {
        var query = http.Request.Query;
        var state = query["state"].ToString();
        var cursor = query["cursor"].ToString();
        return ReadAsync(http, async (tenant, ct) =>
        {
            var result = await lister.ListAsync(tenant, state == "" ? null : state,
                query.ContainsKey("cursor") ? cursor : null, 25, ct);
            return new PaymentListView(state, result.Page);
        });
    }

    public Task<PaymentDetail?> DetailAsync(HttpContext http, Guid id) =>
        ReadAsync(http, (tenant, ct) => reader.FindDetailAsync(tenant, id, ct));

    public static string Amount(long minor, string currency)
    {
        var culture = CultureInfo.GetCultureInfo("pt-BR");
        var value = currency switch
        {
            "JPY" => minor.ToString("N0", culture),
            "BRL" or "USD" or "EUR" => (minor / 100m).ToString("N2", culture),
            "BHD" => (minor / 1000m).ToString("N3", culture),
            _ => $"{minor.ToString(CultureInfo.InvariantCulture)} (unidades mínimas)"
        };
        return $"{currency} {value}";
    }

    /// <summary>Variante do Badge (padrao shadcn/ui) de cada estado; o switch sem default obriga a decidir ao criar um estado.</summary>
    public static string Tone(PaymentState state) => state switch
    {
        PaymentState.Captured => "success",
        PaymentState.Declined => "destructive",
        PaymentState.Unknown => "warning",
        PaymentState.Pending => "info",
        PaymentState.Authorized => "default",
        PaymentState.Created or PaymentState.Processing or PaymentState.PartiallyRefunded or PaymentState.Refunded => "secondary",
        PaymentState.Expired or PaymentState.Cancelled => "outline",
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };

    public static string Label(PaymentState state) => state switch
    {
        PaymentState.Created => "Criado",
        PaymentState.Processing => "Em processamento",
        PaymentState.Pending => "Pendente",
        PaymentState.Authorized => "Autorizado",
        PaymentState.Captured => "Capturado",
        PaymentState.Declined => "Recusado",
        PaymentState.Unknown => "Resultado incerto",
        PaymentState.Expired => "Expirado",
        PaymentState.Cancelled => "Cancelado",
        PaymentState.PartiallyRefunded => "Estornado em parte",
        PaymentState.Refunded => "Estornado",
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };
}

public sealed record PaymentListView(string State, PaymentPage? Page)
{
    public string? Next => Page?.NextCursor is { } cursor
        ? "/app/payments" + QueryString.Create("state", State).Add("cursor", cursor).ToString()
        : null;
}
