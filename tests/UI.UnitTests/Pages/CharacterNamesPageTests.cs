using System.Text.RegularExpressions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Characters' names: the most common first names on TV, and for a name in the address, the characters who have
/// it and how common it was in each decade.
/// </summary>
public partial class CharacterNamesPageTests : PageTests
{
    private const string Top = "catalog/api/v1/character-names";
    private const string Jesse = "catalog/api/v1/character-names/Jesse";

    private static readonly Guid BreakingBad = Guid.NewGuid(), Aaron = Guid.NewGuid(), John = Guid.NewGuid();

    private static readonly NameTop Common = new(12345, [new("Mary", 120), new("Sarah", 90)], [new("John", 200)],
        [new(1990, 4000, [new("Kate", 30)], [new("Jack", 45), new("Mike", 40)]), new(2000, 6000, [new("Emma", 50)], [new("Sam", 60)])]);

    private NavigationManager Address => Services.GetRequiredService<NavigationManager>();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>
    /// What an element reads as, whatever the markup's line breaks.
    /// </summary>
    private static string Text(AngleSharp.Dom.IElement element) => Spaces().Replace(element.TextContent, " ").Trim();

    private static NameReport Report(int count, int? rank, IReadOnlyList<NamedCharacter>? characters = null, IReadOnlyList<NamedCharacter>? surnames = null,
        IReadOnlyList<NameDecade>? decades = null) => new("Jesse", count, rank, characters ?? [], surnames ?? [], decades ?? []);

    /// <summary>
    /// The page at <paramref name="address"/>, once the most common names are in.
    /// </summary>
    private IRenderedComponent<CharacterNamesPage> Open(string address = "names")
    {
        Service.Get(Top, Common);
        Address.NavigateTo(address);
        var cut = Render<CharacterNamesPage>();
        cut.WaitForElement("#top-title");
        return cut;
    }

    [Fact]
    public void Without_a_name_it_shows_the_most_common_ones_each_a_link_to_its_own_lookup()
    {
        var cut = Open();

        var top = cut.Find("[aria-labelledby=top-title]");
        Assert.Contains("First names of 12,345 characters", top.TextContent);
        var chips = top.QuerySelectorAll("a.chip");
        Assert.Equal(["Mary 120", "Sarah 90", "John 200"], chips.Select(c => c.TextContent));
        Assert.Equal(["names?name=Mary", "names?name=Sarah", "names?name=John"], chips.Select(c => c.GetAttribute("href")));
        Assert.Empty(cut.FindAll("#name-title"));
        Assert.Equal([$"GET {Top}"], Service.Calls);
    }

    [Fact]
    public void Each_decade_lists_its_own_names_women_then_men()
    {
        var cut = Open();

        var decades = cut.FindAll("[aria-labelledby=decades-title] .name-columns > div");
        Assert.Equal(["1990s", "2000s"], decades.Select(d => d.QuerySelector("h3")!.TextContent));
        Assert.Equal(["Kate 30", "Jack 45", "Mike 40"], decades[0].QuerySelectorAll("li").Select(Text));
        Assert.Equal(["names?name=Emma", "names?name=Sam"], decades[1].QuerySelectorAll("li a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void With_no_decades_to_show_there_is_no_decades_section()
    {
        Service.Get(Top, Common with { Decades = [] });
        Address.NavigateTo("names");

        var cut = Render<CharacterNamesPage>();

        cut.WaitForElement("#top-title");
        Assert.Empty(cut.FindAll("#decades-title"));
    }

    [Theory]
    [InlineData(0, null, "No character in the main casts we know of has Jesse as a first name.")]
    [InlineData(57, 1, "57 characters have Jesse as a first name: the most common on TV.")]
    [InlineData(1, 900, "One character has Jesse as a first name.")]
    [InlineData(40, 2, "40 characters have Jesse as a first name: the 2nd most common on TV.")]
    [InlineData(40, 3, "40 characters have Jesse as a first name: the 3rd most common on TV.")]
    [InlineData(40, 4, "40 characters have Jesse as a first name: the 4th most common on TV.")]
    [InlineData(40, 11, "40 characters have Jesse as a first name: the 11th most common on TV.")]
    [InlineData(40, 21, "40 characters have Jesse as a first name: the 21st most common on TV.")]
    [InlineData(40, 112, "40 characters have Jesse as a first name: the 112th most common on TV.")]
    public void A_name_says_how_many_characters_have_it_and_where_it_ranks(int count, int? rank, string said)
    {
        Service.Get(Jesse, Report(count, rank));

        var cut = Open("names?name=Jesse");

        cut.WaitForAssertion(() => Assert.Equal(said, cut.Find("[aria-labelledby=name-title] > p").TextContent));
        Assert.Equal("Jesse", cut.Find("#name-title").TextContent);
        Assert.Equal("Jesse", cut.Find("input[type=search]").GetAttribute("value"));
        // Nothing to list, so no lists and no headings for them.
        Assert.Empty(cut.FindAll(".name-decades, .name-list, [aria-labelledby=name-title] h3"));
    }

    [Fact]
    public void Its_characters_are_listed_with_their_show_and_actor_and_how_many_more_there_are()
    {
        Service.Get(Jesse, Report(40, 12,
        [
            new("Jesse Pinkman", Aaron, "Aaron Paul", BreakingBad, "Breaking Bad", null, 2008),
            new("Jesse Katsopolis", John, "John Stamos", null, "Full House", null, null)
        ]));

        var cut = Open("names?name=Jesse");

        var listed = cut.WaitForElements(".name-list > li");
        Assert.Equal(["Jesse Pinkman", "Jesse Katsopolis"], listed.Select(l => l.QuerySelector(".strong")!.TextContent));
        Assert.Equal(["Breaking Bad (2008)", "Full House"], listed.Select(l => Text(l.QuerySelector("div > .small")!)));
        // Only a show in the catalog has a page to go to; the actor always has.
        Assert.Equal([$"shows/{BreakingBad}", $"people/{Aaron}"], listed[0].QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
        Assert.Equal([$"people/{John}"], listed[1].QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
        Assert.Equal(["Aaron Paul", "John Stamos"], listed.Select(l => l.QuerySelector("a[href^='people/']")!.TextContent));
        Assert.Contains("The 2 from the most popular shows, shows here first, of 40.", cut.Find("[aria-labelledby=name-title]").TextContent);
    }

    [Fact]
    public void When_every_character_is_listed_it_doesnt_say_there_are_more()
    {
        Service.Get(Jesse, Report(1, 900, [new("Jesse Pinkman", Aaron, "Aaron Paul", BreakingBad, "Breaking Bad", null, 2008)]));

        var cut = Open("names?name=Jesse");

        cut.WaitForElement(".name-list > li");
        Assert.DoesNotContain("from the most popular shows", cut.Markup);
    }

    [Fact]
    public void Its_decades_say_how_many_and_its_place_with_bars_measured_against_the_biggest()
    {
        Service.Get(Jesse, Report(61, 12, decades: [new(1990, 20, 31), new(2000, 40, 9), new(2010, 1, 400)]));

        var cut = Open("names?name=Jesse");

        var decades = cut.WaitForElements(".name-decades > li");
        Assert.Equal(["1990s 20 · #31", "2000s 40 · #9", "2010s 1 · #400"], decades.Select(Text));
        // The smallest still gets a sliver of a bar, so a decade with one character isn't an empty row.
        Assert.Equal(["width: 50%", "width: 100%", "width: 3%"], decades.Select(d => d.QuerySelector(".gap-fill")!.GetAttribute("style")));
    }

    [Fact]
    public void Characters_with_it_as_a_surname_are_named_with_their_shows()
    {
        Service.Get(Jesse, Report(0, null, surnames:
        [
            new("Walter Jesse", Aaron, "Aaron Paul", null, "Night Court", null, 1984),
            new("Mo Jesse", John, "John Stamos", BreakingBad, "Breaking Bad", null, 2008)
        ]));

        var cut = Open("names?name=Jesse");

        Assert.Equal("Jesse as a surname", cut.WaitForElement("[aria-labelledby=name-title] h3").TextContent);
        Assert.Equal("Walter Jesse (Night Court), Mo Jesse (Breaking Bad)", Text(cut.Find("[aria-labelledby=name-title] h3 + p")));
    }

    [Theory]
    [InlineData("names?name=%20Zo%C3%AB%20", "Zo%C3%AB")]
    [InlineData("names?name=O%27Neil", "O%27Neil")]
    [InlineData("names?name=Mary-Kate", "Mary-Kate")]
    public void A_name_is_looked_up_without_the_spaces_around_it(string address, string asked)
    {
        Open(address);

        Assert.Contains($"GET {Top}/{asked}", Service.Calls);
    }

    [Theory]
    [InlineData("names?name=J")]
    [InlineData("names?name=R2D2")]
    [InlineData("names?name=Jesse%20Pinkman")]
    public void Something_in_the_address_thats_not_a_first_name_is_not_looked_up(string address)
    {
        var cut = Open(address);

        Assert.Contains("A first name of 2 to 30 letters.", cut.Markup);
        Assert.Equal([$"GET {Top}"], Service.Calls);
        Assert.Empty(cut.FindAll("#name-title"));
    }

    [Fact]
    public void Looking_a_name_up_goes_to_its_address_and_shows_it()
    {
        Service.Get(Jesse, Report(40, 12));
        var cut = Open();

        cut.Find("input[type=search]").Change(" Jesse ");
        cut.Find("form").Submit();

        Assert.EndsWith("/names?name=Jesse", Address.Uri, StringComparison.Ordinal);
        cut.WaitForAssertion(() => Assert.Equal("Jesse", cut.Find("#name-title").TextContent));
        // The most common names are read once, not again for each name.
        Assert.Equal([$"GET {Top}", $"GET {Jesse}"], Service.Calls);
    }

    [Theory]
    [InlineData("J")]
    [InlineData("Jesse 2")]
    public void Looking_up_something_thats_not_a_first_name_says_what_one_is_and_stays(string typed)
    {
        var cut = Open();

        cut.Find("input[type=search]").Change(typed);
        cut.Find("form").Submit();

        Assert.Contains("A first name of 2 to 30 letters.", cut.Markup);
        Assert.EndsWith("/names", Address.Uri, StringComparison.Ordinal);
        Assert.Equal([$"GET {Top}"], Service.Calls);
    }

    [Fact]
    public void Names_that_cant_be_read_say_so_and_trying_again_reads_them()
    {
        Service.Fails(HttpMethod.Get, Top);
        Address.NavigateTo("names");
        var cut = Render<CharacterNamesPage>();
        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("#top-title"));

        Service.Get(Top, Common);
        cut.Find("[role=alert] button").Click();

        cut.WaitForElement("#top-title");
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_name_that_cant_be_read_says_so_under_the_names_that_could()
    {
        Service.Fails(HttpMethod.Get, Jesse);

        var cut = Open("names?name=Jesse");

        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("#name-title"));
        Assert.NotEmpty(cut.FindAll("[aria-labelledby=top-title] a.chip"));
    }

    [Theory]
    // The only one of its name, which also makes it first in a list of one.
    [InlineData(1, 1, "One character has Jesse as a first name.")]
    // Counted but not ranked.
    [InlineData(5, null, "5 characters have Jesse as a first name.")]
    public void A_name_with_one_character_or_no_rank_is_still_said_rightly(int count, int? rank, string said)
    {
        Service.Get(Jesse, Report(count, rank));

        var cut = Open("names?name=Jesse");

        cut.WaitForAssertion(() => Assert.Equal(said, cut.Find("[aria-labelledby=name-title] > p").TextContent));
    }
}
