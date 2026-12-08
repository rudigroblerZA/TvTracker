using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// Who made a show, beyond the one creator <see cref="ShowInsightsPanelTests"/> reads in the panel: which of the
/// prolific people are featured, what is said of a career, the other shows of theirs here, and the creators who
/// are only named.
/// </summary>
public class ShowMadeByTests : PageTests
{
    private static readonly Guid Sheridan = Guid.NewGuid(), Linson = Guid.NewGuid();

    private static Creative Person(string name, string[] roles, Career? career = null, Guid? id = null, params ShowRef[] others) =>
        new(id ?? Guid.NewGuid(), name, null, roles, career, others);

    private static Career Prolific(int shows, int created = 0, int produced = 0, params string[] notable) => new(shows, created, produced, true, notable);

    private static readonly string[] Creator = ["Creator"], Producer = ["Executive Producer"], Both = ["Creator", "Executive Producer"], Developer = ["Developer"];

    private IRenderedComponent<ShowMadeBy> Open(params Creative[] creatives) => Render<ShowMadeBy>(p => p.Add(m => m.Creatives, creatives));

    private static List<string> Featured(IRenderedComponent<ShowMadeBy> cut) => [.. cut.FindAll(".made-by-person strong").Select(s => s.TextContent)];

    [Fact]
    public void With_no_one_known_nothing_is_said()
    {
        Assert.Empty(Render<ShowMadeBy>().Markup.Trim());
        Assert.Empty(Open().Markup.Trim());
        // A producer with a short career is neither featured nor a creator to name.
        Assert.Empty(Open(Person("A Producer", Producer, new Career(2, 0, 2, false, []))).Markup.Trim());
    }

    [Fact]
    public void A_prolific_creator_is_featured_with_their_roles_and_what_they_have_made()
    {
        var cut = Open(Person("Taylor Sheridan", Both, Prolific(11, 9, 11, "Landman", "Tulsa King"), Sheridan));

        Assert.Equal(["From a prolific creator", "· creator and executive producer", "Known for Landman, Tulsa King"], Texts(cut, ".made-by-person .muted.small"));
        Assert.Equal(["11 shows behind the camera (created 9, executive producer on 11)"], Texts(cut, ".made-by-person div.small:not(.muted):not(.poster)"));
        Assert.Equal($"people/{Sheridan}", cut.Find(".made-by-person a").GetAttribute("href"));
        // Featured, so not named again below.
        Assert.DoesNotContain("Created by", cut.Markup);
    }

    [Theory]
    [InlineData(9, 0, "11 shows behind the camera (created 9)")]
    [InlineData(0, 11, "11 shows behind the camera (executive producer on 11)")]
    [InlineData(0, 0, "11 shows behind the camera")]
    public void A_career_says_only_the_parts_it_has(int created, int produced, string career)
    {
        var cut = Open(Person("Taylor Sheridan", Both, Prolific(11, created, produced)));

        Assert.Equal([career], Texts(cut, ".made-by-person div.small:not(.muted):not(.poster)"));
        Assert.DoesNotContain("Known for", cut.Markup);
    }

    [Fact]
    public void A_prolific_producer_who_didnt_create_it_is_called_a_producer()
    {
        var cut = Open(Person("Dick Wolf", Producer, Prolific(40, 12, 40)));

        Assert.Equal("From a prolific producer", Text(cut.Find(".made-by-person .muted.small")));
    }

    [Fact]
    public void Someone_who_developed_it_counts_as_its_creator()
    {
        var cut = Open(Person("Ronald D. Moore", Developer, Prolific(8, 5, 8)), Person("Glen A. Larson", Developer));

        Assert.Equal("From a prolific creator", Text(cut.Find(".made-by-person .muted.small")));
        Assert.Equal("Created by Glen A. Larson", Text(cut.Find("p.muted")));
    }

    [Fact]
    public void No_more_than_five_shows_they_are_known_for_are_named()
    {
        var cut = Open(Person("Dick Wolf", Producer, Prolific(40, 12, 40, "One", "Two", "Three", "Four", "Five", "Six")));

        Assert.Equal("Known for One, Two, Three, Four, Five", Text(cut.FindAll(".made-by-person .muted.small")[2]));
    }

    [Fact]
    public void Their_other_shows_here_are_linked_four_of_them_and_the_rest_counted()
    {
        ShowRef[] others = [.. Enumerable.Range(1, 6).Select(n => new ShowRef(Guid.NewGuid(), $"Show {n}"))];

        var cut = Open(Person("Dick Wolf", Producer, Prolific(40, 12, 40), null, others));

        Assert.Equal("In Couch Club: Show 1, Show 2, Show 3, Show 4 and 2 more", Text(cut.FindAll(".made-by-person div.small:not(.muted):not(.poster)")[1]));
        Assert.Equal(others[..4].Select(o => $"shows/{o.Id}"), cut.FindAll(".made-by-person div.small a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void A_few_other_shows_are_all_linked_and_none_are_counted()
    {
        var cut = Open(Person("Dick Wolf", Producer, Prolific(40, 12, 40), null, new ShowRef(Guid.NewGuid(), "Law & Order"), new ShowRef(Guid.NewGuid(), "Chicago Fire")));

        Assert.Equal("In Couch Club: Law & Order, Chicago Fire", Text(cut.FindAll(".made-by-person div.small:not(.muted):not(.poster)")[1]));
    }

    [Fact]
    public void Of_several_prolific_people_the_most_prolific_is_featured_with_any_other_prolific_creator()
    {
        var cut = Open(
            Person("A Lesser Producer", Producer, Prolific(12, 0, 12)),
            Person("Derek Haas", Creator, Prolific(9, 4, 9)),
            Person("Dick Wolf", Producer, Prolific(40, 12, 40)),
            Person("Michael Brandt", Creator));

        Assert.Equal(["Dick Wolf", "Derek Haas"], Featured(cut));
        Assert.Equal("Created by Michael Brandt", Text(cut.Find("p.muted")));
    }

    [Theory]
    [InlineData(1, "Created by John Linson")]
    [InlineData(2, "Created by John Linson and Ann Biderman")]
    [InlineData(3, "Created by John Linson, Ann Biderman and David Milch")]
    public void The_creators_who_arent_featured_are_named_as_a_sentence_lists_them(int count, string sentence)
    {
        Creative[] creators = [Person("John Linson", Creator, null, Linson), Person("Ann Biderman", Creator), Person("David Milch", Creator, new Career(3, 3, 3, false, []))];

        var cut = Open(creators[..count]);

        Assert.Equal(sentence, Text(cut.Find("p.muted")));
        Assert.Equal($"people/{Linson}", cut.Find("p.muted a").GetAttribute("href"));
        Assert.Empty(cut.FindAll(".made-by"));
    }
}
