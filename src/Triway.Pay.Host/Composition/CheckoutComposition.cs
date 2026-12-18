using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Triway.Pay.Api;
using Triway.Pay.App;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Host;

internal interface ICheckoutQr
{
    PixPattern Encode(string reference);
}

internal static class CheckoutComposition
{
    public static void AddServices(WebApplicationBuilder builder)
    {
        if (!bool.TryParse(builder.Configuration["Checkout:Enabled"] ?? "false", out var isEnabled))
            throw new HostConfigurationException("Defina Checkout:Enabled como true ou false.");
        if (!isEnabled)
            return;

        var isSimulated = builder.Environment.IsDevelopment() && builder.Configuration["Psp:Mode"] == "Fake";
        var payload = builder.Configuration["Checkout:PixPayload"] ?? (isSimulated ? "Simulated" : "Reference");
        if (payload is not ("Simulated" or "Reference"))
            throw new HostConfigurationException("Defina Checkout:PixPayload como Simulated ou Reference.");
        if (payload == "Simulated" && !isSimulated)
            throw new HostConfigurationException("Checkout:PixPayload=Simulated só é permitido em Development com Psp:Mode=Fake.");
        if (builder.Configuration["Checkout:MerchantName"] is { } name && (string.IsNullOrWhiteSpace(name) || name.Length > 60 || name.Any(char.IsControl)))
            throw new HostConfigurationException("Checkout:MerchantName deve ter de 1 a 60 caracteres imprimíveis.");
        builder.Services.AddSingleton<ICheckoutPixPayload>(payload == "Simulated" ? new SimulatedPixPayload() : new ReferencePixPayload());
        builder.Services.AddSingleton(CheckoutLinks.Configure(builder.Configuration, builder.Environment.IsDevelopment()));
        builder.Services.AddSingleton<ICheckoutLinks>(sp => sp.GetRequiredService<CheckoutLinks>());
    }

    public static void Map(WebApplication app)
    {
        if (app.Services.GetService<CheckoutLinks>() is not { } links)
            return;

        var simulator = app.Environment.IsDevelopment() && app.Configuration["Psp:Provider"] == "LocalPsp"
            && app.Configuration["Psp:Mode"] == "Fake" ? app.Services.GetRequiredService<ICheckoutSimulator>() : null;
        var isPrimary = app.Services.GetService<PendingPaymentHint>() is not null;
        var qr = app.Services.GetService<ICheckoutQr>();
        var payloads = app.Services.GetRequiredService<ICheckoutPixPayload>();
        var merchantName = app.Configuration["Checkout:MerchantName"];
        const string path = "/checkout/{id:guid}";
        app.MapMethods(path, simulator is null ? ["GET"] : ["GET", "POST"], HandleAsync).AllowAnonymous();

        async Task<IResult> HandleAsync(Guid id, HttpContext http, IPaymentReader reader,
            IPaymentAttemptStore attempts, TimeProvider clock, CancellationToken ct,
            [Microsoft.AspNetCore.Mvc.FromServices] IIngestRejectionStore? rejections = null)
        {
            var request = http.Request;
            var rejectionDelay = Task.Delay(10, ct);
            var token = request.Query["t"];
            var grant = links.Validate(token.Count == 1 ? token[0] : null, id);
            if (grant is null)
            {
                await rejectionDelay;
                return Unavailable();
            }

            var tenant = grant.Tenant;
            var detail = await reader.FindDetailAsync(tenant, id, ct);
            if (detail is null && !isPrimary || detail is not null && (detail.Id != id || detail.Currency != "BRL"))
                return Unavailable();

            var isRejected = detail is null && rejections is not null && await rejections.ContainsAsync(tenant, id, ct);
            PaymentAttempt? attempt = null;
            if (detail?.State == PaymentState.Pending &&
                await attempts.LoadAsync(tenant, id, ct) is { Payment: { State: PaymentState.Pending } order } snapshot &&
                order.Id == id && order.TenantId == tenant && order.Amount.Currency == detail.Currency &&
                order.Amount.AmountMinor == detail.AmountMinor)
                attempt = snapshot.Attempt;

            var pix = attempt?.Reference?.Value;
            var proof = simulator is not null && Guid.TryParseExact(pix, "N", out _) ? links.FormProof(grant, pix!) : null;
            if (HttpMethods.IsPost(request.Method))
            {
                if (simulator is null || attempt is null || proof is null)
                    return Results.NotFound();
                if (request.ContentLength is not (> 0 and <= 512) ||
                    !request.HasFormContentType || request.Headers["Sec-Fetch-Site"] == "cross-site")
                    return Results.BadRequest();
                var form = await request.ReadFormAsync(ct);
                if (!CheckoutLinks.IsMatch(form["__RequestVerificationToken"].ToString(), proof))
                    return Results.BadRequest();
                await simulator.ConfirmAsync(tenant, attempt, ct);
                http.Response.Headers.Location = $"/checkout/{id:D}?t={token}";
                return Results.StatusCode(StatusCodes.Status303SeeOther);
            }

            var amount = detail is null ? null :
                "R$ " + (detail.AmountMinor / 100m).ToString("N2", CultureInfo.GetCultureInfo("pt-BR"));
            var seconds = grant.Expiry - clock.GetUtcNow().ToUnixTimeSeconds();
            var merchant = merchantName ?? "Loja " + ShortCode(tenant.Value);
            var code = pix is null || detail is null ? pix : payloads.Build(pix, detail.AmountMinor, merchant, id);
            var view = new CheckoutView(merchant, detail?.MerchantReference, amount,
                detail?.State ?? PaymentState.Created, code, code is null ? null : qr?.Encode(code),
                Math.Max(1, (seconds + 59) / 60), ShortCode(id), proof, isRejected);
            return new RazorComponentResult<Checkout>(new { View = view });
        }
    }

    private static IResult Unavailable() => new RazorComponentResult<Checkout>(new { View = CheckoutView.Unavailable })
        { StatusCode = StatusCodes.Status404NotFound };

    private static string ShortCode(Guid value) => Convert.ToHexString(SHA256.HashData(value.ToByteArray())[..5]);
}
