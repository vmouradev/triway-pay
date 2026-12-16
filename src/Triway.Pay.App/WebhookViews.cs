using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.App;

public sealed class WebhookViews(IWebhookAdministration endpoints, IDeliveryManagement deliveries,
    ILogger<WebhookViews> logger) : AppViews(logger)
{
    public Task<EndpointView[]?> ListAsync(HttpContext http) =>
        ReadAsync<EndpointView[]>(http, async (tenant, ct) =>
            (await endpoints.ListAsync(tenant.Value, ct)).Select(EndpointView.From).ToArray());

    public Task<WebhookDetailView?> DetailAsync(HttpContext http, Guid id) =>
        ReadAsync<WebhookDetailView>(http, async (tenant, ct) =>
        {
            var endpoint = await endpoints.FindAsync(tenant.Value, id, ct);
            if (endpoint is null)
                return null;

            var cursor = http.Request.Query.TryGetValue("cursor", out var value) ? value.ToString() : null;
            var result = await deliveries.ListAsync(tenant.Value, id, null, cursor, 25, ct);
            return result.Outcome switch
            {
                ListDeliveriesOutcome.NotFound => null,
                ListDeliveriesOutcome.InvalidRequest => new(EndpointView.From(endpoint), null, null),
                ListDeliveriesOutcome.Listed when result.Page is { } page => new(EndpointView.From(endpoint),
                    page.Items.Select(DeliveryView.From).ToArray(),
                    page.NextCursor is { } next ? $"/app/webhooks/{id}{QueryString.Create("cursor", next)}" : null),
                _ => throw new InvalidOperationException()
            };
        });
}

public sealed record EndpointView(Guid Id, string Address, string Events, bool Enabled, string? DisabledAt, string Reason)
{
    public bool CanEnable(ClaimsPrincipal user) => !Enabled && user.HasClaim("scope", Scopes.WebhooksWrite);

    public static EndpointView From(EndpointSummary endpoint) => new(endpoint.Id, AddressOf(endpoint.Url),
        string.Join(", ", endpoint.EventTypes), endpoint.Enabled,
        endpoint.DisabledAt is { } at ? AppViews.Date(at) : null,
        endpoint.DisabledReason == "ConsecutiveFailures" ? "Falhas consecutivas" : "Motivo não registrado");

    private static string AddressOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.Host.Length > 0
            ? $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}"
            : "Endereço indisponível";
}

public sealed record WebhookDetailView(EndpointView Endpoint, DeliveryView[]? Items, string? Next);

public sealed record DeliveryView(Guid Id, string Icon, string State, int Attempts, string NextAttempt, string Result)
{
    public static DeliveryView From(DeliverySummary item)
    {
        var (icon, state) = item.State switch
        {
            "Pending" => ("◷", "Pendente"),
            "Delivered" => ("✓", "Entregue"),
            "Failed" => ("✕", "Falha"),
            "Exhausted" => ("⚠", "Tentativas esgotadas"),
            _ => ("?", "Estado desconhecido")
        };
        var result = item.LastResult switch
        {
            null => "Sem tentativa",
            "Delivered" => "Sucesso",
            "RetryableFailure" => "Falha temporária",
            "PermanentFailure" => "Falha permanente",
            "Blocked" => "Bloqueada",
            _ => "Indisponível"
        };
        return new(item.Id, icon, state, item.Attempts,
            item.NextAttemptAt is { } next ? AppViews.Date(next) : "—", result);
    }
}
