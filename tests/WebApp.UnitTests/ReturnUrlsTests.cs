using WebApp.Services;

namespace WebApp.UnitTests;

/// <summary>
/// Where sign-in may send someone afterwards: only a path on this site, whatever a link to <c>/account/login</c> asks.
/// </summary>
public sealed class ReturnUrlsTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/shows/42")]
    [InlineData("/search?q=the%20bear&page=2")]
    [InlineData("/search?q=a/b&next=//later")]
    [InlineData("/shows/42?tab=episodes#season-2")]
    [InlineData("/lists/caf\u00e9 nights")]
    [InlineData("/go?to=https://example.com/")]
    [InlineData("/%09/still-a-path-here")]
    public void A_path_on_this_site_is_kept(string returnUrl)
    {
        Assert.True(ReturnUrls.IsLocal(returnUrl));
        Assert.Equal(returnUrl, ReturnUrls.Safe(returnUrl));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("shows/42")]
    [InlineData("https://evil.example/")]
    [InlineData("http://evil.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("//evil.example")]
    [InlineData("///evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("\\\\evil.example")]
    [InlineData("\\/evil.example")]
    [InlineData("/\t/evil.example")]
    [InlineData("/\r/evil.example")]
    [InlineData("/\n/evil.example")]
    [InlineData("/\r\n/evil.example")]
    [InlineData("/\t\\evil.example")]
    [InlineData("\t//evil.example")]
    [InlineData(" //evil.example")]
    [InlineData("/shows\\42")]
    [InlineData("/shows/42\r\nSet-Cookie: a=b")]
    [InlineData("/shows/42\0")]
    [InlineData("/shows/\u007f42")]
    [InlineData("/shows/\u008542")]
    public void Anything_else_goes_home(string? returnUrl)
    {
        Assert.False(ReturnUrls.IsLocal(returnUrl));
        Assert.Equal("/", ReturnUrls.Safe(returnUrl));
    }

    // The query string reaches the endpoint decoded, so these are what a link's %09, %0D, %0A, %5C and %2F become.
    [Theory]
    [InlineData("%2F%09%2Fevil.example")]
    [InlineData("%2F%0D%2Fevil.example")]
    [InlineData("%2F%0A%2Fevil.example")]
    [InlineData("%2F%0D%0A%2Fevil.example")]
    [InlineData("%2F%5Cevil.example")]
    [InlineData("%2F%09%5Cevil.example")]
    [InlineData("%2F%2Fevil.example")]
    [InlineData("%2Fshows%5C42")]
    [InlineData("https%3A%2F%2Fevil.example")]
    public void An_encoded_way_out_goes_home_once_decoded(string encoded)
    {
        Assert.Equal("/", ReturnUrls.Safe(Uri.UnescapeDataString(encoded)));
    }

    [Fact]
    public void An_encoded_local_path_is_kept_once_decoded()
    {
        Assert.Equal("/search?q=the bear&page=2", ReturnUrls.Safe(Uri.UnescapeDataString("%2Fsearch%3Fq%3Dthe%20bear%26page%3D2")));
    }
}
