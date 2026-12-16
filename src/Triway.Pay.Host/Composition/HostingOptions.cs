using System.Globalization;
using System.Net;
using IPNetwork = System.Net.IPNetwork;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Triway.Pay.Host;

/// <summary>Operação do Host (ADR-032). Mensagens de erro citam só a chave, nunca o valor recebido.</summary>
internal sealed record HostingOptions(IReadOnlyList<IPNetwork> TrustedProxies, int ForwardLimit, bool RequireHttps,
    TimeSpan Shutdown, TimeSpan ReadinessCache)
{
    private const int MaxProxies = 100;

    public static HostingOptions Read(IConfiguration configuration)
    {
        static int Bounded(IConfiguration configuration, string key, int fallback, int min, int max)
        {
            if (configuration[key] is not { } value)
                return fallback;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
                number < min || number > max)
                throw new HostConfigurationException($"Defina {key} como inteiro entre {min} e {max}.");
            return number;
        }

        var requireHttps = false;
        if (configuration["Hosting:RequireHttps"] is { } flag && !bool.TryParse(flag, out requireHttps))
            throw new HostConfigurationException("Defina Hosting:RequireHttps como true ou false.");

        var allowWide = false;
        if (configuration["Hosting:AllowWideTrustedProxies"] is { } wide && !bool.TryParse(wide, out allowWide))
            throw new HostConfigurationException("Defina Hosting:AllowWideTrustedProxies como true ou false.");

        return new(ReadProxies(configuration, allowWide), Bounded(configuration, "Hosting:ForwardLimit", 1, 1, 5), requireHttps,
            TimeSpan.FromSeconds(Bounded(configuration, "Hosting:ShutdownSeconds", 30, 5, 120)),
            TimeSpan.FromSeconds(Bounded(configuration, "Hosting:ReadinessCacheSeconds", 3, 0, 30)));
    }

    // Aceita lista indexada (Hosting:TrustedProxies:0) ou uma string separada por vírgulas (variável de ambiente).
    private static List<IPNetwork> ReadProxies(IConfiguration configuration, bool allowWide)
    {
        var section = configuration.GetSection("Hosting:TrustedProxies");
        var entries = section.Value is { } single
            ? single.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : section.GetChildren().Select(child => child.Value ?? "").ToArray();
        if (entries.Length > MaxProxies)
            throw new HostConfigurationException($"Hosting:TrustedProxies aceita no máximo {MaxProxies} entradas.");

        var networks = new List<IPNetwork>();
        foreach (var entry in entries)
        {
            var text = entry.Trim();
            if (!text.Contains('/') && IPAddress.TryParse(text, out var address))
                text += address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? "/32" : "/128";
            if (!IPNetwork.TryParse(text, out var network))
                throw new HostConfigurationException("Hosting:TrustedProxies contém entrada inválida (use IP ou CIDR).");
            // /0 entrega a partição do rate limit a quem controla o cabeçalho; redes largas exigem aceite explícito.
            var minimum = network.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 8 : 32;
            if (network.PrefixLength == 0 || (network.PrefixLength < minimum && !allowWide))
                throw new HostConfigurationException(
                    "Hosting:TrustedProxies contém rede ampla demais (veja Hosting:AllowWideTrustedProxies).");
            networks.Add(network);
        }
        return networks;
    }

    /// <summary>Sem proxies listados, X-Forwarded-* é ignorado e o IP de partição é o da conexão.</summary>
    public void UseForwardedHeaders(WebApplication app)
    {
        if (TrustedProxies.Count == 0)
            return;
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = ForwardLimit
        };
        // O padrão confia em loopback; a lista configurada o substitui por completo.
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        foreach (var network in TrustedProxies)
            options.KnownIPNetworks.Add(network);
        app.UseForwardedHeaders(options);
    }

    /// <summary>HSTS só fora de Development e com Hosting:RequireHttps; por padrão o TLS termina no proxy.</summary>
    public void UseHsts(WebApplication app)
    {
        if (RequireHttps && !app.Environment.IsDevelopment())
            app.UseHsts();
    }
}
