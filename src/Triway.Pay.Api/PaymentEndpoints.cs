using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Api;

internal static class PaymentEndpoints
{
    internal const string Path = "/v1/payments";
    private const string Operation = "payments.create";

    internal static async Task<IResult> CreateAsync(HttpContext http, [FromServices] IPaymentCreator creator,
        CancellationToken cancellationToken)
    {
        if (!FinancialPostRequest.TryGetIdempotencyKey(http.Request, out var key))
            return Results.BadRequest();

        var (request, error) = await FinancialPostRequest.ReadJsonAsync<CreatePaymentRequest>(http.Request,
            cancellationToken);
        if (error is not null)
            return error;
        if (request is not { AmountMinor: > 0, Currency: not null, Method: "pix" })
            return Results.BadRequest();

        try
        {
            _ = Money.Create(request.AmountMinor, request.Currency);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest();
        }

        var tenantId = http.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id;
        var result = await creator.CreateAsync(tenantId, Operation, key, request, cancellationToken);

        return result switch
        {
            { Outcome: CreatePaymentOutcome.Conflict } => Results.Conflict(),
            { Outcome: CreatePaymentOutcome.RejectedByPolicy } => Results.UnprocessableEntity(),
            { Outcome: CreatePaymentOutcome.Succeeded, PaymentId: Guid id } when id != Guid.Empty =>
                Results.Accepted($"{Path}/{id}", Response(id, PaymentState.Created, request.AmountMinor, request.Currency)),
            _ => throw new InvalidOperationException("Invalid payment creation result.")
        };
    }

    internal static async Task<IResult> ListAsync(HttpContext http, string? state, string? cursor, string? limit,
        [FromServices] IPaymentLister lister, CancellationToken ct)
    {
        int? size = null;
        if (limit != null)
        {
            if (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                return Results.BadRequest();
            size = parsed;
        }

        var tenant = http.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id;
        var result = await lister.ListAsync(tenant, state, cursor, size, ct);
        return result.Outcome switch
        {
            PaymentListOutcome.InvalidRequest => Results.BadRequest(),
            PaymentListOutcome.Listed => Results.Ok(new
            {
                items = result.Page!.Items.Select(item => new
                {
                    item.Id,
                    state = JsonNamingPolicy.CamelCase.ConvertName(item.State.ToString()),
                    item.AmountMinor,
                    item.Currency,
                    item.CreatedAt
                }),
                result.Page.NextCursor
            }),
            _ => throw new InvalidOperationException("Invalid payment list result.")
        };
    }

    internal static async Task<IResult> ReadAsync(string id, HttpContext http, [FromServices] IPaymentReader reader,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var paymentId) || paymentId == Guid.Empty)
            return Results.NotFound();

        var tenantId = http.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id;
        var order = await reader.FindAsync(tenantId, paymentId, cancellationToken);
        if (order is null || order.TenantId != tenantId)
            return Results.NotFound();

        return Results.Ok(Response(order.Id, order.State, order.Amount.AmountMinor, order.Amount.Currency));
    }

    private static PaymentResponse Response(Guid id, PaymentState state, long amountMinor, string currency) =>
        new(id, JsonNamingPolicy.CamelCase.ConvertName(state.ToString()), amountMinor, currency, $"{Path}/{id}");

    private sealed record PaymentResponse(Guid Id, string State, long AmountMinor, string Currency, string StatusUrl);
}
