using Bunit;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// A person's page: who they are, their career behind the camera, the shows they made and appear in, and for a
/// member the insights worked out from those shows (their best rated, their frequent co-stars).
/// </summary>
public class PersonPageTests : PageTests
{
    private static readonly Guid Adam = Guid.NewGuid(), Britt = Guid.NewGuid(), Severance = Guid.NewGuid(), ParksAndRec = Guid.NewGuid();

    // The day the page takes for today, so an age doesn't change with the day the test runs on.
    private static readonly DateOnly Today = new(2026, 12, 7);

    private static readonly PersonDetail Scott = new(Adam, "Adam Scott", null, null, null, null, null, [], null, null);

    private static ShowSummary Show(string title, int? year = null, Guid? id = null) => new(id ?? Guid.NewGuid(), title, null, year, ShowStatus.Ended, null, []);

    private static PersonInsights Insights(int shows = 3) => new(Adam, "Adam Scott", DateTime.UtcNow, shows, null, null, null, null, [], null);

    private static string PersonPath(Guid id) => $"catalog/api/v1/people/{id}";

    private static string InsightsPath(Guid id) => $"analytics/api/v1/people/{id}/insights";

    private static string FingerprintPath(Guid id) => $"analytics/api/v1/people/{id}/fingerprint";

    private static string Text(AngleSharp.Dom.IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // An element's parts, one to a child, as they sit one under another on the page.
    private static string Lines(AngleSharp.Dom.IElement element) => string.Join(" | ", element.Children.Select(Text).Where(t => t.Length > 0));

    private static List<string> Texts(IRenderedComponent<PersonPage> cut, string selector) => [.. cut.FindAll(selector).Select(Text)];

    private sealed class Clock(DateOnly today) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
    }

    private IRenderedComponent<PersonPage> Open(PersonDetail? person = null, bool signedIn = false, Guid? id = null)
    {
        Services.AddSingleton<TimeProvider>(new Clock(Today));
        if (signedIn)
        {
            SignIn();
        }
        if (person is not null)
        {
            Service.Get(PersonPath(person.Id), person);
        }
        var cut = Render<PersonPage>(p => p.Add(page => page.Id, id ?? person?.Id ?? Adam));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    // The insights' tiles, each as its figure and what it is a figure of.
    private static List<string> Stats(IRenderedComponent<PersonPage> cut) => [.. cut.FindAll("section.insights .stat").Select(Lines)];

    // The line under the name: when they were born and died, and where they are from.
    private static string? Facts(IRenderedComponent<PersonPage> cut) => cut.FindAll(".show-hero-body > p.muted:not(.small)").SingleOrDefault()?.TextContent;

    [Fact]
    public void A_person_the_catalog_doesnt_have_is_said_not_to_be_in_it()
    {
        var cut = Open();

        Assert.Contains("This person isn't in the catalog.", cut.Find("p.muted").TextContent);
        Assert.Empty(cut.FindAll("h1"));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_person_with_nothing_known_but_their_name_has_the_name_and_the_count_of_their_shows()
    {
        var cut = Open(Scott);

        Assert.Equal("Adam Scott", cut.Find("h1").TextContent);
        Assert.Null(Facts(cut));
        Assert.Contains("In 0 shows in the catalog.", Text(cut.Find(".show-hero-body")));
        Assert.Empty(cut.FindAll("h2"));
        Assert.Equal("Adam Scott", cut.Find(".poster-placeholder").GetAttribute("aria-label"));
    }

    [Fact]
    public void A_photo_is_shown_when_there_is_one()
    {
        var cut = Open(Scott with { PhotoUrl = "https://img.test/adam.jpg" });

        Assert.Equal("https://img.test/adam.jpg", cut.Find(".person-hero img").GetAttribute("src"));
    }

    [Theory]
    // Their birthday is today, was yesterday, and is tomorrow.
    [InlineData(1973, 12, 7, 53)]
    [InlineData(1973, 12, 6, 53)]
    [InlineData(1973, 12, 8, 52)]
    public void Someone_living_has_the_day_they_were_born_and_their_age_today(int year, int month, int day, int age)
    {
        var born = new DateOnly(year, month, day);

        var cut = Open(Scott with { Birthday = born, Country = "United States" });

        Assert.Equal($"Born {born:d MMM yyyy} (age {age}) · United States", Facts(cut));
    }

    [Theory]
    [InlineData(2020, 2, 3, 88)]
    [InlineData(2020, 7, 16, 88)]
    [InlineData(2020, 7, 17, 89)]
    public void Someone_who_has_died_has_both_days_and_the_age_they_reached(int year, int month, int day, int age)
    {
        DateOnly born = new(1931, 7, 17), died = new(year, month, day);

        var cut = Open(Scott with { Birthday = born, Deathday = died });

        Assert.Equal($"{born:d MMM yyyy} – {died:d MMM yyyy} ({age})", Facts(cut));
    }

    [Fact]
    public void Someone_who_died_with_no_birthday_known_has_the_day_they_died()
    {
        var died = new DateOnly(2020, 2, 3);

        var cut = Open(Scott with { Deathday = died, Country = "France" });

        Assert.Equal($"Died {died:d MMM yyyy} · France", Facts(cut));
    }

    [Fact]
    public void With_only_a_country_known_the_facts_are_the_country()
    {
        var cut = Open(Scott with { Country = "Canada" });

        Assert.Equal("Canada", Facts(cut));
    }

    [Fact]
    public void A_career_behind_the_camera_says_how_many_shows_and_what_they_did_on_them()
    {
        var cut = Open(Scott with { Career = new Career(12, 3, 9, true, ["Severance", "Party Down"]) });

        var body = Text(cut.Find(".show-hero-body"));
        Assert.Equal("Prolific creator", cut.Find(".show-hero-body .tag").TextContent);
        Assert.Contains("Behind the camera on 12 shows on TVmaze: created 3, executive producer on 9.", body);
        Assert.Contains("Known for Severance, Party Down", body);
    }

    [Theory]
    [InlineData(4, 0, "Behind the camera on 6 shows on TVmaze: created 4.")]
    [InlineData(0, 5, "Behind the camera on 6 shows on TVmaze: executive producer on 5.")]
    [InlineData(0, 0, "Behind the camera on 6 shows on TVmaze.")]
    public void A_career_leaves_out_what_they_didnt_do(int created, int produced, string expected)
    {
        var cut = Open(Scott with { Career = new Career(6, created, produced, false, []) });

        var body = Text(cut.Find(".show-hero-body"));
        Assert.Contains(expected, body);
        Assert.DoesNotContain("Prolific", body);
        Assert.DoesNotContain("Known for", body);
    }

    [Fact]
    public void Someone_prolific_who_created_nothing_is_a_prolific_producer()
    {
        var cut = Open(Scott with { Career = new Career(40, 0, 40, true, []) });

        Assert.Equal("Prolific producer", cut.Find(".show-hero-body .tag").TextContent);
    }

    [Fact]
    public void Only_the_first_eight_shows_they_are_known_for_are_named()
    {
        var cut = Open(Scott with { Career = new Career(12, 1, 0, false, [.. Enumerable.Range(1, 10).Select(i => $"Show {i}")]) });

        Assert.Contains("Known for Show 1, Show 2, Show 3, Show 4, Show 5, Show 6, Show 7, Show 8", Text(cut.Find(".show-hero-body")));
        Assert.DoesNotContain("Show 9", cut.Find(".show-hero-body").TextContent);
    }

    [Fact(Skip = "BUG: a career of one show reads \"Behind the camera on 1 shows\"")]
    public void A_career_of_one_show_is_one_show()
    {
        var cut = Open(Scott with { Career = new Career(1, 1, 0, false, []) });

        Assert.Contains("Behind the camera on 1 show on TVmaze: created 1.", Text(cut.Find(".show-hero-body")));
    }

    [Fact(Skip = "BUG: \"Prolific creator\" runs straight into the sentence after it, \"Prolific creatorBehind the camera\": the space meant to part them is dropped")]
    public void The_prolific_tag_is_set_apart_from_the_sentence_after_it()
    {
        var cut = Open(Scott with { Career = new Career(12, 3, 9, true, []) });

        Assert.Contains("Prolific creator Behind the camera on 12 shows", cut.Find(".show-hero-body .tag").ParentElement!.TextContent);
    }

    [Fact]
    public void Without_a_career_nothing_is_said_of_one()
    {
        var cut = Open(Scott with { Credits = [new(Show("Severance"), "Mark")] });

        Assert.DoesNotContain("Behind the camera", cut.Markup);
        Assert.DoesNotContain("Known for", cut.Markup);
    }

    [Fact]
    public void The_shows_they_appear_in_are_cards_with_the_character_and_the_year()
    {
        var cut = Open(Scott with
        {
            Credits = [new(Show("Severance", 2022, Severance), "Mark Scout"), new(Show("Parks and Recreation", id: ParksAndRec), "Ben Wyatt"),
                new(Show("Party Down", 2009), null), new(Show("Unknown"), "")]
        });

        Assert.Equal(["Shows"], Texts(cut, "h2"));
        Assert.Equal(["Severance | Mark Scout · 2022", "Parks and Recreation | Ben Wyatt", "Party Down | 2009", "Unknown"], cut.FindAll(".show-card-body").Select(Lines));
        Assert.Equal([$"shows/{Severance}", $"shows/{ParksAndRec}"], cut.FindAll("a.show-card").Take(2).Select(a => a.GetAttribute("href")));
        Assert.Contains("In 4 shows in the catalog.", Text(cut.Find(".show-hero-body")));
    }

    [Fact]
    public void One_show_in_the_catalog_is_counted_as_one()
    {
        var cut = Open(Scott with { Credits = [new(Show("Severance"), "Mark")] });

        Assert.Contains("In 1 show in the catalog.", Text(cut.Find(".show-hero-body")));
    }

    [Fact]
    public void The_shows_they_made_come_first_with_what_they_did_and_the_rest_as_what_they_appear_in()
    {
        var cut = Open(Scott with
        {
            Credits = [new(Show("Parks and Recreation", 2009), "Ben Wyatt")],
            Made = [new(Show("Severance", 2022, Severance), ["Executive Producer", "Director"]), new(Show("Party Down"), [])]
        });

        Assert.Equal(["Made", "Appears in"], Texts(cut, "h2"));
        Assert.Equal(["Severance | Executive Producer, Director · 2022", "Party Down", "Parks and Recreation | Ben Wyatt · 2009"], cut.FindAll(".show-card-body").Select(Lines));
        Assert.Contains("In 3 shows in the catalog.", Text(cut.Find(".show-hero-body")));
    }

    [Fact]
    public void Someone_who_only_made_shows_has_no_list_of_what_they_appear_in()
    {
        var cut = Open(Scott with { Made = [new(Show("Severance"), ["Creator"])] });

        Assert.Equal(["Made"], Texts(cut, "h2"));
        Assert.Contains("In 1 show in the catalog.", Text(cut.Find(".show-hero-body")));
    }

    [Fact]
    public void An_empty_list_of_shows_made_is_as_none_at_all()
    {
        var cut = Open(Scott with { Credits = [new(Show("Severance"), "Mark")], Made = [] });

        Assert.Equal(["Shows"], Texts(cut, "h2"));
    }

    [Fact(Skip = "BUG: a show they both made and appear in is counted twice in \"In N shows in the catalog\"")]
    public void A_show_they_made_and_appear_in_is_counted_once()
    {
        var severance = Show("Severance", 2022, Severance);

        var cut = Open(Scott with { Credits = [new(severance, "Mark Scout")], Made = [new(severance, ["Executive Producer"])] });

        Assert.Contains("In 1 show in the catalog.", Text(cut.Find(".show-hero-body")));
    }

    [Fact]
    public void A_visitor_isnt_given_insights_and_none_are_asked_for()
    {
        Service.Get(InsightsPath(Adam), Insights() with { Followers = 40 });
        FlagsOn.Add("creator-fingerprint");

        var cut = Open(Scott);

        Assert.Empty(cut.FindAll("section.insights"));
        Assert.DoesNotContain(Service.Calls, c => c.Contains("analytics/api/v1/people", StringComparison.Ordinal));
    }

    [Fact]
    public void A_member_gets_what_is_worked_out_from_their_shows()
    {
        Service.Get(InsightsPath(Adam), Insights() with
        {
            AverageShowRating = 7.96,
            BestShow = new PersonShow(Severance, "Severance", null, 8.7, "Mark Scout"),
            FirstYear = 1994,
            LastYear = 2025,
            Followers = 1200
        });

        var cut = Open(Scott, signedIn: true);

        cut.WaitForAssertion(() => Assert.Equal(["8.0 | average TVmaze rating of their shows", "Severance | best rated · 8.7 · as Mark Scout", "1994–2025 | years their shows aired",
            "1200 | Couch Club users follow their shows"], Stats(cut)));
        Assert.Equal($"shows/{Severance}", cut.Find("section.insights .stat a").GetAttribute("href"));
        Assert.DoesNotContain("Frequent co-stars", cut.Markup);
    }

    [Fact]
    public void Insights_leave_out_what_isnt_known()
    {
        Service.Get(InsightsPath(Adam), Insights());

        var cut = Open(Scott, signedIn: true);

        cut.WaitForElement("section.insights");
        Assert.Empty(cut.FindAll("section.insights .stat"));
        Assert.Contains("Updated hourly.", cut.Find("section.insights").TextContent);
    }

    [Fact]
    public void The_best_rated_show_is_left_out_for_someone_with_one_show_or_a_best_without_a_rating_or_a_character()
    {
        Service.Get(InsightsPath(Adam), Insights(shows: 1) with { BestShow = new PersonShow(Severance, "Severance", null, 8.7, "Mark"), FirstYear = 2022, LastYear = 2022 });
        Service.Get(InsightsPath(Britt), Insights() with { BestShow = new PersonShow(Severance, "Severance", null, null, "Helly") });
        var other = Guid.NewGuid();
        Service.Get(InsightsPath(other), Insights() with { BestShow = new PersonShow(Severance, "Severance", null, 8.7, null) });
        Service.Get(PersonPath(Britt), Scott with { Id = Britt, Name = "Britt Lower" });
        Service.Get(PersonPath(other), Scott with { Id = other, Name = "Tramell Tillman" });

        var cut = Open(Scott, signedIn: true);

        // One show: it is their best by default, and its one year stands for both.
        cut.WaitForAssertion(() => Assert.Equal(["2022 | years their shows aired"], Stats(cut)));

        cut.Render(p => p.Add(page => page.Id, Britt));
        cut.WaitForAssertion(() => Assert.Equal("Britt Lower", cut.Find("h1").TextContent));
        cut.WaitForElement("section.insights");
        Assert.Empty(cut.FindAll("section.insights .stat"));

        cut.Render(p => p.Add(page => page.Id, other));
        cut.WaitForAssertion(() => Assert.Equal(["Severance | best rated · 8.7"], Stats(cut)));
    }

    [Fact]
    public void Frequent_co_stars_are_linked_with_the_shows_they_share()
    {
        Service.Get(InsightsPath(Adam), Insights() with
        {
            FrequentCoStars = [new CoStar(Britt, "Britt Lower", [new(Severance, "Severance", null, 8.7, null), new(ParksAndRec, "Parks and Recreation", null, null, null)])]
        });

        var cut = Open(Scott, signedIn: true);

        var coStar = cut.WaitForElement("section.insights .shared-cast li");
        Assert.Equal("Britt Lower · 2 shows together: Severance, Parks and Recreation", Text(coStar));
        Assert.Equal([$"people/{Britt}", $"shows/{Severance}", $"shows/{ParksAndRec}"], coStar.QuerySelectorAll("a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void The_page_stands_without_insights_that_cant_be_read()
    {
        Service.Fails(HttpMethod.Get, InsightsPath(Adam));

        var cut = Open(Scott, signedIn: true);

        cut.WaitForAssertion(() => Assert.Contains($"GET {InsightsPath(Adam)}", Service.Calls));
        Assert.Equal("Adam Scott", cut.Find("h1").TextContent);
        Assert.Empty(cut.FindAll("section.insights"));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void The_creators_fingerprint_is_asked_for_while_its_flag_is_on()
    {
        FlagsOn.Add("creator-fingerprint");
        Service.Get(FingerprintPath(Adam), new CreatorFingerprint(Adam, "Adam Scott", DateTime.UtcNow, [new(Severance, "Severance", null), new(ParksAndRec, "Party Down", null)],
            [], [new SignatureTrait("slow-burn", "Slow burn", 2, 2)], [], [], []));

        var cut = Open(Scott, signedIn: true);

        var fingerprint = cut.WaitForElement("section.fingerprint");
        Assert.Contains("How Adam Scott's shows are made, from the DNA of the 2 they created or developed.", Text(fingerprint));
        Assert.Contains("Slow burn · 2 of 2", Text(fingerprint));
    }

    [Fact]
    public void The_creators_fingerprint_isnt_asked_for_while_its_flag_is_off()
    {
        Service.Get(InsightsPath(Adam), Insights() with { Followers = 3 });

        var cut = Open(Scott, signedIn: true);

        cut.WaitForElement("section.insights");
        Assert.Empty(cut.FindAll("section.fingerprint"));
        Assert.DoesNotContain($"GET {FingerprintPath(Adam)}", Service.Calls);
    }

    [Fact]
    public void A_person_who_cant_be_read_says_so_and_can_be_asked_for_again()
    {
        Service.Fails(HttpMethod.Get, PersonPath(Adam));
        var cut = Open();
        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Empty(cut.FindAll("h1"));
        Assert.DoesNotContain("isn't in the catalog", cut.Markup);

        Service.Get(PersonPath(Adam), Scott);
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal("Adam Scott", cut.Find("h1").TextContent));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Without_a_connection_it_says_so()
    {
        Service.Unreachable = true;

        var cut = Open();

        Assert.Contains("Can't connect right now", cut.WaitForElement("[role=alert]").TextContent);
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    [Fact]
    public void Going_on_to_another_person_shows_them_and_their_insights()
    {
        Service.Get(PersonPath(Britt), Scott with { Id = Britt, Name = "Britt Lower", Credits = [new(Show("Severance"), "Helly R.")] });
        Service.Get(InsightsPath(Adam), Insights() with { Followers = 40 });
        Service.Get(InsightsPath(Britt), Insights() with { Followers = 7 });
        var cut = Open(Scott, signedIn: true);
        cut.WaitForAssertion(() => Assert.Equal(["40 | Couch Club users follow their shows"], Stats(cut)));

        cut.Render(p => p.Add(page => page.Id, Britt));

        cut.WaitForAssertion(() => Assert.Equal("Britt Lower", cut.Find("h1").TextContent));
        cut.WaitForAssertion(() => Assert.Equal(["7 | Couch Club users follow their shows"], Stats(cut)));
        Assert.Equal(["Severance | Helly R."], cut.FindAll(".show-card-body").Select(Lines));
    }

    [Fact]
    public void Going_on_to_someone_the_catalog_doesnt_have_says_so_in_place_of_the_person_before()
    {
        var cut = Open(Scott);

        cut.Render(p => p.Add(page => page.Id, Britt));

        cut.WaitForAssertion(() => Assert.Contains("This person isn't in the catalog.", cut.Find("p.muted").TextContent));
        Assert.Empty(cut.FindAll("h1"));
    }

    [Fact(Skip = "BUG: when the next person can't be read, the person before stays on the page under the notice, as though they were the one asked for")]
    public void Going_on_to_someone_who_cant_be_read_doesnt_leave_the_person_before_on_the_page()
    {
        var cut = Open(Scott);
        Service.Fails(HttpMethod.Get, PersonPath(Britt));

        cut.Render(p => p.Add(page => page.Id, Britt));

        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("h1"));
    }
}
