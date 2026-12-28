using System.Net;
using System.Net.Http.Headers;
using Identity.API.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace Identity.UnitTests;

/// <summary>
/// The fetching of a picture from an address a member gave (<see cref="AvatarFetcher"/>): where it will and won't go,
/// and what it takes for a picture. The web is <see cref="Web"/>, which answers each address as the test sets.
/// </summary>
public class AvatarFetcherTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    private sealed class Web : HttpMessageHandler
    {
        public Dictionary<string, Func<HttpResponseMessage>> Answers { get; } = [];

        public List<Uri> Asked { get; } = [];

        public List<string> Agents { get; } = [];

        public void Serve(string address, byte[] bytes, string contentType = "image/png") =>
            Answers[address] = () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue(contentType) } }
            };

        public void Redirect(string address, string to) =>
            Answers[address] = () => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri(to, to.StartsWith('/') ? UriKind.Relative : UriKind.Absolute) } };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!);
            Agents.Add(request.Headers.UserAgent.ToString());
            return Task.FromResult(Answers.TryGetValue(request.RequestUri!.AbsoluteUri, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static Task<FetchedAvatar> FetchAsync(Web web, string address) => new AvatarFetcher(new HttpClient(web)).FetchAsync(new Uri(address), Ct);

    [Fact]
    public async Task A_picture_is_fetched_and_called_the_kind_its_bytes_show()
    {
        var web = new Web();
        // Whatever kind of picture the site says it is.
        web.Serve("https://img.test/a", Png, "image/jpeg");

        var fetched = await FetchAsync(web, "https://img.test/a");

        Assert.Null(fetched.Problem);
        Assert.Equal("image/png", fetched.ContentType);
        Assert.Equal(Png, fetched.Bytes);
    }

    [Fact]
    public async Task A_site_is_told_what_is_asking()
    {
        // Some refuse a request that doesn't say.
        var web = new Web();
        web.Serve("https://img.test/a", Png);
        var services = new ServiceCollection();
        services.AddAvatarFetcher().ConfigurePrimaryHttpMessageHandler(() => web);
        await using var provider = services.BuildServiceProvider();

        var fetched = await provider.GetRequiredService<AvatarFetcher>().FetchAsync(new Uri("https://img.test/a"), Ct);

        Assert.Null(fetched.Problem);
        Assert.Equal(["TvTracker/1.0"], web.Agents);
    }

    [Fact]
    public void A_fetch_ends_well_before_whoever_sent_the_save_gives_up_on_it()
    {
        // What every client gets by default (ServiceDefaults): past this it sends the save again.
        var attempt = new HttpStandardResilienceOptions().AttemptTimeout.Timeout;

        Assert.True(AvatarFetcher.Timeout <= attempt / 2, $"A fetch may take {AvatarFetcher.Timeout}, and an attempt at the save ends after {attempt}.");
    }

    [Fact]
    public async Task A_redirect_is_followed_to_another_public_https_address()
    {
        var web = new Web();
        web.Redirect("https://img.test/a", "https://cdn.test/b.png");
        web.Redirect("https://cdn.test/b.png", "/c.png");
        web.Serve("https://cdn.test/c.png", Png);

        var fetched = await FetchAsync(web, "https://img.test/a");

        Assert.Null(fetched.Problem);
        Assert.Equal(Png, fetched.Bytes);
    }

    [Theory]
    [InlineData("http://img.test/plain.png")]
    [InlineData("https://127.0.0.1/admin")]
    [InlineData("https://10.1.2.3/a.png")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://[fd00::1]/a.png")]
    [InlineData("https://[::ffff:192.168.0.1]/a.png")]
    public async Task A_redirect_inside_the_network_or_off_https_is_not_followed(string to)
    {
        var web = new Web();
        web.Redirect("https://img.test/a", to);
        // Were it asked, it would answer with a picture.
        web.Serve(new Uri(to).AbsoluteUri, Png);

        var fetched = await FetchAsync(web, "https://img.test/a");

        Assert.NotNull(fetched.Problem);
        Assert.Null(fetched.Bytes);
        Assert.Equal(new Uri("https://img.test/a"), Assert.Single(web.Asked));
    }

    [Fact]
    public async Task A_redirect_to_what_is_no_address_is_a_problem_to_tell_not_an_error()
    {
        var web = new Web();
        // Another site by the look of it, at a port no site has.
        web.Redirect("https://img.test/a", "//a:99999999/");

        var fetched = await FetchAsync(web, "https://img.test/a");

        Assert.NotNull(fetched.Problem);
        Assert.Null(fetched.Bytes);
        Assert.Equal(new Uri("https://img.test/a"), Assert.Single(web.Asked));
    }

    [Fact]
    public async Task Redirects_without_end_are_given_up_on()
    {
        var web = new Web();
        web.Redirect("https://img.test/a", "https://img.test/a");

        var fetched = await FetchAsync(web, "https://img.test/a");

        Assert.NotNull(fetched.Problem);
        Assert.Equal(AvatarFetcher.MaxRedirects + 1, web.Asked.Count);
    }

    [Fact]
    public async Task What_isnt_a_picture_is_not_kept_whatever_it_calls_itself()
    {
        var web = new Web();
        web.Serve("https://img.test/page", Png, "text/html");
        web.Serve("https://img.test/script", "<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>"u8.ToArray(), "image/svg+xml");
        web.Serve("https://img.test/liar", "<html><script>alert(1)</script></html>"u8.ToArray(), "image/png");

        foreach (var address in new[] { "https://img.test/page", "https://img.test/script", "https://img.test/liar", "https://img.test/nothing-there" })
        {
            var fetched = await FetchAsync(web, address);

            Assert.True(fetched.Problem is not null && fetched.Bytes is null, address);
        }
    }

    [Fact]
    public async Task A_picture_over_the_limit_is_refused_whether_or_not_its_length_is_given()
    {
        var big = new byte[AvatarFetcher.MaxBytes + 1];
        Png.CopyTo(big, 0);
        var exactly = new byte[AvatarFetcher.MaxBytes];
        Png.CopyTo(exactly, 0);
        var web = new Web();
        web.Serve("https://img.test/big", big);
        web.Serve("https://img.test/exactly", exactly);
        // As a site would send it in pieces: no length in the headers.
        web.Answers["https://img.test/unsized"] = () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new Unsized(big)) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } }
        };

        var refused = await FetchAsync(web, "https://img.test/big");
        var unsized = await FetchAsync(web, "https://img.test/unsized");
        var taken = await FetchAsync(web, "https://img.test/exactly");

        Assert.Contains("too big", refused.Problem, StringComparison.Ordinal);
        Assert.Contains("too big", unsized.Problem, StringComparison.Ordinal);
        Assert.Equal(AvatarFetcher.MaxBytes, taken.Bytes?.Length);
    }

    /// <summary>
    /// A stream that won't say how long it is.
    /// </summary>
    private sealed class Unsized(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public async Task A_site_that_cant_be_reached_is_a_problem_to_tell_not_an_error()
    {
        var web = new Web();
        web.Answers["https://img.test/down"] = () => throw new HttpRequestException("No such host is known.");

        var fetched = await FetchAsync(web, "https://img.test/down");

        Assert.NotNull(fetched.Problem);
    }

    [Theory]
    [InlineData("https://img.test/a.png", true)]
    [InlineData("https://93.184.216.34/a.png", true)]
    [InlineData("http://img.test/a.png", false)]
    [InlineData("ftp://img.test/a.png", false)]
    [InlineData("https://someone:secret@img.test/a.png", false)]
    [InlineData("https://127.0.0.1/a.png", false)]
    // Other ways of writing 127.0.0.1.
    [InlineData("https://2130706433/a.png", false)]
    [InlineData("https://0x7f.1/a.png", false)]
    [InlineData("https://[::1]/a.png", false)]
    [InlineData("https://0.0.0.0/a.png", false)]
    public void Only_https_and_never_a_private_address_written_out_is_asked(string address, bool asked) =>
        Assert.Equal(asked, AvatarFetcher.MayFetch(new Uri(address)));

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("2606:4700:4700::1111")]
    public void A_public_address_may_be_connected_to(string address) =>
        Assert.True(AvatarFetcher.IsPublic(IPAddress.Parse(address)));

    [Theory]
    // This machine.
    [InlineData("127.0.0.1")]
    [InlineData("127.8.9.10")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    [InlineData("::")]
    // Private and carrier networks.
    [InlineData("10.0.0.1")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.1.1")]
    [InlineData("100.64.0.1")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("fec0::1")]
    // Link-local, where clouds keep their metadata services.
    [InlineData("169.254.169.254")]
    [InlineData("fe80::1")]
    // An IPv4 address inside an IPv6 one.
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::10.0.0.1")]
    [InlineData("64:ff9b::a00:1")]
    [InlineData("2002:a00:1::1")]
    // Multicast, broadcast, reserved and documentation ranges.
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("240.0.0.1")]
    [InlineData("192.0.2.1")]
    [InlineData("198.18.0.1")]
    [InlineData("ff02::1")]
    [InlineData("2001:db8::1")]
    public void An_address_inside_the_network_is_never_connected_to(string address) =>
        Assert.False(AvatarFetcher.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("::1")]
    public async Task A_host_that_turns_out_to_be_private_when_looked_up_fails_the_connection(string host) =>
        await Assert.ThrowsAsync<HttpRequestException>(() => AvatarFetcher.PublicAddressesAsync(host, Ct));

    [Fact]
    public async Task A_public_address_is_connected_to_as_looked_up()
    {
        // Written out, so nothing is asked of a name server.
        var addresses = await AvatarFetcher.PublicAddressesAsync("93.184.216.34", Ct);

        Assert.Equal(IPAddress.Parse("93.184.216.34"), Assert.Single(addresses));
    }
}
