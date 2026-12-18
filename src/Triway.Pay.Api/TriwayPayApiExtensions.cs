using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.SharedKernel;
using IdentityPolicy = Triway.Pay.Modules.Identity.Domain.AuthorizationPolicy;

namespace Triway.Pay.Api;

public static class TriwayPayApiExtensions
{
    private const string CorrelationHeader = "X-Correlation-Id";

    public static IServiceCollection AddTriwayPayApi(this IServiceCollection services)
    {
        services.TryAddScoped<ICredentialAuthenticator, ApiCredentialAuthenticator>();
        services.TryAddSingleton(sp => CredentialOutageCache.From(sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddScoped<IdentityPolicy>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, RateLimitedAuthorizationResultHandler>();
        services.AddSingleton(sp => GeneralRateLimitOptions.Read(sp.GetRequiredService<IConfiguration>()));
        services.AddSingleton(sp => new IpRateGate(GeneralRateLimitPolicy.CreateIpLimiter(
            sp.GetRequiredService<GeneralRateLimitOptions>())));
        services.AddSingleton(sp => GeneralRateLimitPolicy.Create(sp.GetRequiredService<GeneralRateLimitOptions>(),
            sp.GetRequiredService<IpRateGate>().Limiter));
        services.AddOptions<RateLimiterOptions>().Configure<PartitionedRateLimiter<HttpContext>>((options, limiter) =>
        {
            options.GlobalLimiter = limiter;
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, _) => new(GeneralRateLimitPolicy.Reject(context.HttpContext, context.Lease));
        });
        services.AddRateLimiter(options =>
            options.AddPolicy<Guid, ReconciliationExportPolicy>(ReconciliationExportPolicy.Name));
        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, CredentialAuthenticationHandler>(
                CredentialAuthenticationHandler.SchemeName, _ => { });
        services.AddAuthorizationBuilder()
            .AddPolicy(Scopes.OutboxRead, policy => ConfigurePolicy(policy, Scopes.OutboxRead))
            .AddPolicy(Scopes.OutboxWrite, policy => ConfigurePolicy(policy, Scopes.OutboxWrite))
            .AddPolicy(Scopes.PaymentsWrite, policy => ConfigurePolicy(policy, Scopes.PaymentsWrite))
            .AddPolicy(Scopes.LedgerRead, policy => ConfigurePolicy(policy, Scopes.LedgerRead))
            .AddPolicy(Scopes.PaymentsRead, policy => ConfigurePolicy(policy, Scopes.PaymentsRead))
            .AddPolicy(Scopes.ReconciliationRead, policy => ConfigurePolicy(policy, Scopes.ReconciliationRead))
            .AddPolicy(Scopes.ReconciliationWrite, policy => ConfigurePolicy(policy, Scopes.ReconciliationWrite))
            .AddPolicy(Scopes.ReconciliationDecide, policy => ConfigurePolicy(policy, Scopes.ReconciliationDecide))
            .AddPolicy(Scopes.AuditRead, policy => ConfigurePolicy(policy, Scopes.AuditRead))
            .AddPolicy(Scopes.WebhooksRead, policy => ConfigurePolicy(policy, Scopes.WebhooksRead))
            .AddPolicy(Scopes.WebhooksWrite, policy => ConfigurePolicy(policy, Scopes.WebhooksWrite))
            .AddPolicy(Scopes.RefundsWrite, policy => ConfigurePolicy(policy, Scopes.RefundsWrite))
            .AddPolicy(Scopes.CredentialsManage, policy => ConfigurePolicy(policy, Scopes.CredentialsManage));
        return services;
    }

    public static WebApplication MapTriwayPayApi(this WebApplication app)
    {
        CredentialOutageCache.ValidateConfiguration(app.Configuration);
        AdmissionControl.Use(app);
        app.Use(async (context, next) =>
        {
            var values = context.Request.Headers[CorrelationHeader];
            var correlationId = values.Count == 1 && values[0] is { Length: > 0 and <= 64 } supplied &&
                supplied.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
                ? supplied
                : Guid.NewGuid().ToString("N");

            context.Response.OnStarting(() =>
            {
                context.Response.Headers[CorrelationHeader] = correlationId;
                // Applied at response start so it also covers 401, 403 and the 500 that clears the response.
                if (context.Request.Path.StartsWithSegments(AuditEndpoints.Path) ||
                    context.Request.Path.StartsWithSegments(LedgerEndpoints.Path) ||
                    context.Request.Path.StartsWithSegments(CredentialEndpoints.Path) ||
                    context.Request.Path.StartsWithSegments(ReconciliationEndpoints.Path))
                    context.Response.Headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });

            try
            {
                await next(context);
            }
            catch (Exception failure) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
            {
                var isTransient = context.RequestServices.GetService<ITransientFailureDetector>()?.IsTransient(failure) == true;
                app.Logger.LogError("Unexpected payment API error. Correlation ID: {CorrelationId}. Exception type: {ExceptionType}. Transient: {IsTransient}",
                    correlationId, failure.GetType().FullName, isTransient);
                context.Response.Clear();
                if (isTransient)
                    context.Response.Headers.RetryAfter = "1";
                await Results.Problem(statusCode: isTransient ? StatusCodes.Status503ServiceUnavailable
                    : StatusCodes.Status500InternalServerError).ExecuteAsync(context);
            }
        });

        app.UseStatusCodePages(status => Results.Problem(statusCode: status.HttpContext.Response.StatusCode)
            .ExecuteAsync(status.HttpContext));
        app.UseRouting();
        GeneralRateLimitPolicy.UseIpCheck(app);
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        var journals = app.MapGroup(LedgerEndpoints.Path).RequireAuthorization(Scopes.LedgerRead);
        journals.MapGet("", LedgerEndpoints.ListAsync);
        journals.MapGet("/{journalId}", LedgerEndpoints.ReadAsync);

        var payments = app.MapGroup(PaymentEndpoints.Path);
        payments.MapPost("", PaymentEndpoints.CreateAsync).RequireAuthorization(Scopes.PaymentsWrite);
        payments.MapGet("", PaymentEndpoints.ListAsync).RequireAuthorization(Scopes.PaymentsRead);
        payments.MapGet("/{id}", PaymentEndpoints.ReadAsync).RequireAuthorization(Scopes.PaymentsRead);
        payments.MapPost("/{id}/refunds", RefundEndpoints.RequestAsync).RequireAuthorization(Scopes.RefundsWrite);
        app.MapGet($"{RefundEndpoints.Path}/{{id}}", RefundEndpoints.ReadAsync).RequireAuthorization(Scopes.PaymentsRead);


        app.MapGet($"{AuditEndpoints.Path}/{{eventId}}", AuditEndpoints.ProofAsync).RequireAuthorization(Scopes.AuditRead);

        var reconciliation = app.MapGroup(ReconciliationEndpoints.Path);
        reconciliation.MapPost("/imports", ReconciliationEndpoints.ImportAsync).RequireAuthorization(Scopes.ReconciliationWrite);
        reconciliation.MapGet("/cases", ReconciliationEndpoints.ListAsync).RequireAuthorization(Scopes.ReconciliationRead);
        reconciliation.MapGet("/cases/export", ReconciliationEndpoints.ExportAsync)
            .RequireAuthorization(Scopes.ReconciliationRead)
            .RequireRateLimiting(ReconciliationExportPolicy.Name);
        reconciliation.MapPost("/cases/{id:guid}/decisions", ReconciliationEndpoints.DecideAsync)
            .RequireAuthorization(Scopes.ReconciliationDecide);

        var ops = app.MapGroup("/v1/ops/tenants/{tenantId:guid}/outbox");
        if (app.Services.GetService<PlatformTenant>() is null)
        {
            ops.MapGet("/dead", () => Results.NotFound()).ShortCircuit();
            ops.MapPost("/{eventId:guid}/replay", () => Results.NotFound()).ShortCircuit();
        }
        else
        {
            ops.MapGet("/dead", OutboxEndpoints.ListAsync).RequireAuthorization(Scopes.OutboxRead);
            ops.MapPost("/{eventId:guid}/replay", OutboxEndpoints.ReplayAsync).RequireAuthorization(Scopes.OutboxWrite);
        }

        var hooks = app.MapGroup(WebhookEndpoints.Path);
        hooks.MapPost("", WebhookEndpoints.CreateAsync).RequireAuthorization(Scopes.WebhooksWrite);
        hooks.MapGet("", WebhookEndpoints.ListAsync).RequireAuthorization(Scopes.WebhooksRead);
        hooks.MapGet("/{id:guid}", WebhookEndpoints.ReadAsync).RequireAuthorization(Scopes.WebhooksRead);
        hooks.MapPost("/{id:guid}/enable", WebhookEndpoints.EnableAsync).RequireAuthorization(Scopes.WebhooksWrite);
        hooks.MapPost("/{id:guid}/secrets", WebhookEndpoints.RotateAsync).RequireAuthorization(Scopes.WebhooksWrite);
        hooks.MapDelete("/{id:guid}/secrets/{keyId}", WebhookEndpoints.RetireAsync).RequireAuthorization(Scopes.WebhooksWrite);
        hooks.MapGet("/{id:guid}/deliveries", WebhookEndpoints.DeliveriesAsync)
            .RequireAuthorization(Scopes.WebhooksRead);
        hooks.MapPost("/{id:guid}/deliveries/{deliveryId:guid}/redeliver", WebhookEndpoints.RedeliverAsync)
            .RequireAuthorization(Scopes.WebhooksWrite);

        var credentials = app.MapGroup(CredentialEndpoints.Path).RequireAuthorization(Scopes.CredentialsManage);
        credentials.MapPost("", CredentialEndpoints.IssueAsync);
        credentials.MapPost("/{clientId:guid}/rotate", CredentialEndpoints.RotateAsync);
        credentials.MapPost("/{clientId:guid}/revoke", CredentialEndpoints.RevokeAsync);
        return app;
    }

    private static void ConfigurePolicy(Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder policy, string scope)
    {
        policy.AddAuthenticationSchemes(CredentialAuthenticationHandler.SchemeName)
            .RequireAuthenticatedUser()
            .RequireAssertion(authorization =>
            {
                if (authorization.Resource is not HttpContext http ||
                    http.Features.Get<AuthenticatedContext>() is not { } identity)
                    return false;

                var domainPolicy = http.RequestServices.GetRequiredService<IdentityPolicy>();
                return domainPolicy.Authorize(identity.Principal, identity.ApiClient, identity.Tenant, scope,
                    identity.Tenant.Id) == AuthorizationDecision.Allowed;
            });
    }
}
