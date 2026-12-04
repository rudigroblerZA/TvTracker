using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Research.API.Services;
using Research.Data;
using TvTracker.Tests;

namespace Research.UnitTests;

/// <summary>
/// Adding a page a researcher names, with the web stood in for: which addresses are asked at all, how redirects are
/// followed, and what is made of the answer. Addresses are public IP literals, so nothing is looked up.
/// </summary>
public class WebPageFetchTests
{
    private const string Site = "http://93.184.216.34";
    private const string Article = "Friends is an American television sitcom created by David Crane and Marta Kauffman.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WebPageSource Pages(StandInHttp http) => new(http, NullLogger<WebPageSource>.Instance);

    private static HttpResponseMessage Redirect(string to) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(to, UriKind.RelativeOrAbsolute) } };

    [Theory]
    [InlineData("not an address", "That isn't a web address.")]
    [InlineData("ftp://93.184.216.34/file", "Only http and https addresses on the standard ports can be added.")]
    [InlineData("http://93.184.216.34:8080/", "Only http and https addresses on the standard ports can be added.")]
    [InlineData("http://localhost/", "That address isn't on the public web.")]
    [InlineData("http://intranet/wiki", "That address isn't on the public web.")]
    [InlineData("http://127.0.0.1/", "That address isn't on the public web.")]
    [InlineData("http://10.0.0.7/", "That address isn't on the public web.")]
    [InlineData("http://169.254.169.254/latest/meta-data/", "That address isn't on the public web.")]
    [InlineData("http://[::1]/", "That address isn't on the public web.")]
    public async Task An_address_that_may_not_be_fetched_is_never_asked(string address, string expected)
    {
        var http = new StandInHttp(_ => StandInHttp.Page(Article));

        var (source, problem) = await Pages(http).FetchAsync(address, Ct);

        Assert.Null(source);
        Assert.Equal(expected, problem);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task A_page_becomes_a_source_with_its_title_and_article_text()
    {
        var http = new StandInHttp(_ => StandInHttp.Page($"""
            <html><head><title>Friends - Encyclopedia</title><script>track();</script></head>
            <body><nav>Home | About</nav><article><h1>Friends</h1><p>{Article}</p></article><footer>Contact us</footer></body></html>
            """));

        var (source, problem) = await Pages(http).FetchAsync($"  {Site}/friends ", Ct);

        Assert.Null(problem);
        Assert.Equal((SourceKinds.Url, $"{Site}/friends", "Friends - Encyclopedia"), (source!.Kind, source.Url, source.Title));
        Assert.Equal($"Friends {Article}", source.Excerpt);
        Assert.Equal([WebPageSource.HttpClientName], http.Names);
    }

    [Fact]
    public async Task Plain_text_is_titled_by_its_host()
    {
        var http = new StandInHttp(_ => StandInHttp.Page($"{Article}\n\n  It ran for ten seasons.", "text/plain"));

        var (source, _) = await Pages(http).FetchAsync($"{Site}/notes.txt", Ct);

        Assert.Equal(("93.184.216.34", $"{Article} It ran for ten seasons."), (source!.Title, source.Excerpt));
    }

    [Fact]
    public async Task A_long_page_is_cut_to_what_a_source_keeps()
    {
        var http = new StandInHttp(_ => StandInHttp.Page(string.Join(' ', Enumerable.Repeat("word", 5000)), "text/plain"));

        var (source, _) = await Pages(http).FetchAsync(Site, Ct);

        Assert.True(source!.Excerpt.Length <= ResearchSource.MaxExcerpt);
        Assert.EndsWith("…", source.Excerpt);
    }

    [Fact]
    public async Task The_charset_the_page_names_is_the_one_it_is_read_in()
    {
        var latin1 = Encoding.Latin1.GetBytes("Café society: a comedy about six friends who meet for coffee every day.");
        var http = new StandInHttp(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(latin1) { Headers = { ContentType = new("text/plain") { CharSet = "iso-8859-1" } } }
        });

        var (source, _) = await Pages(http).FetchAsync(Site, Ct);

        Assert.StartsWith("Café society", source!.Excerpt);
    }

    [Fact]
    public async Task A_redirect_is_followed_and_the_source_is_where_it_led()
    {
        var http = new StandInHttp(asked => asked.Url.AbsolutePath == "/old" ? Redirect("/new") : StandInHttp.Page(Article, "text/plain"));

        var (source, _) = await Pages(http).FetchAsync($"{Site}/old", Ct);

        Assert.Equal($"{Site}/new", source!.Url);
        Assert.Equal(["/old", "/new"], http.Requests.Select(r => r.Url.AbsolutePath));
    }

    [Fact]
    public async Task A_redirect_to_a_private_address_is_not_followed()
    {
        var http = new StandInHttp(_ => Redirect("http://169.254.169.254/latest/meta-data/"));

        var (source, problem) = await Pages(http).FetchAsync($"{Site}/go", Ct);

        Assert.Null(source);
        Assert.Equal("That address isn't on the public web.", problem);
        Assert.Equal([$"{Site}/go"], http.Requests.Select(r => r.Url.ToString()));
    }

    [Fact]
    public async Task Redirects_without_end_are_given_up_on()
    {
        var hops = 0;
        var http = new StandInHttp(_ => Redirect($"/hop-{++hops}"));

        var (source, problem) = await Pages(http).FetchAsync(Site, Ct);

        Assert.Null(source);
        Assert.Equal("The page redirected too many times.", problem);
        Assert.Equal(4, http.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "The page answered 404.")]
    [InlineData(HttpStatusCode.Forbidden, "The page answered 403.")]
    public async Task A_page_that_isnt_served_says_how_it_answered(HttpStatusCode status, string expected)
    {
        var http = new StandInHttp(_ => new HttpResponseMessage(status));

        Assert.Equal((null, expected), await Pages(http).FetchAsync(Site, Ct));
    }

    [Fact]
    public async Task Something_other_than_a_page_is_refused_by_its_type()
    {
        var http = new StandInHttp(_ => StandInHttp.Page("%PDF-1.7", "application/pdf"));

        Assert.Equal((null, "Only web pages and plain text can be added (this is application/pdf)."), await Pages(http).FetchAsync(Site, Ct));
    }

    [Fact]
    public async Task A_page_with_nothing_to_read_is_refused()
    {
        var http = new StandInHttp(_ => StandInHttp.Page("""<html><body><div id="app"></div><script>render();</script></body></html>"""));

        var (source, problem) = await Pages(http).FetchAsync(Site, Ct);

        Assert.Null(source);
        Assert.StartsWith("The page has no readable text", problem);
    }

    [Fact]
    public async Task A_host_that_cant_be_reached_or_is_slow_is_said_so()
    {
        var unreachable = new StandInHttp(_ => throw new HttpRequestException("Connection refused"));
        var slow = new StandInHttp(_ => throw new TaskCanceledException("The request timed out."));

        Assert.Equal((null, "93.184.216.34 couldn't be reached."), await Pages(unreachable).FetchAsync(Site, Ct));
        Assert.Equal((null, "93.184.216.34 took too long to answer."), await Pages(slow).FetchAsync(Site, Ct));
    }
}
