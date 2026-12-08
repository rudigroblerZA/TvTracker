using Bunit;
using TvTracker;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// A show's cast: everyone with who they play, and for a member with "known faces" on, where they have seen each
/// actor before, with the cast narrowed to those on request. The cast shows whatever becomes of that extra.
/// </summary>
public class CastSectionTests : PageTests
{
    private static readonly Guid Show = Guid.NewGuid(), Evangeline = Guid.NewGuid(), Josh = Guid.NewGuid(), Lost = Guid.NewGuid(), Fringe = Guid.NewGuid(), Other = Guid.NewGuid();

    private static readonly string Path = $"analytics/api/v1/shows/{Show}/known-faces";

    private static readonly CastMember[] Cast =
    [
        new("Evangeline Lilly", "Kate Austen", null, Evangeline),
        new("Josh Holloway", "Sawyer", null, Josh, 3),
        new("A Voice", null, null, Guid.Empty, 2)
    ];

    private static KnownFrom From(Guid show, string title, string? character = null, bool caughtUp = true) => new(show, title, null, character, 3, 10, caughtUp);

    private static KnownFaces Known(params KnownFace[] people) => new(Show, Cast.Length, people);

    private static KnownFace Face(Guid person, params KnownFrom[] from) => new(person, "", null, from);

    private IRenderedComponent<CastSection> Open() => Render<CastSection>(p => p.Add(s => s.ShowId, Show).Add(s => s.Cast, Cast));

    /// <summary>
    /// The cast as a member with known faces on finds it, once where they know them from has been read.
    /// </summary>
    private IRenderedComponent<CastSection> OpenKnowing(KnownFaces known)
    {
        SignIn();
        FlagsOn.Add(FeatureFlags.KnownFaces);
        Service.Get(Path, known);
        var cut = Open();
        cut.WaitForElement(".known-from");
        return cut;
    }

    [Fact]
    public void A_visitor_sees_the_cast_with_who_they_play_and_nothing_is_asked_about_them()
    {
        var cut = Open();

        Assert.Equal("Cast", cut.Find("h2").TextContent);
        Assert.Equal(["Evangeline Lilly", "Josh Holloway", "A Voice"], Texts(cut, ".cast li strong"));
        Assert.Equal(["Kate Austen", "Sawyer", ""], Texts(cut, ".cast li > span.muted"));
        // Someone the catalog has no page for is named without a link.
        Assert.Equal([$"people/{Evangeline}", $"people/{Josh}"], cut.FindAll(".cast li a").Select(a => a.GetAttribute("href")));
        Assert.Empty(cut.FindAll(".known-filter, .known-from"));
        Assert.DoesNotContain($"GET {Path}", Service.Calls);
    }

    [Fact]
    public void A_member_without_known_faces_on_sees_the_same_and_nothing_is_asked()
    {
        SignIn();

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".cast li").Count));
        Assert.Empty(cut.FindAll(".known-filter, .known-from"));
        Assert.DoesNotContain($"GET {Path}", Service.Calls);
    }

    [Fact]
    public void With_character_trails_on_a_character_played_in_several_shows_links_to_its_trail()
    {
        FlagsOn.Add(FeatureFlags.CharacterTrail);

        var cut = Open();

        var trail = cut.WaitForElement(".cast li a[title]");
        Assert.Equal(($"people/{Josh}/characters/{Show}", "Sawyer", "Every show they play Sawyer in"), (trail.GetAttribute("href"), trail.TextContent, trail.GetAttribute("title")));
        Assert.Equal("Josh Holloway Sawyer · 3 shows", Words(cut.FindAll(".cast li")[1]));
        // One show only, or no page to link to: the character is only named.
        Assert.Single(cut.FindAll(".cast li a[title]"));
    }

    [Fact]
    public void A_member_is_told_where_they_know_an_actor_from_and_who_they_played_there()
    {
        var cut = OpenKnowing(Known(
            Face(Evangeline, From(Lost, "Lost", "Kate")),
            Face(Josh, From(Lost, "Lost"), From(Fringe, "Fringe", "Olivia"), From(Other, "Colony"))));

        Assert.Equal(["You know them from Lost as Kate", "You know them from Lost, Fringe as Olivia and Colony"], Texts(cut, ".known-from"));
        Assert.Equal($"shows/{Lost}", cut.Find(".known-from a").GetAttribute("href"));
    }

    [Fact]
    public void A_show_the_member_is_partway_through_says_how_far_they_are()
    {
        var cut = OpenKnowing(Known(Face(Evangeline, From(Lost, "Lost", "Kate", caughtUp: false))));

        Assert.Equal(["You know them from Lost as Kate (3 of 10 seen)"], Texts(cut, ".known-from"));
    }

    [Fact]
    public void Under_the_spoiler_shield_a_show_the_member_is_partway_through_isnt_named_until_they_ask()
    {
        FlagsOn.Add(FeatureFlags.SpoilerShield);
        Device.Preferences["spoiler-shield"] = "on";

        var cut = OpenKnowing(Known(Face(Evangeline, From(Lost, "Lost", "Kate", caughtUp: false), From(Fringe, "Fringe"))));

        cut.WaitForAssertion(() => Assert.Equal(["You know them from a show you're partway through and Fringe"], Texts(cut, ".known-from")));

        cut.Find(".known-from button.spoiler-hidden").Click();

        Assert.Equal(["You know them from Lost as Kate (3 of 10 seen) and Fringe"], Texts(cut, ".known-from"));
    }

    [Theory]
    [InlineData(1, "1 you know")]
    [InlineData(2, "2 you know")]
    public void The_cast_can_be_narrowed_to_the_actors_the_member_knows_and_back(int known, string label)
    {
        KnownFace[] faces = [Face(Evangeline, From(Lost, "Lost")), Face(Josh, From(Lost, "Lost"))];
        var cut = OpenKnowing(Known(faces[..known]));
        Assert.Equal(["Everyone", label], Texts(cut, ".known-filter .chip"));
        Assert.Equal(["true", "false"], cut.FindAll(".known-filter .chip").Select(c => c.GetAttribute("aria-pressed")));

        cut.FindAll(".known-filter .chip")[1].Click();

        Assert.Equal(Cast[..known].Select(m => m.Name), Texts(cut, ".cast li strong"));
        Assert.Equal(["false", "true"], cut.FindAll(".known-filter .chip").Select(c => c.GetAttribute("aria-pressed")));

        cut.FindAll(".known-filter .chip")[0].Click();

        Assert.Equal(3, cut.FindAll(".cast li").Count);
        Assert.Equal(["true", "false"], cut.FindAll(".known-filter .chip").Select(c => c.GetAttribute("aria-pressed")));
    }

    [Fact]
    public void A_member_who_knows_no_one_in_it_gets_no_filter()
    {
        SignIn();
        FlagsOn.Add(FeatureFlags.KnownFaces);
        Service.Get(Path, Known());

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        Assert.Empty(cut.FindAll(".known-filter, .known-from"));
        Assert.Equal(3, cut.FindAll(".cast li").Count);
    }

    [Fact]
    public void Known_faces_that_cant_be_read_leave_the_cast_as_it_is_without_an_error()
    {
        SignIn();
        FlagsOn.Add(FeatureFlags.KnownFaces);
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        Assert.Equal(3, cut.FindAll(".cast li").Count);
        Assert.Empty(cut.FindAll(".known-filter, .known-from, [role=alert]"));
    }
}
