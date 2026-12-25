using System.Net;
using System.Net.Sockets;
using Social.API.Notifications;

namespace Notifications.UnitTests;

/// <summary>
/// Where Social.API will connect to for a browser's push address, which is a member's word.
/// </summary>
public sealed class PushServiceConnectionsTests
{
    [Theory]
    [InlineData("142.250.74.106")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("2a00:1450:4001:81b::200a")]
    [InlineData("::ffff:142.250.74.106")]
    [InlineData("64:ff9b::8efa:4a6a")]
    public void An_address_on_the_internet_is_connected_to(string address) => Assert.True(PushServiceConnections.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:10.0.0.5")]
    [InlineData("64:ff9b::a00:5")]
    [InlineData("2002:a00:5::1")]
    [InlineData("2001:0:a00:5::1")]
    public void One_on_this_machine_or_its_network_is_not(string address) => Assert.False(PushServiceConnections.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public async Task A_name_that_leads_inside_is_never_connected_to()
    {
        using var inside = new TcpListener(IPAddress.Loopback, 0);
        inside.Start();
        using var handler = PushServiceConnections.CreateHandler();
        handler.UseProxy = false;
        using var client = new HttpClient(handler);

        var refused = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetAsync(new Uri($"http://localhost:{((IPEndPoint)inside.LocalEndpoint).Port}/"), TestContext.Current.CancellationToken));

        Assert.Contains("isn't at a public address", refused.ToString(), StringComparison.Ordinal);
        Assert.False(inside.Pending());
    }
}
