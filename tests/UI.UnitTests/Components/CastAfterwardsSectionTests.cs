using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// Where a show's cast went next: how many took another main role since the finale (or, for a running show, since
/// it started), the biggest of those roles, and each member's. It is an extra: nothing shows when there is
/// nothing to say or it can't be read.
/// </summary>
public class CastAfterwardsSectionTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid(), Bryan = Guid.NewGuid(), Aaron = Guid.NewGuid(), YourHonor = Guid.NewGuid();

    private static readonly string Path = $"catalog/api/v1/shows/{Show}/afterwards";

    private static readonly DateOnly Finale = new(2013, 9, 29);

    private static NextRole Role(string title, int? year = null, Guid? show = null, string? character = null) =>
        new(show, title, title, null, year, ShowStatus.Ended, character, 50, 8.0);

    private static CastAfterwards Member(Guid id, string name, string? character, bool fetched, params NextRole[] roles) => new(id, name, null, character, fetched, roles);

    private static readonly CastAfterwards[] Cast =
    [
        Member(Bryan, "Bryan Cranston", "Walter White", true, Role("Your Honor", 2020, YourHonor, "Michael Desiato"), Role("Sneaky Pete & Co")),
        Member(Aaron, "Aaron Paul", null, true, Role("Westworld", 2020)),
        Member(Guid.NewGuid(), "Anna Gunn", "Skyler White", true),
        Member(Guid.NewGuid(), "RJ Mitte", "Walter Jr.", true),
        Member(Guid.NewGuid(), "Dean Norris", "Hank", false)
    ];

    private static ShowAfterwards Afterwards(bool ended = true, int wentOn = 2, int pending = 0, BiggestRole? biggest = null, IReadOnlyList<CastAfterwards>? cast = null) =>
        new(Show, ended, Finale, 5, wentOn, pending, biggest, cast ?? Cast);

    private IRenderedComponent<CastAfterwardsSection> Open()
    {
        var cut = Render<CastAfterwardsSection>(p => p.Add(s => s.ShowId, Show));
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    private IRenderedComponent<CastAfterwardsSection> Open(ShowAfterwards afterwards)
    {
        Service.Get(Path, afterwards);
        var cut = Open();
        cut.WaitForElement("h2");
        return cut;
    }

    [Fact]
    public void With_nothing_known_about_the_cast_the_section_is_left_out()
    {
        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void Roles_that_cant_be_read_leave_the_section_out_without_an_error()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void While_everyones_credits_are_still_to_come_the_section_is_left_out()
    {
        Service.Get(Path, Afterwards(wentOn: 0, pending: 5));

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void An_ended_show_says_how_many_went_on_to_another_main_role_after_the_finale()
    {
        var cut = Open(Afterwards());

        Assert.Equal("Where the cast went next", cut.Find("h2").TextContent);
        Assert.Equal($"2 of 5 went on to another main role after the finale ({Finale:MMMM yyyy}).", Text(cut.Find("h2 + p")));
        Assert.Equal("Main casts only, as TVmaze lists them: guest arcs and films don't appear.", Text(cut.Find("section > p:last-child")));
    }

    [Theory]
    [InlineData(2, "2 of 5 have taken another main role since it started (2013).")]
    [InlineData(1, "1 of 5 has taken another main role since it started (2013).")]
    [InlineData(0, "0 of 5 have taken another main role since it started (2013).")]
    public void A_running_show_says_how_many_have_taken_another_main_role_since_it_started(int wentOn, string sentence)
    {
        var cut = Open(Afterwards(ended: false, wentOn: wentOn));

        Assert.Equal("What the cast has done since", cut.Find("h2").TextContent);
        Assert.Equal(sentence, Text(cut.Find("h2 + p")));
    }

    [Theory]
    [InlineData(1, "1 member's credits aren't in yet.")]
    [InlineData(2, "2 members' credits aren't in yet.")]
    public void Credits_still_to_come_are_counted(int pending, string sentence)
    {
        var cut = Open(Afterwards(pending: pending));

        Assert.EndsWith($"({Finale:MMMM yyyy}). {sentence}", Text(cut.Find("h2 + p")), StringComparison.Ordinal);
    }

    [Fact]
    public void The_biggest_role_since_is_set_apart_with_who_they_play_in_it()
    {
        var cut = Open(Afterwards(biggest: new BiggestRole(Bryan, "Bryan Cranston", Role("Your Honor", 2020, YourHonor, "Michael Desiato"))));

        Assert.Equal("The biggest Bryan Cranston as Michael Desiato in Your Honor", Words(cut.Find(".afterwards-biggest")));
        Assert.Equal([$"people/{Bryan}", $"shows/{YourHonor}"], cut.FindAll(".afterwards-biggest a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void A_biggest_role_without_a_character_only_names_the_show()
    {
        var cut = Open(Afterwards(biggest: new BiggestRole(Aaron, "Aaron Paul", Role("Westworld", 2020))));

        Assert.Equal("The biggest Aaron Paul in Westworld", Words(cut.Find(".afterwards-biggest")));
        Assert.Empty(cut.FindAll(".afterwards-biggest a[href^='shows/']"));
    }

    [Fact]
    public void Without_a_biggest_role_none_is_set_apart()
    {
        var cut = Open(Afterwards());

        Assert.Empty(cut.FindAll(".afterwards-biggest"));
    }

    [Fact]
    public void Each_member_with_a_role_since_is_listed_with_who_they_played_here_and_the_roles_with_their_years()
    {
        var cut = Open(Afterwards());

        Assert.Equal(["Bryan Cranston (Walter White) Your Honor 2020 Sneaky Pete & Co", "Aaron Paul Westworld 2020"], cut.FindAll(".afterwards > li").Select(Words));
        Assert.Equal(["Your Honor 2020", "Sneaky Pete & Co", "Westworld 2020"], Texts(cut, ".afterwards .role"));
    }

    [Fact]
    public void A_role_in_the_catalog_links_to_its_show_and_one_that_isnt_links_to_a_search_for_it()
    {
        var cut = Open(Afterwards());

        Assert.Equal([$"shows/{YourHonor}", "search?q=Sneaky%20Pete%20%26%20Co", "search?q=Westworld"], cut.FindAll(".afterwards .role a").Select(a => a.GetAttribute("href")));
        Assert.Equal("Not in the catalog yet; search imports it", cut.FindAll(".afterwards .role a")[1].GetAttribute("title"));
    }

    [Fact]
    public void Those_with_no_role_since_are_named_once_their_credits_are_in()
    {
        var cut = Open(Afterwards(pending: 1));

        // Dean Norris' credits aren't in yet: he may still have one.
        Assert.Contains("No other main role since: Anna Gunn, RJ Mitte.", Texts(cut, "section > p"));
    }

    [Fact]
    public void A_cast_that_all_went_on_has_no_one_to_name_as_without_a_role()
    {
        var cut = Open(Afterwards(cast: Cast[..2]));

        Assert.DoesNotContain("No other main role since", cut.Markup);
    }

    [Fact]
    public void A_cast_none_of_whom_went_on_is_still_said_once_the_credits_are_in()
    {
        var cut = Open(Afterwards(wentOn: 0, cast: Cast[2..4]));

        Assert.Equal($"0 of 5 went on to another main role after the finale ({Finale:MMMM yyyy}).", Text(cut.Find("h2 + p")));
        Assert.Empty(cut.FindAll(".afterwards > li"));
        Assert.Contains("No other main role since: Anna Gunn, RJ Mitte.", Texts(cut, "section > p"));
    }
}
