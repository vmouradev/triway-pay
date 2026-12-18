using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Api.Tests;

public sealed class OpenApiContractTests
{
    [Fact]
    public void CredentialRoutesDocumentScopeOneTimeSecretAndGraceBounds()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Triway.Pay.sln")))
            root = root.Parent;
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root!.FullName, "docs/api/openapi.json")));
        var paths = document.RootElement.GetProperty("paths");
        foreach (var route in new[] { "/v1/credentials", "/v1/credentials/{clientId}/rotate", "/v1/credentials/{clientId}/revoke" })
            Assert.Equal(Scopes.CredentialsManage, paths.GetProperty(route).GetProperty("post")
                .GetProperty("x-required-scope").GetString());
        var rotate = paths.GetProperty("/v1/credentials/{clientId}/rotate").GetProperty("post");
        var grace = rotate.GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
            .GetProperty("schema").GetProperty("properties").GetProperty("graceHours");
        Assert.Equal((0, 168, 24), (grace.GetProperty("minimum").GetInt32(), grace.GetProperty("maximum").GetInt32(),
            grace.GetProperty("default").GetInt32()));
        Assert.Equal(["200", "400", "401", "403", "404", "409", "413", "422", "429", "500"],
            rotate.GetProperty("responses").EnumerateObject().Select(r => r.Name).Order());
        foreach (var (route, status) in new[] { ("/v1/credentials", "201"), ("/v1/credentials/{clientId}/rotate", "200") })
            Assert.True(paths.GetProperty(route).GetProperty("post").GetProperty("responses").GetProperty(status)
                .GetProperty("headers").GetProperty("Cache-Control").GetProperty("required").GetBoolean());
        Assert.True(paths.GetProperty("/v1/credentials/{clientId}/revoke").GetProperty("post")
            .GetProperty("responses").TryGetProperty("204", out _));
    }

    [Fact]
    public async Task OpenApiMatchesMappedOperationsAndPolicies()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(new PlatformTenant(Guid.NewGuid()));
        builder.Services.AddScoped<ICredentialAuthenticator>(_ => throw new InvalidOperationException());
        builder.Services.AddTriwayPayApi();
        await using var app = builder.Build();
        app.MapTriwayPayApi();
        await app.StartAsync();

        var mapped = new Dictionary<string, string>();
        var source = app.Services.GetRequiredService<EndpointDataSource>();
        foreach (var endpoint in source.Endpoints.OfType<RouteEndpoint>())
        {
            var path = endpoint.RoutePattern.RawText!.Replace(":guid}", "}").TrimEnd('/');
            var policy = Assert.Single(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy;
            Assert.False(string.IsNullOrWhiteSpace(policy));
            foreach (var method in endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods)
                mapped.Add($"{method.ToLowerInvariant()} {path}", policy);
        }
        Assert.NotEmpty(mapped);

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Triway.Pay.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root.FullName, "docs/api/openapi.json")));
        var contract = document.RootElement;
        Assert.StartsWith("3.1.", contract.GetProperty("openapi").GetString());
        foreach (var path in contract.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                if (operation.Name is "parameters" or "summary" or "description" or "servers")
                    continue;
                var key = $"{operation.Name} {path.Name}";
                Assert.True(mapped.Remove(key, out var scope), $"Unmapped or duplicate operation: {key}");
                Assert.True(operation.Value.GetProperty("responses").TryGetProperty("429", out _), key);
                Assert.Equal(scope, operation.Value.GetProperty("x-required-scope").GetString());
            }
        }
        Assert.Empty(mapped);
        var paths = contract.GetProperty("paths");
        foreach (var route in new[] { "/v1/ledger/journals", "/v1/ledger/journals/{journalId}" })
            Assert.Equal(Scopes.LedgerRead, paths.GetProperty(route).GetProperty("get").GetProperty("x-required-scope").GetString());
        var accepted = paths.GetProperty("/v1/payments").GetProperty("post").GetProperty("responses")
            .GetProperty("202").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        Assert.Equal("uri", accepted.GetProperty("properties").GetProperty("checkoutUrl").GetProperty("format").GetString());
        Assert.False(accepted.TryGetProperty("required", out _));
        var current = paths.GetProperty("/v1/payments/{id}").GetProperty("get").GetProperty("responses")
            .GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        Assert.DoesNotContain("checkoutUrl", current.GetRawText());
        Assert.False(contract.GetProperty("components").GetProperty("schemas").GetProperty("Payment")
            .GetProperty("properties").TryGetProperty("checkoutUrl", out _));
        var import = paths.GetProperty("/v1/reconciliation/imports").GetProperty("post");
        Assert.Equal("reconciliation:write", import.GetProperty("x-required-scope").GetString());
        Assert.Equal(1_048_576, import.GetProperty("requestBody").GetProperty("content")
            .GetProperty("text/csv").GetProperty("schema").GetProperty("maxLength").GetInt32());
        Assert.True(import.GetProperty("responses").TryGetProperty("413", out _));
        Assert.Equal("reconciliation:read", paths.GetProperty("/v1/reconciliation/cases")
            .GetProperty("get").GetProperty("x-required-scope").GetString());
        Assert.Equal("reconciliation:decide", paths.GetProperty("/v1/reconciliation/cases/{id}/decisions")
            .GetProperty("post").GetProperty("x-required-scope").GetString());
        var decisionResponses = paths.GetProperty("/v1/reconciliation/cases/{id}/decisions").GetProperty("post")
            .GetProperty("responses");
        foreach (var code in new[] { "AdjustmentOverLimit", "AdjustmentCurrencyMismatch", "AdjustmentAboveLineAmount", "AdjustmentLineAmountOutOfRange" })
            Assert.Contains(code, decisionResponses.GetProperty("422").GetProperty("description").GetString());
        Assert.Contains("LineAlreadyAdjusted", decisionResponses.GetProperty("409").GetProperty("description").GetString());
        Assert.Contains("Reconciliation:Adjustment:MaxMinor", paths.GetProperty("/v1/reconciliation/cases/{id}/decisions")
            .GetProperty("post").GetProperty("description").GetString());
        var export = paths.GetProperty("/v1/reconciliation/cases/export").GetProperty("get");
        Assert.Equal("reconciliation:read", export.GetProperty("x-required-scope").GetString());
        var responses = export.GetProperty("responses");
        Assert.Equal(["200", "400", "401", "403", "429", "500"], responses.EnumerateObject().Select(r => r.Name).Order());
        Assert.Equal(1, responses.GetProperty("429").GetProperty("headers").GetProperty("Retry-After")
            .GetProperty("schema").GetProperty("minimum").GetInt32());
        var success = responses.GetProperty("200");
        Assert.True(success.GetProperty("content").TryGetProperty("text/csv", out _));
        foreach (var header in new[] { "Content-Disposition", "Cache-Control", "X-Export-Truncated" })
            Assert.True(success.GetProperty("headers").TryGetProperty(header, out _));
        Validate(contract, contract);
    }

    private static void Validate(JsonElement root, JsonElement node, bool example = false)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in node.EnumerateObject())
            {
                if (property.NameEquals("$ref"))
                {
                    var reference = property.Value.GetString();
                    Assert.NotNull(reference);
                    Assert.StartsWith("#/", reference);
                    var target = root;
                    foreach (var part in Uri.UnescapeDataString(reference[2..]).Split('/'))
                        target = target.GetProperty(part.Replace("~1", "/").Replace("~0", "~"));
                    Assert.Equal(JsonValueKind.Object, target.ValueKind);
                }
                Validate(root, property.Value, example || property.Name is "example" or "examples");
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in node.EnumerateArray())
                Validate(root, item, example);
        }
        else if (example && node.ValueKind == JsonValueKind.String)
        {
            var value = node.GetString()!;
            const string secrets = @"(?i)whsec_|tpk_|bearer\s+\S+|sk[_-]|-----BEGIN .*PRIVATE KEY|[A-Za-z0-9_-]{43,}";
            Assert.True(value is "whsec_EXEMPLO" or "tpk_EXEMPLO" || !Regex.IsMatch(value, secrets),
                "Possible credential in OpenAPI example.");
        }
    }
}
