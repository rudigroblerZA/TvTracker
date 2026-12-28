using System.Net;
using System.Net.Sockets;
using Identity.Data;

namespace Identity.API.Services;

/// <summary>
/// What became of fetching a picture: the picture and its kind, or what to tell the person who gave the address.
/// </summary>
public sealed record FetchedAvatar(byte[]? Bytes, string? ContentType, string? Problem);

/// <summary>
/// Fetches the picture at an address a member gave, once, so that it is kept and served here like an uploaded one:
/// nobody else's browser or phone is ever sent to that site, which would learn who looked and when. The address is
/// the member's to choose, so the fetch trusts nothing about it:
/// <list type="bullet">
/// <item>https only, the redirects (a few at most) included;</item>
/// <item>only to public addresses: <see cref="ConnectAsync"/> looks the host up itself and refuses this machine, private
/// networks and link-local addresses (a cloud's metadata service among them) for every connection, a redirect's too;</item>
/// <item>only a JPEG, PNG or WebP, by what the answer calls itself and by its first bytes, of at most <see cref="MaxBytes"/>;</item>
/// <item>within <see cref="Timeout"/> in all.</item>
/// </list>
/// </summary>
public sealed class AvatarFetcher(HttpClient http)
{
    /// <summary>
    /// The most a fetched picture may weigh. More than an upload's (<see cref="ProfileAvatar.MaxBytes"/>), as nothing
    /// shrinks it first.
    /// </summary>
    public const int MaxBytes = 1024 * 1024;

    public const int MaxRedirects = 3;

    /// <summary>
    /// How long one fetch may take, redirects and all. The member's save waits on it, and what sent the save gives up
    /// on an attempt after 10 seconds and sends it again (the standard resilience handler), so this ends well before.
    /// </summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private const string Unreachable = "That picture couldn't be fetched. Check its address, or upload the picture instead.";
    private const string NotAPicture = "That address isn't a picture this can show. Use a JPEG, PNG or WebP, or upload the picture instead.";
    private static readonly string TooBig = $"That picture is too big. It can be up to {MaxBytes / 1024} KB; upload it instead and it is shrunk for you.";

    public async Task<FetchedAvatar> FetchAsync(Uri address, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                if (!MayFetch(address))
                {
                    return Problem(Unreachable);
                }
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                request.Headers.Accept.ParseAdd("image/jpeg, image/png, image/webp");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    // From the header as written: a path alone ("/a.png") is one on the same site, wherever this runs.
                    // One that makes no address at all ("//a:99999999/") leads nowhere.
                    if (!Uri.TryCreate(address, location.OriginalString, out var next))
                    {
                        return Problem(Unreachable);
                    }
                    address = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    return Problem(Unreachable);
                }
                if (response.Content.Headers.ContentType?.MediaType is not { } kind || !kind.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    return Problem(NotAPicture);
                }
                if (response.Content.Headers.ContentLength > MaxBytes)
                {
                    return Problem(TooBig);
                }
                var bytes = await ReadAsync(response.Content, timeout.Token);
                if (bytes is null)
                {
                    return Problem(TooBig);
                }
                // The kind is the one the bytes show, as for an upload; what the site calls it only has to be a picture.
                return ProfileAvatar.ContentTypeOf(bytes) is { } contentType ? new FetchedAvatar(bytes, contentType, null) : Problem(NotAPicture);
            }
            return Problem(Unreachable);
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return Problem(Unreachable);
        }
    }

    private static FetchedAvatar Problem(string problem) => new(null, null, problem);

    /// <summary>
    /// The answer's body, or null when it is more than <see cref="MaxBytes"/>, whatever length the answer claimed.
    /// </summary>
    private static async Task<byte[]?> ReadAsync(HttpContent content, CancellationToken ct)
    {
        await using var body = await content.ReadAsStreamAsync(ct);
        using var kept = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(buffer, ct)) > 0)
        {
            if (kept.Length + read > MaxBytes)
            {
                return null;
            }
            kept.Write(buffer, 0, read);
        }
        return kept.ToArray();
    }

    /// <summary>
    /// Whether an address may be asked at all: https, and not plainly somewhere private. A host given by name is
    /// looked up, and checked again, as the connection is made (<see cref="ConnectAsync"/>).
    /// </summary>
    internal static bool MayFetch(Uri address) =>
        address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(address.UserInfo)
        && (!IPAddress.TryParse(address.IdnHost.Trim('[', ']'), out var literal) || IsPublic(literal));

    /// <summary>
    /// Whether an address is out on the internet: not this machine, a private or carrier network, link-local (where
    /// clouds keep their metadata services), multicast, reserved, or an IPv6 address that only wraps an IPv4 one.
    /// </summary>
    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return !(b[0] is 0 or 10 or 127
                || (b[0] == 100 && b[1] is >= 64 and <= 127)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 198 && b[1] is 18 or 19)
                || (b[0] == 198 && b[1] == 51 && b[2] == 100)
                || (b[0] == 203 && b[1] == 0 && b[2] == 113)
                || b[0] >= 224);
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }
        var v6 = address.GetAddressBytes();
        return !(IPAddress.IsLoopback(address) || address.Equals(IPAddress.IPv6None)
            || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal || address.IsIPv6Multicast || address.IsIPv6Teredo
            // 6to4 (2002::/16) and NAT64 (64:ff9b::/96) carry an IPv4 address inside; documentation (2001:db8::/32) goes nowhere.
            || (v6[0] == 0x20 && v6[1] == 0x02)
            || (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xFF && v6[3] == 0x9B)
            || (v6[0] == 0x20 && v6[1] == 0x01 && v6[2] == 0x0D && v6[3] == 0xB8)
            // An IPv4 address written as IPv6 the old way (::a.b.c.d).
            || v6.AsSpan(0, 12).IndexOfAnyExcept((byte)0) < 0);
    }

    /// <summary>
    /// The addresses a host has, when every one of them is public; otherwise the request fails. One private address
    /// among them is enough to refuse: a name that answers both ways is not one to gamble on.
    /// </summary>
    internal static async Task<IPAddress[]> PublicAddressesAsync(string host, CancellationToken ct)
    {
        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(host, ct);
        }
        catch (SocketException e)
        {
            throw new HttpRequestException($"No address for {host}.", e);
        }
        return addresses.Length > 0 && addresses.All(IsPublic)
            ? addresses
            : throw new HttpRequestException($"{host} is not a public address.");
    }

    /// <summary>
    /// Makes every connection of the fetch, in place of the handler's own: to an address looked up and checked here,
    /// so that the address checked is the one connected to (a name can't answer differently a moment later).
    /// </summary>
    internal static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await PublicAddressesAsync(context.DnsEndPoint.Host, ct);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

public static class AvatarFetcherExtensions
{
    /// <summary>
    /// The fetcher with the client it needs: redirects are its own to follow and check, no proxy stands between it
    /// and the address it checked, and nothing is kept between fetches.
    /// </summary>
    public static IHttpClientBuilder AddAvatarFetcher(this IServiceCollection services) =>
        services.AddHttpClient<AvatarFetcher>(client =>
            {
                client.Timeout = AvatarFetcher.Timeout;
                // Some sites refuse a request that doesn't say what it is from.
                client.DefaultRequestHeaders.UserAgent.ParseAdd("TvTracker/1.0");
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false,
                ConnectCallback = AvatarFetcher.ConnectAsync,
                ConnectTimeout = AvatarFetcher.Timeout,
                PooledConnectionLifetime = TimeSpan.Zero,
            })
            // One try: the member is waiting, and is told at once when their picture can't be had.
            .WithoutResilience();
}
