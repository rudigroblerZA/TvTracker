using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace WebApp.Services;

/// <summary>
/// Behind a deployment's front door (Caddy), every connection to the web app comes from the front door: left at that,
/// each visitor's address is its address, and the services, which limit anonymous callers by address, take all of them
/// for one. With <c>FrontDoor:Trusted</c> on (a deployment sets it), the address the front door names in
/// <c>X-Forwarded-For</c> is taken as the visitor's.
/// <list type="bullet">
/// <item><b>Only from the private network:</b> the header counts only on a connection from a private or loopback
/// address, which is where the front door is; a deployment publishes no port of the web app's, so nobody else connects.</item>
/// <item><b>One hop:</b> the front door sends the visitor's address alone (its Caddyfile says so), and only the last
/// entry is read, so an address a visitor writes into the header themselves is never believed.</item>
/// <item><b>The address only:</b> the scheme and host stay as they are; sign-in has its own setting for the public
/// address (<c>WebApp:PublicUrl</c>).</item>
/// </list>
/// Off (development, where the browser connects directly), the header is ignored altogether.
/// </summary>
public static class FrontDoor
{
    public const string Setting = "FrontDoor:Trusted";

    /// <summary>
    /// The networks a front door can be on: the private ranges Docker's networks come from, and this machine itself.
    /// </summary>
    private static readonly string[] PrivateNetworks = ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "127.0.0.0/8", "::1/128", "fc00::/7"];

    public static bool Trusted(IConfiguration configuration) => configuration.GetValue<bool>(Setting);

    public static void Configure(ForwardedHeadersOptions options)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
        options.ForwardLimit = 1;
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var network in PrivateNetworks)
        {
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
        }
    }
}
