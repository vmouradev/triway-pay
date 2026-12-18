using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Triway.Pay.Host;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class CheckoutPixPayloadTests
{
    private const string OfficialExample =
        "00020126580014br.gov.bcb.pix0136123e4567-e12b-12d1-a456-4266554400005204000053039865802BR5913Fulano de Tal6008BRASILIA62070503***6304";

    [Fact]
    public void CrcMatchesTheOfficialCentralBankExample() =>
        Assert.Equal(0x1D3D, SimulatedPixPayload.Crc16(OfficialExample));

    [Fact]
    public void SimulatedPayloadIsAWellFormedBrCodeWithAValidChecksumAndAnUnresolvableKey()
    {
        var id = Guid.NewGuid();

        var code = new SimulatedPixPayload().Build("ignored", 1202, "Loja Demonstração & Cia", id);

        Assert.StartsWith("000201", code);
        Assert.Contains("br.gov.bcb.pix", code);
        Assert.Contains("simulado@triway.invalid", code);
        Assert.Contains("540512.02", code);
        Assert.Contains("5921LOJA DEMONSTRACAO CIA", code);
        Assert.Contains(id.ToString("N")[..25], code);
        Assert.Equal(Convert.ToInt32(code[^4..], 16), SimulatedPixPayload.Crc16(code[..^4]));
        Assert.DoesNotContain("ignored", code);
    }

    [Fact]
    public void ReferencePayloadPassesTheProviderValueThrough() =>
        Assert.Equal("psp-code", new ReferencePixPayload().Build("psp-code", 100, "x", Guid.NewGuid()));

    [Theory]
    [InlineData("Production", "Fake", "Simulated")]
    [InlineData("Development", "Fake", "Other")]
    [InlineData("Development", "Fake", null, "")]
    [InlineData("Development", "Fake", null, "   ")]
    public void InvalidPayloadOrMerchantConfigurationRefusesToStart(string environment, string mode, string? payload,
        string? merchant = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Configuration["Checkout:Enabled"] = "true";
        builder.Configuration["Checkout:PublicBaseUrl"] = "http://127.0.0.1:5090";
        builder.Configuration["Checkout:SigningKey"] = Convert.ToBase64String(new byte[32]);
        builder.Configuration["Psp:Mode"] = mode;
        builder.Configuration["Checkout:PixPayload"] = payload;
        builder.Configuration["Checkout:MerchantName"] = merchant;

        Assert.Throws<HostConfigurationException>(() => CheckoutComposition.AddServices(builder));
    }

    [Fact]
    public void SimulatedIsTheDefaultOnlyInDevelopmentWithTheFakePsp()
    {
        var development = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        Configure(development, "Fake");
        CheckoutComposition.AddServices(development);
        Assert.IsType<SimulatedPixPayload>(development.Services.BuildServiceProvider().GetRequiredService<ICheckoutPixPayload>());

        var other = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        Configure(other, "Http");
        CheckoutComposition.AddServices(other);
        Assert.IsType<ReferencePixPayload>(other.Services.BuildServiceProvider().GetRequiredService<ICheckoutPixPayload>());
    }

    private static void Configure(WebApplicationBuilder builder, string mode)
    {
        builder.Configuration["Checkout:Enabled"] = "true";
        builder.Configuration["Checkout:PublicBaseUrl"] = "http://127.0.0.1:5090";
        builder.Configuration["Checkout:SigningKey"] = Convert.ToBase64String(new byte[32]);
        builder.Configuration["Psp:Mode"] = mode;
    }
}
