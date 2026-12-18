using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Triway.Pay.Api;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Host;

internal sealed class CheckoutLinks(string origin, byte[] key, int minutes, TimeProvider clock) : ICheckoutLinks
{
    internal static Func<IServiceProvider, CheckoutLinks> Configure(IConfiguration config, bool isDevelopment)
    {
        byte[] key;
        try
        {
            key = Convert.FromBase64String(config["Checkout:SigningKey"] ?? "");
            if (key.Length < 32)
                throw new FormatException();
        }
        catch (FormatException)
        {
            throw new HostConfigurationException("Defina Checkout:SigningKey em Base64 com pelo menos 32 bytes.");
        }

        if (!int.TryParse(config["Checkout:TokenMinutes"] ?? "60", NumberStyles.None,
                CultureInfo.InvariantCulture, out var minutes) || minutes is < 5 or > 1440)
            throw new HostConfigurationException("Defina Checkout:TokenMinutes entre 5 e 1440.");

        if (!Uri.TryCreate(config["Checkout:PublicBaseUrl"], UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps && !(isDevelopment && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) ||
            uri.AbsolutePath != "/" || uri.Port == 0 || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
            throw new HostConfigurationException("Defina Checkout:PublicBaseUrl como origem HTTPS sem caminho ou credenciais.");
        return services => new CheckoutLinks(uri.GetLeftPart(UriPartial.Authority), key, minutes,
            services.GetRequiredService<TimeProvider>());
    }

    public string Create(TenantId tenant, Guid id)
    {
        var expiry = clock.GetUtcNow().AddMinutes(minutes).ToUnixTimeSeconds();
        Span<byte> payload = stackalloc byte[24];
        tenant.Value.TryWriteBytes(payload, bigEndian: true, out _);
        BinaryPrimitives.WriteInt64BigEndian(payload[16..], expiry);
        return $"{origin}/checkout/{id:D}?t=v1.{Base64Url.EncodeToString(payload)}.{Sign("link", tenant.Value, id, expiry)}";
    }

    internal CheckoutGrant? Validate(string? token, Guid id)
    {
        var value = token is { Length: 79 } ? token : new string('A', 79);
        Span<byte> payload = stackalloc byte[24];
        payload.Clear();
        var isDecoded = Base64Url.DecodeFromChars(value.AsSpan(3, 32), payload, out _, out var bytes) == OperationStatus.Done;
        var tenant = new Guid(payload[..16], bigEndian: true);
        var expiry = BinaryPrimitives.ReadInt64BigEndian(payload[16..]);
        var isValid = IsMatch(value[36..], Sign("link", tenant, id, expiry))
            & value.StartsWith("v1.", StringComparison.Ordinal) & (value[35] == '.') & isDecoded & (bytes == 24)
            & (id != Guid.Empty) & (tenant != Guid.Empty) & (expiry > clock.GetUtcNow().ToUnixTimeSeconds());
        return isValid ? new CheckoutGrant(new TenantId(tenant), id, expiry) : null;
    }

    internal string FormProof(CheckoutGrant grant, string reference) =>
        Sign($"simulate/{reference}", grant.Tenant.Value, grant.Payment, grant.Expiry);

    internal static bool IsMatch(string supplied, string expected) =>
        CryptographicOperations.FixedTimeEquals(MemoryMarshal.AsBytes(supplied.AsSpan()), MemoryMarshal.AsBytes(expected.AsSpan()));

    private string Sign(string purpose, Guid tenant, Guid id, long expiry)
    {
        var input = FormattableString.Invariant($"v1/{purpose}/{tenant:N}/{id:N}/{expiry}");
        return Base64Url.EncodeToString(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(input)));
    }
}

internal sealed record CheckoutGrant(TenantId Tenant, Guid Payment, long Expiry);
