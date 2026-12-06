using System.Net;
using System.Net.Sockets;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>Resolves the provider host and refuses to connect to private ranges, so DNS names cannot reach internal machines.</summary>
public static class PrivateNetworkConnectGuard
{
    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken) =>
        await ConnectAsync(context, Dns.GetHostAddressesAsync, cancellationToken).ConfigureAwait(false);

    internal static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = await resolve(host, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(AiProviderCatalog.IsBlockedAddress))
        {
            throw new HttpRequestException("Provider host resolves to a loopback, link-local, or private network address.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
