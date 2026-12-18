using System.Net;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Host;

internal interface ICheckoutSimulator
{
    Task ConfirmAsync(TenantId tenant, PaymentAttempt attempt, CancellationToken ct);
}

internal sealed class CheckoutSimulator(HttpClient client, string token, IProviderUpdateHandler updates)
    : ICheckoutSimulator
{
    public async Task ConfirmAsync(TenantId tenant, PaymentAttempt attempt, CancellationToken ct)
    {
        if (attempt.ProviderAccountId != DevelopmentAccounts.StableAccountId(tenant) ||
            !Guid.TryParseExact(attempt.Reference?.Value, "N", out var reference))
            throw new InvalidOperationException();

        using var request = new HttpRequestMessage(HttpMethod.Post, $"sandbox/payments/{reference:N}/confirm");
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.Add("X-Local-Account", attempt.ProviderAccountId.ToString("N"));
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.Conflict)
            response.EnsureSuccessStatusCode();
        await updates.HandleAsync("localpsp", Guid.NewGuid(), tenant, attempt.ProviderAccountId,
            attempt.OperationKey.Value, CancellationToken.None);
    }
}
