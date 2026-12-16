using System.Text;
using System.Text.Json;
using Triway.Pay.App;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class ApiContractParserTests
{
    [Fact]
    public void ReadsMetadataAndSortsOnlyOperationsByPathThenMethod()
    {
        var contract = ApiContractParser.Parse("""
            {
              "info": { "title": "Teste", "version": "v2" },
              "paths": {
                "/z": { "delete": { "summary": "Excluir" } },
                "/a": {
                  "parameters": [],
                  "post": { "summary": "Criar", "x-required-scope": "test:write" },
                  "get": { "summary": "Listar" }
                }
              }
            }
            """u8.ToArray());

        Assert.Equal("Teste", contract.Title);
        Assert.Equal("v2", contract.Version);
        Assert.Equal(new[]
        {
            new ApiOperation("GET", "/a", "Listar", null),
            new ApiOperation("POST", "/a", "Criar", "test:write"),
            new ApiOperation("DELETE", "/z", "Excluir", null)
        }, contract.Operations);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("""{"info":{"title":"A","version":"v1"},"paths":[]}""")]
    public void InvalidInputRaisesJsonError(string input) =>
        Assert.ThrowsAny<JsonException>(() => ApiContractParser.Parse(Encoding.UTF8.GetBytes(input)));
}
