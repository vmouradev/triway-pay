using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Triway.Pay.LocalPsp;

public static class Simulator
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        var config = builder.Configuration;
        var url = config["urls"] ?? "http://127.0.0.1:5081";
        if (!builder.Environment.IsDevelopment() ||
            !Regex.IsMatch(url, @"\Ahttp://127\.0\.0\.1:[0-9]{1,5}/?\z") ||
            !Uri.TryCreate(url, UriKind.Absolute, out var endpoint) ||
            config.GetSection("Kestrel:Endpoints").Exists() ||
            config["HTTP_PORTS"] != null || config["HTTPS_PORTS"] != null)
            throw new InvalidOperationException("LocalPsp exige Development e uma porta em 127.0.0.1.");

        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
            options.Listen(IPAddress.Loopback, endpoint.Port);
            options.Limits.MaxRequestBodySize = 4096;
        });
        builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            options.SerializerOptions.AllowDuplicateProperties = false;
            options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
        });

        var token = config["Psp:LocalPsp:Token"];
        if (string.IsNullOrWhiteSpace(token))
        {
            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            Console.Error.WriteLine("Token efêmero gerado. Configure o mesmo token de teste nos dois processos para conectar.");
        }
        var expected = Encoding.UTF8.GetBytes("Bearer " + token);
        WebhookSender? sender = null;
        if (!string.IsNullOrEmpty(config["Webhook:Url"]))
        {
            sender = new WebhookSender(config["Webhook:Url"]!, config["Webhook:Secret"], config.GetValue<bool>("Webhook:Duplicate"));
            builder.Services.AddHostedService(_ => sender);
        }
        var accounts = new ConcurrentDictionary<Guid, Account>();
        builder.Services.AddSingleton(accounts);
        var app = builder.Build();
        app.UseStatusCodePages(ctx => ctx.HttpContext.Response.WriteAsJsonAsync(new { error = "invalid_request" }));
        app.Use(async (context, next) =>
        {
            var headers = context.Request.Headers;
            if (!CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(headers.Authorization.ToString())))
            {
                await Error(401, "unauthorized").ExecuteAsync(context);
                return;
            }
            Guid account = default;
            if (headers.TryGetValue("X-Local-Account", out var scope) && !Guid.TryParseExact(scope, "N", out account))
            {
                await Error(400, "invalid_account").ExecuteAsync(context);
                return;
            }
            context.Items[typeof(Account)] = accounts.GetOrAdd(account, _ => new Account(account, sender));
            await next(context);
        });

        app.MapPost("/v1/payments", (HttpContext ctx, Payment body) =>
            Current(ctx).Submit(ctx.Request.Headers["Idempotency-Key"], body, null));
        app.MapPost("/v1/payments/{id}/refunds", (HttpContext ctx, string id, Refund body) =>
            Current(ctx).Submit(ctx.Request.Headers["Idempotency-Key"],
                new Payment(body.AmountMinor, "BRL", body.ExternalReference), id));
        app.MapGet("/v1/payments", (HttpContext ctx, string externalReference) =>
            Current(ctx).Find(externalReference, byId: false));
        app.MapGet("/v1/payments/{id}", (HttpContext ctx, string id) => Current(ctx).Find(id, byId: true));
        app.MapPost("/sandbox/payments/{id}/confirm", (HttpContext ctx, string id) => Current(ctx).Confirm(id));
        return app;
    }

    private static Account Current(HttpContext ctx) => (Account)ctx.Items[typeof(Account)]!;
    internal static IResult Error(int code, string error) => Results.Json(new { error }, statusCode: code);
}

internal record Payment(long AmountMinor, string Currency, string ExternalReference);
internal record Refund(long AmountMinor, string ExternalReference);
