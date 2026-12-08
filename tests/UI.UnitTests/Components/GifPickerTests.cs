using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The GIF picker under a comment: what is trending on GIPHY when it opens, a search that narrows it, and the GIF
/// picked handed to the comment. GIPHY is asked by the browser, so the browser's module is what is stood in for.
/// </summary>
public class GifPickerTests : PageTests
{
    private static readonly GifSettings Settings = new("a-key", "pg-13");
    private static readonly GifPicture Popcorn = new("g1", "Popcorn", "https://media.giphy.test/g1.gif", 200, 150);
    private static readonly GifPicture Untitled = new("g2", " ", "https://media.giphy.test/g2.gif", 200, 200);

    private readonly BunitJSModuleInterop giphy;
    private readonly List<GifPicture> picked = [];

    public GifPickerTests() => giphy = JSInterop.SetupModule("./_content/TvTracker.UI/gifs.js");

    /// <summary>
    /// What GIPHY answers a search for <paramref name="query"/> from now on; the empty search is what is trending.
    /// </summary>
    private void Finds(string query, params GifPicture[] gifs) =>
        giphy.Setup<List<GifPicture>>("search", Settings.ApiKey, Settings.Rating, query).SetResult([.. gifs]);

    private IRenderedComponent<GifPicker> Open() => Render<GifPicker>(p => p
        .Add(x => x.Settings, Settings)
        .Add(x => x.OnPicked, picked.Add));

    /// <summary>
    /// The searches GIPHY was asked for, in order.
    /// </summary>
    private List<string?> Searches => [.. giphy.Invocations["search"].Select(i => i.Arguments[2]?.ToString())];

    private static IElement Button(IRenderedComponent<GifPicker> cut, string says) =>
        cut.FindAll("button").Single(b => Text(b) == says);

    private static List<string?> Pictures(IRenderedComponent<GifPicker> cut) =>
        [.. cut.FindAll(".gif-grid img").Select(i => i.GetAttribute("alt"))];

    [Fact]
    public void It_opens_on_what_is_trending_asked_for_with_the_key_and_the_rating_the_service_gave()
    {
        Finds("", Popcorn);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["Popcorn"], Pictures(cut)));
        Assert.Equal("https://media.giphy.test/g1.gif", cut.Find(".gif-grid img").GetAttribute("src"));
        var asked = Assert.Single(giphy.Invocations["search"]);
        Assert.Equal(["a-key", "pg-13", ""], asked.Arguments);
    }

    [Fact]
    public void Until_GIPHY_answers_it_says_it_is_loading()
    {
        var search = giphy.Setup<List<GifPicture>>("search", _ => true);

        var cut = Open();

        Assert.Equal("Loading…", Text(cut.Find("p.muted")));

        search.SetResult([Popcorn]);

        cut.WaitForAssertion(() => Assert.Equal(["Popcorn"], Pictures(cut)));
        Assert.DoesNotContain("Loading…", Texts(cut, "p"));
    }

    [Fact]
    public void A_GIF_without_a_title_is_described_as_a_GIF()
    {
        Finds("", Popcorn, Untitled);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["Popcorn", "GIF"], Pictures(cut)));
        Assert.Equal(["Popcorn", "GIF"], cut.FindAll(".gif-grid button").Select(b => b.GetAttribute("title")));
    }

    [Fact]
    public void The_search_button_asks_for_the_words_typed_without_the_space_around_them()
    {
        Finds("", Popcorn);
        Finds("shocked", Untitled);
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal(["Popcorn"], Pictures(cut)));

        cut.Find("input").Input("  shocked ");
        Button(cut, "Search").Click();

        cut.WaitForAssertion(() => Assert.Equal(["GIF"], Pictures(cut)));
        Assert.Equal(["", "shocked"], Searches);
    }

    [Fact]
    public void Enter_in_the_box_searches_and_no_other_key_does()
    {
        Finds("", Popcorn);
        Finds("shocked", Untitled);
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal(["Popcorn"], Pictures(cut)));
        cut.Find("input").Input("shocked");

        cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "d" });

        Assert.Equal([""], Searches);

        cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal(["GIF"], Pictures(cut)));
        Assert.Equal(["", "shocked"], Searches);
    }

    [Fact]
    public void A_search_that_finds_nothing_says_to_try_other_words()
    {
        Finds("", Popcorn);
        Finds("zzzz");
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal(["Popcorn"], Pictures(cut)));

        cut.Find("input").Input("zzzz");
        Button(cut, "Search").Click();

        cut.WaitForAssertion(() => Assert.Contains("No GIFs for that. Try other words.", Texts(cut, "p")));
        Assert.Empty(Pictures(cut));
    }

    [Fact]
    public void A_GIPHY_that_is_not_answering_is_said_and_the_search_can_be_made_again()
    {
        giphy.Setup<List<GifPicture>>("search", Settings.ApiKey, Settings.Rating, "").SetException(new JSException("Failed to fetch"));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("GIPHY isn't answering right now. Try again in a moment.", Texts(cut, "p")));
        Assert.DoesNotContain("Loading…", Texts(cut, "p"));

        Finds("", Popcorn);
        Button(cut, "Search").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Popcorn"], Pictures(cut)));
        Assert.DoesNotContain("GIPHY isn't answering right now. Try again in a moment.", Texts(cut, "p"));
    }

    [Fact]
    public void A_search_that_was_cut_short_is_said_as_GIPHY_not_answering()
    {
        giphy.Setup<List<GifPicture>>("search", Settings.ApiKey, Settings.Rating, "").SetCanceled();

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("GIPHY isn't answering right now. Try again in a moment.", Texts(cut, "p")));
    }

    [Fact]
    public async Task What_is_trending_arriving_after_a_search_was_answered_does_not_take_the_searchs_place()
    {
        var trending = giphy.Setup<List<GifPicture>>("search", Settings.ApiKey, Settings.Rating, "");
        Finds("shocked", Untitled);
        var cut = Open();
        cut.Find("input").Input("shocked");
        Button(cut, "Search").Click();
        cut.WaitForAssertion(() => Assert.Equal(["GIF"], Pictures(cut)));

        trending.SetResult([Popcorn]);
        // Once the late answer has been through the picker.
        await cut.InvokeAsync(() => { });

        Assert.Equal(["GIF"], Pictures(cut));
    }

    [Fact]
    public void Picking_a_GIF_hands_it_to_the_comment()
    {
        Finds("", Popcorn, Untitled);
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal(2, Pictures(cut).Count));

        cut.FindAll(".gif-grid button")[1].Click();

        Assert.Equal([Untitled], picked);
    }

    [Fact]
    public void It_credits_GIPHY_with_a_link_that_opens_apart_from_the_page()
    {
        Finds("");

        var cut = Open();

        var credit = cut.Find(".gif-credit");
        Assert.Equal("Powered by GIPHY", Text(credit));
        var link = credit.QuerySelector("a")!;
        Assert.Equal("https://giphy.com", link.GetAttribute("href"));
        Assert.Equal("_blank", link.GetAttribute("target"));
        Assert.Equal("noopener noreferrer", link.GetAttribute("rel"));
    }
}
