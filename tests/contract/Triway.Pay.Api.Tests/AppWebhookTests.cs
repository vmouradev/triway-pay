using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.App;
using Triway.Pay.Host;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Api.Tests;

public sealed class AppWebhookTests
{
    private readonly Guid tenant = Guid.NewGuid();
    private readonly Guid endpoint = Guid.NewGuid();
    private readonly Guid foreign = Guid.NewGuid();

    [Theory]
    [InlineData(UserRole.Admin, false, true)]
    [InlineData(UserRole.Admin, true, false)]
    [InlineData(UserRole.Operator, false, false)]
    [InlineData(UserRole.Viewer, false, false)]
    public void ButtonRequiresDisabledEndpointAndWriteScope(UserRole role, bool enabled, bool visible)
    {
        var view = new EndpointView(endpoint, "", "", enabled, null, "");
        Assert.Equal(visible, view.CanEnable(Principal(role)));
    }

    [Theory]
    [InlineData(UserRole.Viewer)]
    [InlineData(UserRole.Operator)]
    public async Task DirectPostRequiresWriteScope(UserRole role)
    {
        var admin = new Administration(tenant, endpoint);
        var response = await Post(admin, role, endpoint);
        Assert.Equal(403, response.StatusCode);
        Assert.Equal(0, admin.Calls);
    }

    [Fact]
    public async Task MissingTokenRejectsBeforeWrite()
    {
        var admin = new Administration(tenant, endpoint);
        Assert.Equal(400, (await Post(admin, UserRole.Admin, endpoint, false)).StatusCode);
        Assert.Equal(0, admin.Calls);
    }

    [Fact]
    public async Task AdminCanRepeatAndCannotOverrideSessionTenant()
    {
        var admin = new Administration(tenant, endpoint);
        for (var i = 0; i < 2; i++)
        {
            var response = await Post(admin, UserRole.Admin, endpoint);
            Assert.Equal(302, response.StatusCode);
            Assert.Equal($"/app/webhooks/{endpoint}?enable=ok", response.Headers.Location.ToString());
        }
        Assert.Equal(2, admin.Calls);
    }

    [Fact]
    public async Task ForeignAndUnknownAreBothMissing()
    {
        var admin = new Administration(foreign, endpoint);
        Assert.Equal(404, (await Post(admin, UserRole.Admin, endpoint)).StatusCode);
        Assert.Equal(404, (await Post(admin, UserRole.Admin, Guid.NewGuid())).StatusCode);
        Assert.Equal(2, admin.Calls);
    }

    [Fact]
    public async Task FailureRedirectContainsOnlyGenericCode()
    {
        var admin = new Administration(tenant, endpoint) { Fail = true };
        var response = await Post(admin, UserRole.Admin, endpoint);
        Assert.Equal(302, response.StatusCode);
        Assert.Equal($"/app/webhooks/{endpoint}?enable=error", response.Headers.Location.ToString());
    }

    private ClaimsPrincipal Principal(UserRole role)
    {
        var user = new UserIdentity(new(tenant), Guid.NewGuid(), [role]);
        var identity = new ClaimsIdentity("AppCookie");
        identity.AddClaim(new(ClaimTypes.NameIdentifier, user.UserId.ToString()));
        identity.AddClaim(new("tenant_id", tenant.ToString()));
        foreach (var scope in user.ScopesFor(null))
            identity.AddClaim(new("scope", scope));
        return new(identity);
    }

    private async Task<HttpResponse> Post(Administration admin, UserRole role, Guid id, bool token = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAntiforgery();
        builder.Services.AddSingleton<IWebhookAdministration>(admin);
        builder.Services.AddAuthentication().AddCookie("AppCookie", options =>
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = 403;
                return Task.CompletedTask;
            });
        builder.Services.AddAuthorizationBuilder().AddPolicy(AppNavigation.User, policy =>
            policy.AddAuthenticationSchemes("AppCookie").RequireAuthenticatedUser().RequireClaim("tenant_id"));
        await using var app = builder.Build();
        app.UseRouting();
        app.UseAuthorization();
        app.UseAntiforgery();
        AppWebhookRoutes.Map(app);
        app.UseEndpoints(_ => { });

        DefaultHttpContext Context(IServiceProvider services)
        {
            var http = new DefaultHttpContext { RequestServices = services };
            http.Request.Scheme = "https";
            http.Request.Host = new("localhost");
            return http;
        }

        using var first = app.Services.CreateScope();
        var get = Context(first.ServiceProvider);
        get.User = Principal(role);
        await get.SignInAsync("AppCookie", get.User);
        var csrf = first.ServiceProvider.GetRequiredService<IAntiforgery>().GetAndStoreTokens(get);
        using var second = app.Services.CreateScope();
        var post = Context(second.ServiceProvider);
        post.Request.Method = "POST";
        post.Request.Path = $"/app/webhooks/{id}/enable";
        post.Request.QueryString = new($"?tenant_id={foreign}");
        post.Request.Headers.Cookie = string.Join("; ", get.Response.Headers.SetCookie.Select(x => x!.Split(';')[0]));
        var fields = new Dictionary<string, string> { ["tenant_id"] = foreign.ToString() };
        if (token)
            fields[csrf.FormFieldName] = csrf.RequestToken!;
        using var form = new FormUrlEncodedContent(fields);
        post.Request.ContentType = "application/x-www-form-urlencoded";
        post.Request.Body = await form.ReadAsStreamAsync();
        post.Request.ContentLength = post.Request.Body.Length;
        await ((IApplicationBuilder)app).Build()(post);
        return post.Response;
    }

    private sealed class Administration(Guid owner, Guid endpoint) : IWebhookAdministration
    {
        public int Calls { get; private set; }
        public bool Fail { get; init; }
        public Task<EnableEndpointResult> EnableAsync(Guid tenant, Guid id, CancellationToken ct)
        {
            Calls++;
            if (Fail)
                throw new InvalidOperationException("internal");
            return Task.FromResult(tenant == owner && id == endpoint
                ? EnableEndpointResult.Enabled(new(id, "https://example.test", [], true, null, null))
                : EnableEndpointResult.NotFound);
        }

        public bool CanIssueSecrets => false;
        public Task<IReadOnlyList<EndpointSummary>> ListAsync(Guid tenant, CancellationToken ct) => throw new NotSupportedException();
        public Task<EndpointSummary?> FindAsync(Guid tenant, Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<CreateEndpointResult> CreateAsync(Guid tenant, string? url, string[]? events, CancellationToken ct) => throw new NotSupportedException();
        public Task<RotateSecretResult> RotateAsync(Guid tenant, Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<RetireSecretOutcome> RetireAsync(Guid tenant, Guid id, string key, RetirementRequest mode, CancellationToken ct) => throw new NotSupportedException();
    }
}
