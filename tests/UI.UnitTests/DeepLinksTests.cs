using System.Text.RegularExpressions;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// Which links from outside the phone app opens, and that none of them leaves it.
/// </summary>
public sealed class DeepLinksTests
{
    [Theory]
    [InlineData("tvtracker://shows/5", "/shows/5")]
    [InlineData("tvtracker://groups/3/", "/groups/3")]
    [InlineData("tvtracker://inbox", "/inbox")]
    [InlineData("https://tv.example.com/shows/5?season=2", "/shows/5?season=2")]
    [InlineData("https://TV.example.com/family/join/abc", "/family/join/abc")]
    public void A_link_to_a_page_opens_it(string link, string path) =>
        Assert.Equal(path, DeepLinks.PathOf(new Uri(link), "tv.example.com"));

    [Theory]
    // Under /shows/ as Android matches it, and something else once tidied up.
    [InlineData("https://tv.example.com/shows/../javascript:alert(1)")]
    [InlineData("https://tv.example.com/shows/%2e%2e/javascript:alert(1)")]
    [InlineData("https://tv.example.com/shows/..//evil.example/")]
    [InlineData("https://tv.example.com/shows/../ops")]
    [InlineData("https://tv.example.com/javascript:alert(1)")]
    [InlineData("https://tv.example.com//evil.example/shows/")]
    [InlineData("https://tv.example.com/")]
    [InlineData("https://tv.example.com:8443/shows/5")]
    [InlineData("https://evil.example/shows/5")]
    [InlineData("http://tv.example.com/shows/5")]
    [InlineData("tvtracker://callback?code=1")]
    [InlineData("tvtracker:///evil.example/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///shows/5")]
    public void Any_other_link_opens_nothing(string link) =>
        Assert.Null(DeepLinks.PathOf(new Uri(link), "tv.example.com"));

    [Theory]
    [InlineData("tvtracker://shows/../javascript:alert(1)")]
    [InlineData("tvtracker://shows//evil.example")]
    [InlineData("tvtracker://evil.example/x")]
    [InlineData("https://tv.example.com/shows/javascript:alert(1)")]
    [InlineData("https://tv.example.com/shows/%2e%2e/%2e%2e//evil.example")]
    public void Whatever_a_link_holds_the_page_is_within_the_app(string link)
    {
        var app = new Uri("https://0.0.0.1/");

        if (DeepLinks.PathOf(new Uri(link), "tv.example.com") is { } path)
        {
            Assert.Equal(app.Host, new Uri(app, path).Host);
            Assert.Equal(app.Scheme, new Uri(app, path).Scheme);
        }
    }

    [Fact]
    public void Android_offers_the_app_the_same_pages()
    {
        // The phone app can't be built by the tests, so its source is read.
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MobileApp", "MainActivity.cs"));

        var listed = Regex.Match(source, @"DataPathPrefixes = new\[\] \{ (.*?) \}").Groups[1].Value;

        Assert.Equal(DeepLinks.SitePaths, listed.Split(", ").Select(p => p.Trim('"')));
    }
}
