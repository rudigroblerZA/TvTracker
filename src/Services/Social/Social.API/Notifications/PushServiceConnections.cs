using System.Net;
using System.Net.Sockets;

namespace Social.API.Notifications;

/// <summary>
/// Connections to browsers' push services. The address is the browser's word (<see cref="WebPushOptions.IsPushService"/>
/// checks how it is written), and a public name can still lead to a machine inside the deployment, so where it leads is
/// checked as the connection is made: the very address checked is the one connected to.
/// </summary>
public static class PushServiceConnections
{
    /// <summary>
    /// Follows no redirect (push services send none), and connects to public addresses only. Through an outgoing HTTP proxy
    /// (<c>HTTPS_PROXY</c>) the proxy looks the name up, so what it may reach is the proxy's to say.
    /// </summary>
    public static SocketsHttpHandler CreateHandler() => new() { AllowAutoRedirect = false, ConnectCallback = ConnectAsync };

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var (host, port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
        var addresses = await Dns.GetHostAddressesAsync(host, ct);
        // A CONNECT is the request to the proxy itself, which the deployment chose.
        if (context.InitialRequestMessage.Method != HttpMethod.Connect)
        {
            addresses = [.. addresses.Where(IsPublic)];
        }
        if (addresses.Length == 0)
        {
            throw new HttpRequestException($"{host} isn't at a public address.");
        }
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static readonly IPNetwork[] NotPublic =
    [
        // "This network", private, carrier-grade NAT, loopback, link-local (cloud metadata), protocol assignments,
        // benchmarking, multicast and reserved.
        .. new[]
        {
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24",
            "192.168.0.0/16", "198.18.0.0/15", "224.0.0.0/3"
        }.Select(IPNetwork.Parse),
        // Teredo and 6to4, which carry an IPv4 address.
        IPNetwork.Parse("2001::/32"), IPNetwork.Parse("2002::/16")
    ];

    // The only IPv6 addresses given out on the internet.
    private static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");

    // An IPv4 address as a network with IPv6 only writes it (NAT64): its last four bytes.
    private static readonly IPNetwork Nat64 = IPNetwork.Parse("64:ff9b::/96");

    /// <summary>
    /// Whether an address is on the internet, and not on this machine or its network.
    /// </summary>
    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        else if (Nat64.Contains(address))
        {
            address = new IPAddress(address.GetAddressBytes().AsSpan(12));
        }
        return (address.AddressFamily == AddressFamily.InterNetwork || GlobalV6.Contains(address)) && !NotPublic.Any(n => n.Contains(address));
    }
}
