using Research.API.Services;

namespace Research.UnitTests;

/// <summary>
/// Readable text from what sources send: a page's title and article without its chrome, and cutting to a length.
/// </summary>
public class TextTests
{
    [Fact]
    public void Text_within_the_limit_is_left_alone() => Assert.Equal("Six friends", Text.Clip("Six friends", 11));

    [Fact]
    public void Longer_text_is_cut_at_a_space_and_marked() => Assert.Equal("Six friends in…", Text.Clip("Six friends in New York", 16));

    [Fact]
    public void Text_without_a_space_is_cut_to_the_limit()
    {
        var clipped = Text.Clip(new string('a', 50), 10);

        Assert.Equal(new string('a', 9) + "…", clipped);
    }

    [Fact]
    public void Runs_of_whitespace_become_one_space() => Assert.Equal("Six friends in New York", Text.Collapse("  Six\tfriends\r\n\n in   New York "));

    [Fact]
    public void The_social_title_is_preferred_to_the_pages_own()
    {
        var (title, _) = Text.FromHtml("""<head><meta property="og:title" content="Friends &amp; Family"><title>Friends | Site</title></head>""");

        Assert.Equal("Friends & Family", title);
    }

    [Fact]
    public void A_page_without_a_title_has_none() => Assert.Null(Text.FromHtml("<body><p>Six friends.</p></body>").Title);

    [Fact]
    public void The_article_is_read_without_the_pages_chrome_or_scripts()
    {
        var (_, text) = Text.FromHtml("""
            <body><header>Site name</header><nav>Home</nav><aside>Related</aside>
            <article><h1>Friends</h1><p>Six friends &amp; a caf&eacute;.</p><script>track()</script><p>Ten seasons.</p></article>
            <form>Subscribe</form><footer>Contact</footer></body>
            """);

        Assert.Equal("Friends Six friends & a café. Ten seasons.", text);
    }

    [Fact]
    public void Without_an_article_the_main_element_is_read_and_without_either_the_body()
    {
        Assert.Equal("In main.", Text.FromHtml("<body><div>Outside.</div><main><p>In main.</p></main></body>").Text);
        Assert.Equal("Outside. Inside.", Text.FromHtml("<body><div>Outside.</div><div>Inside.</div></body>").Text);
    }
}
