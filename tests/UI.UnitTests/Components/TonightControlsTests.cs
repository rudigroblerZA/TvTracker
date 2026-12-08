using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// What tonight's plan is made for: who with, how long, what mood, one show or several. The controls show the
/// settings they are given and hand each change, with the settings it leaves alone, to the page.
/// <see cref="TonightTests"/> reads what the page then does with one.
/// </summary>
public class TonightControlsTests : PageTests
{
    private static readonly SocialPerson[] Friends = [new("bea", "Bea", 0, 0, true, true, false), new("cy", "Cy", 0, 0, true, false, false)];

    private readonly List<(int Minutes, string? Mood, bool OneShow, string? With)> changes = [];

    private IRenderedComponent<TonightControls> Open(int minutes = 120, string? mood = null, bool oneShow = false, string? with = null, IReadOnlyList<SocialPerson>? people = null) =>
        Render<TonightControls>(p => p.Add(c => c.Minutes, minutes).Add(c => c.Mood, mood).Add(c => c.OneShow, oneShow).Add(c => c.With, with).Add(c => c.People, people)
            .Add(c => c.OnChange, changes.Add));

    /// <summary>
    /// The chips of the field named <paramref name="field"/> ("Time", "Mood", "Shows").
    /// </summary>
    private static IElement[] Chips(IRenderedComponent<TonightControls> cut, string field) =>
        [.. cut.FindAll(".tonight-field").Single(f => f.QuerySelector(":scope > .strong")!.TextContent == field).QuerySelectorAll(".chip")];

    private static string[] Pressed(IRenderedComponent<TonightControls> cut, string field) =>
        [.. Chips(cut, field).Where(c => c.GetAttribute("aria-pressed") == "true").Select(c => c.TextContent)];

    private static IElement Chip(IRenderedComponent<TonightControls> cut, string field, string label) => Chips(cut, field).Single(c => c.TextContent == label);

    [Fact]
    public void The_time_asked_for_is_the_chip_marked_and_the_number_in_the_box()
    {
        var cut = Open(90);

        Assert.Equal(["30 min", "1 h", "1½ h", "2 h", "3 h"], Chips(cut, "Time").Select(c => c.TextContent));
        Assert.Equal(["1½ h"], Pressed(cut, "Time"));
        Assert.Equal("90", cut.Find("input[type=number]").GetAttribute("value"));
    }

    [Fact]
    public void A_time_that_is_none_of_the_chips_marks_none()
    {
        var cut = Open(75);

        Assert.Empty(Pressed(cut, "Time"));
        Assert.All(Chips(cut, "Time"), c => Assert.Equal("false", c.GetAttribute("aria-pressed")));
    }

    [Fact]
    public void Choosing_a_time_hands_it_on_with_the_rest_as_it_was()
    {
        var cut = Open(120, "dark intense crime drama", true, "bea", Friends);

        Chip(cut, "Time", "3 h").Click();

        Assert.Equal([(180, "dark intense crime drama", true, "bea")], changes);
    }

    [Fact]
    public void A_number_of_minutes_typed_is_handed_on_and_one_that_isnt_a_number_changes_nothing()
    {
        var cut = Open();

        cut.Find("input[type=number]").Change("75");
        cut.Find("input[type=number]").Change("soon");

        Assert.Equal([(75, null, false, null), (120, null, false, null)], changes);
    }

    [Fact]
    public void With_no_mood_anything_is_marked_and_the_moods_on_offer_are_listed()
    {
        var cut = Open();

        Assert.Equal(["Anything", "Light & funny", "Cosy", "Gripping", "Mind-bending", "Dark", "Heartfelt", "Action"], Chips(cut, "Mood").Select(c => c.TextContent));
        Assert.Equal(["Anything"], Pressed(cut, "Mood"));
        Assert.Equal("", cut.Find("input[type=text]").GetAttribute("value") ?? "");
    }

    [Fact]
    public void Choosing_a_mood_hands_on_what_the_chip_stands_for_and_anything_takes_the_mood_away()
    {
        var cut = Open(mood: "cosy comforting feel-good");
        Assert.Equal(["Cosy"], Pressed(cut, "Mood"));

        Chip(cut, "Mood", "Dark").Click();
        Chip(cut, "Mood", "Anything").Click();

        Assert.Equal([(120, "dark intense crime drama", false, null), (120, null, false, null)], changes);
    }

    [Fact]
    public void A_mood_in_the_members_own_words_is_handed_on_as_written()
    {
        var cut = Open();

        cut.Find("input[type=text]").Change("something cosy with a mystery");
        cut.Find("form").Submit();

        Assert.Equal([(120, "something cosy with a mystery", false, null)], changes);
    }

    [Fact]
    public void A_mood_that_is_none_of_the_chips_is_shown_back_in_the_box_and_marks_none()
    {
        var cut = Open(mood: "something cosy with a mystery");

        Assert.Equal("something cosy with a mystery", cut.Find("input[type=text]").GetAttribute("value"));
        Assert.Empty(Pressed(cut, "Mood"));
    }

    [Theory]
    [InlineData(false, "Mix it up")]
    [InlineData(true, "One show")]
    public void One_show_or_several_is_marked_and_choosing_the_other_hands_that_on(bool oneShow, string marked)
    {
        var cut = Open(oneShow: oneShow);
        Assert.Equal([marked], Pressed(cut, "Shows"));

        Chip(cut, "Shows", oneShow ? "Mix it up" : "One show").Click();

        Assert.Equal([(120, null, !oneShow, null)], changes);
    }

    [Fact]
    public void A_member_who_follows_no_one_isnt_asked_who_with()
    {
        Assert.Empty(Open().FindAll("select"));
        Assert.Empty(Open(people: []).FindAll("select"));
    }

    [Fact]
    public void The_people_followed_can_be_planned_with_and_choosing_one_hands_them_on()
    {
        var cut = Open(people: Friends);
        Assert.Equal("Watching", cut.Find("label[for=tonight-with]").TextContent);
        Assert.Equal(["On my own", "With Bea", "With Cy"], Texts(cut, "select option"));
        Assert.Equal("", cut.Find("select").GetAttribute("value") ?? "");

        cut.Find("select").Change("cy");

        Assert.Equal([(120, null, false, "cy")], changes);
    }

    [Fact]
    public void The_person_planned_with_is_the_one_chosen_and_going_back_to_alone_hands_on_no_one()
    {
        var cut = Open(with: "bea", people: Friends);
        Assert.Equal("bea", cut.Find("select").GetAttribute("value"));

        cut.Find("select").Change("");

        Assert.True(string.IsNullOrEmpty(Assert.Single(changes).With));
    }
}
