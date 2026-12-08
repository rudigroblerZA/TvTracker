using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// The main cast's ages at a show's latest episode (its finale, once ended): the median with the youngest and
/// oldest, who grew up on screen, and everyone's age as a bar. It is an extra: nothing shows for fewer than three
/// members with a birthday, or when it can't be read.
/// </summary>
public class CastAgesSectionTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid(), Millie = Guid.NewGuid();

    private static readonly string Path = $"catalog/api/v1/shows/{Show}/cast-ages";

    private static readonly DateOnly First = new(2016, 7, 15), Last = new(2025, 12, 31);

    private static readonly CastAge[] Members =
    [
        new(Millie, "Millie Bobby Brown", "Eleven", null, 21, 12, true, null),
        new(Guid.NewGuid(), "Winona Ryder", "Joyce", null, 54, 44, false, null),
        new(Guid.NewGuid(), "David Harbour", null, null, 50, 41, false, null)
    ];

    private static CastAges Ages(bool ended = true, int? median = 50, IReadOnlyList<CastAge>? members = null) => new(Show, First, Last, ended, median, members ?? Members);

    private IRenderedComponent<CastAgesSection> Open()
    {
        var cut = Render<CastAgesSection>(p => p.Add(s => s.ShowId, Show));
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    private IRenderedComponent<CastAgesSection> Open(CastAges ages)
    {
        Service.Get(Path, ages);
        var cut = Open();
        cut.WaitForElement("h2");
        return cut;
    }

    [Fact]
    public void With_no_ages_for_the_show_the_section_is_left_out()
    {
        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void Ages_that_cant_be_read_leave_the_section_out_without_an_error()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void Two_members_with_a_birthday_are_too_few_to_show()
    {
        Service.Get(Path, Ages(members: Members[..2]));

        var cut = Open();

        Assert.Empty(cut.Markup.Trim());
    }

    [Theory]
    [InlineData(true, "the finale")]
    [InlineData(false, "the latest episode")]
    public void It_gives_the_median_age_at_the_last_episode_with_the_youngest_and_the_oldest(bool ended, string at)
    {
        var cut = Open(Ages(ended));

        Assert.Equal("Cast ages", cut.Find("h2").TextContent);
        Assert.Equal($"At {at} ({Last:d MMM yyyy}) the cast's median age was 50: Millie Bobby Brown the youngest at 21, Winona Ryder the oldest at 54.",
            Text(cut.Find("h2 + p")));
    }

    [Theory]
    [InlineData(true, "the finale")]
    [InlineData(false, "the latest episode")]
    public void Without_a_median_it_only_says_when_the_ages_are_from(bool ended, string at)
    {
        var cut = Open(Ages(ended, median: null));

        Assert.Equal($"Ages at {at} ({Last:d MMM yyyy}).", Text(cut.Find("h2 + p")));
    }

    [Fact]
    public void The_youngest_and_oldest_are_among_the_living()
    {
        var cut = Open(Ages(members: [.. Members, new CastAge(Guid.NewGuid(), "An Elder", null, null, 81, 72, false, new DateOnly(2024, 2, 1))]));

        Assert.EndsWith("Winona Ryder the oldest at 54.", Text(cut.Find("h2 + p")), StringComparison.Ordinal);
        Assert.Equal("died 2024, 81", Text(cut.FindAll(".age-value")[3]));
    }

    [Fact]
    public void Those_who_grew_up_on_screen_are_named_with_their_ages_at_the_start_and_now()
    {
        var cut = Open(Ages());

        Assert.Equal("Grew up on screen: Millie Bobby Brown (12 → 21) · from the first episode in 2016, if they were there from the start", Text(cut.Find("h2 + p + p")));
    }

    [Fact]
    public void With_no_one_who_grew_up_on_screen_that_goes_unsaid()
    {
        var cut = Open(Ages(members: [Members[1], Members[2], Members[1] with { PersonId = Guid.NewGuid(), Name = "Sean Astin" }]));

        Assert.DoesNotContain("Grew up on screen", cut.Markup);
    }

    [Fact]
    public void Everyone_is_listed_with_who_they_play_and_their_age_as_a_bar_against_the_oldest()
    {
        var cut = Open(Ages());

        Assert.Equal(["Millie Bobby Brown as Eleven", "Winona Ryder as Joyce", "David Harbour"], Texts(cut, ".age-text"));
        Assert.Equal(["21", "54", "50"], Texts(cut, ".age-value"));
        Assert.Equal(["width: 39%", "width: 100%", "width: 93%"], cut.FindAll(".age-bar").Select(b => b.GetAttribute("style")));
        Assert.Equal($"people/{Millie}", cut.Find(".age-text a").GetAttribute("href"));
        Assert.Equal("From TVmaze's birthdays, for the main cast as it is today; anyone without a birthday is left out.", Text(cut.Find("section > p:last-child")));
    }
}
