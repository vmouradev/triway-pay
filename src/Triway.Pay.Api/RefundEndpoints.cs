using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Api;

internal static class RefundEndpoints
{
    internal const string Path = "/v1/refunds";

    internal static async Task<IResult> RequestAsync(string id, HttpContext http,
        [FromServices] IRefundRequester requester, CancellationToken cancellationToken)
    {
        if (!FinancialPostRequest.TryGetIdempotencyKey(http.Request, out var key))
            return Results.BadRequest();

        var (body, error) = await FinancialPostRequest.ReadJsonAsync<RefundRequest>(http.Request, cancellationToken);
        if (error is not null)
            return error;
        if (body is not { AmountMinor: > 0, Currency: not null })
            return Results.BadRequest();

        Money amount;
        try
        {
            amount = Money.Create(body.AmountMinor, body.Currency);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest();
        }

        if (!Guid.TryParse(id, out var paymentId) || paymentId == Guid.Empty)
            return Results.NotFound();

        var tenantId = http.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id;
        var result = await requester.RequestAsync(tenantId, paymentId, amount, key, cancellationToken);

        return result switch
        {
            { Outcome: RefundRequestOutcome.Conflict } => Results.Conflict(),
            { Outcome: RefundRequestOutcome.PaymentNotFound } => Results.NotFound(),
            { Outcome: RefundRequestOutcome.PaymentNotEligible or RefundRequestOutcome.CaptureReferenceUnavailable
                or RefundRequestOutcome.InsufficientBalance } => Results.UnprocessableEntity(),
            { RefundId: Guid refundId, AcceptedState: RefundState state } when refundId != Guid.Empty =>
                Results.Accepted($"{Path}/{refundId}", Response(refundId, state)),
            _ => throw new InvalidOperationException("Invalid refund request result.")
        };
    }

    internal static async Task<IResult> ReadAsync(string id, HttpContext http, [FromServices] IRefundReader reader,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var refundId) || refundId == Guid.Empty)
            return Results.NotFound();

        var tenantId = http.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id;
        var refund = await reader.FindAsync(tenantId, refundId, cancellationToken);
        if (refund is null || refund.TenantId != tenantId)
            return Results.NotFound();

        return Results.Ok(Response(refund.Id, refund.State));
    }

    private static RefundResponse Response(Guid id, RefundState state) =>
        new(id, JsonNamingPolicy.CamelCase.ConvertName(state.ToString()));

    private sealed record RefundRequest(long AmountMinor, string? Currency);
    private sealed record RefundResponse(Guid Id, string State);
}
