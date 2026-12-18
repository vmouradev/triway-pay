using Microsoft.AspNetCore.Http.HttpResults;
using Triway.Pay.App;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Identity.LocalDev;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.Host;

internal static class AppComposition
{
    private const string Scheme = "AppCookie";
    private const string Policy = AppNavigation.User;
    private const string LocalLogin = "App:LocalDev";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    public static void AddServices(WebApplicationBuilder builder, bool isSeedEnabled = true)
    {
        var services = builder.Services;
        var localLogin = builder.Configuration.GetValue<bool>(LocalLogin);
        if (localLogin)
        {
            if (!builder.Environment.IsDevelopment())
                throw new HostConfigurationException("App:LocalDev requer Development.");
            services.AddSingleton(new LocalAuthenticator(builder.Environment.EnvironmentName));
            services.AddSingleton<DevelopmentUserSeed>();
            if (isSeedEnabled)
                services.AddHostedService<SeedUsers>();
        }

        services.AddSingleton(new AppNavigation(localLogin));
        services.AddRazorComponents();
        services.AddScoped<PaymentViews>();
        services.AddScoped<ReconciliationViews>();
        services.AddScoped<LedgerViews>();
        services.AddScoped<WebhookViews>();
        services.TryAddSingleton<IApiContractSource, EmbeddedApiContractSource>();
        services.AddScoped<DocsViews>();
        services.AddSingleton<IUserDirectory, UserDirectory>();
        services.AddSingleton<IUserAuthenticator, UserAuthenticator>();
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });
        services.AddAuthentication().AddCookie(Scheme, options =>
        {
            options.Cookie.Name = "__Host-App";
            options.Cookie.Path = "/";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.ExpireTimeSpan = Lifetime;
            options.SlidingExpiration = false;
            options.Events.OnValidatePrincipal = ValidateAsync;
            options.Events.OnRedirectToLogin = context =>
            {
                var request = context.Request;
                if (localLogin && request.IsHttps && HttpMethods.IsGet(request.Method) &&
                    request.Path.StartsWithSegments("/app") && AcceptsHtml(request))
                    context.Response.Redirect("/app/login");
                else
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });
        services.AddAuthorizationBuilder()
            .AddPolicy(AppNavigation.Payments, policy => policy.RequireClaim("scope", Scopes.PaymentsRead))
            .AddPolicy(AppNavigation.Reconciliation, policy => policy.RequireClaim("scope", Scopes.ReconciliationRead))
            .AddPolicy(AppNavigation.Ledger, policy => policy.RequireClaim("scope", Scopes.LedgerRead))
            .AddPolicy(AppNavigation.Webhooks, policy => policy.RequireClaim("scope", Scopes.WebhooksRead))
            .AddPolicy(Policy, policy =>
                policy.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser().RequireClaim("tenant_id"));
    }

    public static void UseSecurityHeaders(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var isApp = context.Request.Path.StartsWithSegments("/app");
            var isCheckout = context.Request.Path.StartsWithSegments("/checkout");
            if (isCheckout)
            {
                context.Request.Headers.Remove("Cookie");
                context.Request.Headers.Remove("Authorization");
            }
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.ContentSecurityPolicy = isApp || isCheckout
                    ? "default-src 'none'; script-src 'none'; style-src 'unsafe-inline'; img-src 'self'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'"
                    : "default-src 'none'; frame-ancestors 'none'";
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                if (isCheckout)
                    headers.XFrameOptions = "DENY";
                if (isApp || isCheckout)
                    headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            await next(context);
        });
    }

    public static void Map(WebApplication app)
    {
        app.UseAntiforgery();
        app.MapRazorComponents<Triway.Pay.App.App>().RequireAuthorization(Policy);
        AppWebhookRoutes.Map(app);
        app.MapGet("/app/docs/openapi.json", DownloadContractAsync).RequireAuthorization(Policy);
        app.MapGet("/app/assets/{name}", Asset).AllowAnonymous();

        if (app.Services.GetService<LocalAuthenticator>() is not null)
        {
            app.MapGet("/app/login", LoginPage);
            app.MapPost("/app/login", LoginAsync);
        }
        app.MapGet("/app/logout", Token).RequireAuthorization(Policy);
        app.MapPost("/app/logout", LogoutAsync).RequireAuthorization(Policy);
    }

    // Marca do app: lista fixa de PNG embutidos no assembly (sem leitura de disco nem caminho vindo do cliente).
    // Anonima porque a tela de login a usa; a CSP do app libera imagem apenas da propria origem.
    private static readonly HashSet<string> Assets = new(StringComparer.Ordinal) { "triway-pay-logo.png", "triway-pay-mark.png" };

    private static IResult Asset(string name) =>
        Assets.Contains(name) && typeof(Triway.Pay.App.App).Assembly.GetManifestResourceStream($"Triway.Pay.App.Assets.{name}") is { } stream
            ? Results.Stream(stream, "image/png")
            : Results.NotFound();

    private static async Task<IResult> DownloadContractAsync(HttpContext context, DocsViews views) =>
        await views.LoadAsync(context) is { } docs
            ? Results.File(docs.Bytes, "application/json", "openapi.json")
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    private static bool AcceptsHtml(HttpRequest request) =>
        request.GetTypedHeaders().Accept?.Any(value => value.MediaType == "text/html" && value.Quality != 0) == true;

    private static IResult LoginPage(HttpContext context, IAntiforgery csrf)
    {
        if (!AcceptsHtml(context.Request))
            return Token(context, csrf);
        if (!context.Request.IsHttps)
            return Results.BadRequest();
        return new RazorComponentResult<Login>(new { Token = csrf.GetAndStoreTokens(context).RequestToken });
    }

    private static IResult Token(HttpContext context, IAntiforgery csrf) =>
        context.Request.IsHttps
            ? Results.Text(csrf.GetAndStoreTokens(context).RequestToken)
            : Results.BadRequest();

    private static async Task<IResult> LoginAsync(HttpContext context, IAntiforgery csrf,
        LocalAuthenticator local, IUserAuthenticator users)
    {
        var request = context.Request;
        if (!request.IsHttps || !await csrf.IsRequestValidAsync(context))
            return Results.BadRequest();

        var origin = new Uri($"{request.Scheme}://{request.Host.ToUriComponent()}");
        var subject = local.Authenticate(origin, context.Connection.RemoteIpAddress);
        if (subject is null)
            return Results.Unauthorized();

        var result = await users.ResolveAsync(LocalAuthenticator.Issuer, subject, context.RequestAborted);
        var bound = result.RequireBinding(new(LocalAuthenticator.Tenant), LocalAuthenticator.User);
        return bound.User switch
        {
            null => Results.Unauthorized(),
            UserIdentity user => await SignInAsync(context, user, subject)
        };
    }

    private static async Task<IResult> SignInAsync(HttpContext context, UserIdentity user, string subject)
    {
        await context.SignInAsync(Scheme, PrincipalFor(context, user, LocalAuthenticator.Issuer, subject));
        return context.Request.HasFormContentType ? Results.Redirect("/app/payments") : Results.NoContent();
    }

    private static async Task<IResult> LogoutAsync(HttpContext context, IAntiforgery csrf)
    {
        if (!context.Request.IsHttps || !await csrf.IsRequestValidAsync(context))
            return Results.BadRequest();
        await context.SignOutAsync(Scheme);
        if (context.Request.HasFormContentType && context.RequestServices.GetService<LocalAuthenticator>() is not null)
            return Results.Redirect("/app/login");
        return Results.NoContent();
    }

    private static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var previous = context.Principal;
        if (previous?.FindFirst("iss")?.Value is not { } issuer ||
            previous.FindFirst("sub")?.Value is not { } subject ||
            !Guid.TryParse(previous.FindFirst("tenant_id")?.Value, out var tenant) ||
            !Guid.TryParse(previous.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
        {
            context.RejectPrincipal();
            return;
        }

        var http = context.HttpContext;
        var users = http.RequestServices.GetRequiredService<IUserAuthenticator>();
        UserResolution result;
        try
        {
            result = await users.ResolveAsync(issuer, subject, http.RequestAborted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Fail closed: if the directory is unavailable the session is not trusted.
            context.RejectPrincipal();
            return;
        }
        if (result.RequireBinding(new(tenant), userId).User is not { } user)
        {
            context.RejectPrincipal();
            return;
        }
        context.ReplacePrincipal(PrincipalFor(http, user, issuer, subject));
    }

    private static ClaimsPrincipal PrincipalFor(HttpContext context, UserIdentity user, string issuer, string subject)
    {
        var platform = context.RequestServices.GetService<PlatformTenant>();
        var identity = new ClaimsIdentity(Scheme);
        identity.AddClaim(new("iss", issuer));
        identity.AddClaim(new("sub", subject));
        identity.AddClaim(new(ClaimTypes.NameIdentifier, user.UserId.ToString()));
        identity.AddClaim(new("tenant_id", user.TenantId.Value.ToString()));
        foreach (var scope in user.ScopesFor(platform))
            identity.AddClaim(new("scope", scope));
        return new(identity);
    }

    private sealed class SeedUsers(DevelopmentUserSeed seed) : IHostedService
    {
        public Task StartAsync(CancellationToken ct) => seed.SeedAsync(LocalAuthenticator.Issuer,
            LocalAuthenticator.Subject, LocalAuthenticator.Tenant, LocalAuthenticator.User, ct);

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
