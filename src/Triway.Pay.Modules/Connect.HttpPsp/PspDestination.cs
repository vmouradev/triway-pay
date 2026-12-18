using System.Net;
using System.Net.Sockets;

namespace Triway.Pay.Modules.Connect.HttpPsp;

internal static class PspDestination
{
    internal delegate Task<IPAddress[]> Resolver(string host, CancellationToken cancellationToken);

    internal static async Task<IPAddress[]> ApprovedAsync(string host, bool isLoopbackOnly, Resolver resolve,
        CancellationToken cancellationToken)
    {
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await resolve(host, cancellationToken);
        var isApproved = addresses.Length > 0 && addresses.All(address =>
            isLoopbackOnly ? IPAddress.IsLoopback(address) : !HttpPspSettings.IsInternal(address));
        return isApproved ? addresses : throw new HttpRequestException("Destino do PSP não aprovado.");
    }

    internal static async ValueTask<Stream> ConnectAsync(string host, int port, bool isLoopbackOnly, Resolver resolve,
        CancellationToken cancellationToken)
    {
        var addresses = await ApprovedAsync(host, isLoopbackOnly, resolve, cancellationToken);
        Exception? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception failure) when (failure is SocketException)
            {
                socket.Dispose();
                last = failure;
            }
        }

        throw new HttpRequestException("Falha ao conectar ao PSP.", last);
    }
}
