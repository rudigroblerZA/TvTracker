using System.Net;
using System.Net.Http.Json;
using Catalog.API.Apis;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;

namespace Catalog.IntegrationTests;

/// <summary>
/// The endpoints about where shows are set and who was born there, shows that share a title, what characters are
/// called, how episodes are titled, and holiday episodes, asked over HTTP (<see cref="CatalogApp"/>). A drama set in
/// Chicago and filmed in Toronto, with three older and foreign shows of the same name; a show set in two countries
/// whose episodes are numbered chapters; a sitcom with Halloween episodes; and a show named for the holiday.
/// </summary>
public sealed class PlacesNamesAndTitlesApiTests(CatalogApp app) : IClassFixture<CatalogApp>, IAsyncLifetime
{
    private static readonly Guid Lakeside = Guid.NewGuid(), Borderline = Guid.NewGuid(), QuietHours = Guid.NewGuid(), CornerShop = Guid.NewGuid(),
        HalloweenTales = Guid.NewGuid();

    private static readonly Guid Ines = Guid.NewGuid(), Kenji = Guid.NewGuid(), Lena = Guid.NewGuid(), Pia = Guid.NewGuid();
    private static readonly Guid TrickOrTreat = Guid.NewGuid(), HalloweenNight = Guid.NewGuid(), TheParty = Guid.NewGuid();
    private static readonly string[] BothMaras = ["Dr. Mara Quinn", "Mara Lopez"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await using var db = app.Context();
        if (await db.Shows.AnyAsync(Ct))
        {
            return;
        }

        var lakeside = new Show
        {
            Id = Lakeside,
            Source = "test",
            ExternalId = "l1",
            Title = "Lakeside",
            Popularity = 95,
            Genres = ["Drama"],
            Keywords = ["scripted"],
            FirstAirDate = new DateOnly(2018, 1, 1),
            Cast =
            [
                Member(Ines, "Ines Castro", "Dr. Mara Quinn", 0, "Portugal", "Female"),
                Member(Kenji, "Kenji Mori", "Tom Reyes", 1, "United States", "Male"),
                // Puerto Rico counts as the United States.
                Member(Lena, "Lena Park", "Mara Lopez", 2, "Puerto Rico", "Female"),
                Member(Guid.NewGuid(), "Omar Reed", "Walt", 3, null, "Male"),
                Member(Guid.NewGuid(), "Cy Tran", "Himself", 4, "Canada", "Male"),
            ],
        };
        Titled(lakeside, new DateOnly(2018, 1, 2), "The One with the Boat", "The One with the Storm", "The One with the Dog", "The One with the Letter",
            "The One Where It Rains", "Homecoming", "Episode 7");
        lakeside.Episodes.Add(Episode(TrickOrTreat, 1, 8, "Trick or Treat", new DateTimeOffset(2018, 10, 30, 20, 0, 0, TimeSpan.Zero)));

        var borderline = new Show
        {
            Id = Borderline,
            Source = "test",
            ExternalId = "b1",
            Title = "Borderline",
            Popularity = 60,
            Keywords = ["scripted"],
            Cast = [Member(Pia, "Pia Lund", "Quinn Abbott", 0, "France", "Female")],
        };
        Titled(borderline, new DateOnly(2020, 2, 1), "Chapter One", "Chapter Two", "Chapter Three", "Chapter Four", "Chapter Five", "Chapter Six: The End");

        var quietHours = new Show { Id = QuietHours, Source = "test", ExternalId = "q1", Title = "Quiet Hours", Popularity = 5 };
        Titled(quietHours, new DateOnly(2021, 5, 1), "One", "Two", "Three");

        var cornerShop = new Show
        {
            Id = CornerShop,
            Source = "test",
            ExternalId = "c1",
            Title = "Corner Shop",
            Popularity = 70,
            Genres = ["Comedy"],
            Keywords = ["scripted"],
            Episodes =
            [
                Episode(HalloweenNight, 1, 5, "Halloween Night", new DateTimeOffset(2019, 10, 28, 20, 0, 0, TimeSpan.Zero), rating: 8.1),
                Episode(TheParty, 2, 5, "The Party", new DateTimeOffset(2020, 10, 30, 20, 0, 0, TimeSpan.Zero), "A Halloween party goes wrong.", 7),
                // Mentions the holiday, but aired in March.
                Episode(Guid.NewGuid(), 3, 1, "Flashback", new DateTimeOffset(2021, 3, 1, 20, 0, 0, TimeSpan.Zero), "Remembering last Halloween.", 9),
            ],
        };
        var halloweenTales = new Show
        {
            Id = HalloweenTales,
            Source = "test",
            ExternalId = "h1",
            Title = "Halloween Tales",
            Popularity = 30,
            Episodes = [Episode(Guid.NewGuid(), 1, 1, "Halloween Opening", new DateTimeOffset(2015, 10, 31, 20, 0, 0, TimeSpan.Zero))],
        };
        db.Shows.AddRange(lakeside, borderline, quietHours, cornerShop, halloweenTales);

        db.Settings.AddRange(
            Place(Lakeside, ShowSettingKinds.Set, "Q1", "Chicago", "United States", 41.88, -87.63),
            // About 700 km from Chicago: far enough to be standing in for it.
            Place(Lakeside, ShowSettingKinds.Filmed, "Q2", "Toronto", "Canada", 43.65, -79.38),
            Place(Lakeside, ShowSettingKinds.Filmed, "Q3", "Evanston", "United States", 42.05, -87.69),
            Place(Borderline, ShowSettingKinds.Set, "Q4", "Paris", "France", 48.86, 2.35),
            Place(Borderline, ShowSettingKinds.Set, "Q5", "Madrid", "Spain", 40.42, -3.70));

        db.NamesakeLookups.Add(new ShowNamesakeLookup { ShowId = Lakeside, CheckedAtUtc = CatalogApp.Now.UtcDateTime, Country = "US" });
        db.Namesakes.AddRange(
            Namesake("old-lake", new DateOnly(1985, 3, 1), "US", ended: new DateOnly(1987, 5, 1), rating: 6.5),
            Namesake("uk-lake", new DateOnly(2018, 6, 1), "GB"),
            Namesake("far-lake", new DateOnly(2001, 9, 1), "US"),
            Namesake("doc-lake", new DateOnly(2010, 1, 1), "US", kind: "documentary"));
        db.CastCredits.AddRange(
            // Kenji was in the 1985 Lakeside too.
            new PersonCastCredit { PersonId = Kenji, ShowExternalId = "old-lake", Title = "Lakeside", Premiered = new DateOnly(1985, 3, 1), Character = "Young Tom" },
            new PersonCastCredit { PersonId = Ines, ShowExternalId = "x-1", Title = "Elsewhere", Premiered = new DateOnly(1999, 1, 1), Character = "Mara Stone", Popularity = 10 });
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_shows_settings_say_where_it_is_set_where_it_was_filmed_and_which_city_stands_in_for_which()
    {
        var settings = await app.GetAsync<ShowSettingsDto>($"/api/v1/shows/{Lakeside}/settings");

        Assert.Equal(("Chicago", "United States", 41.88, -87.63), Assert.Single(settings.Places.Select(p => (p.Name, p.Country, p.Latitude, p.Longitude))));
        Assert.Equal(["Evanston", "Toronto"], settings.Filmed.Select(p => p.Name).Order());
        // Evanston is next door to Chicago; Toronto isn't.
        Assert.Equal(new StandInDto("Q2", "Toronto", "Canada", "Chicago"), Assert.Single(settings.StandsIn));
    }

    [Fact]
    public async Task A_show_with_no_known_places_has_no_settings()
    {
        using var response = await app.Client.GetAsync($"/api/v1/shows/{QuietHours}/settings", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_members_atlas_groups_their_shows_by_place_and_country_with_the_stand_in_cities()
    {
        using var response = await app.Client.PostAsJsonAsync("/api/v1/atlas", new AtlasRequest([Lakeside, Borderline, QuietHours]), Ct);
        var atlas = (await response.Content.ReadFromJsonAsync<AtlasDto>(Ct))!;

        Assert.Equal((true, "set", 3, 2), (atlas.Yours, atlas.Kind, atlas.Shows, atlas.Placed));
        Assert.Equal(["Chicago", "Madrid", "Paris"], atlas.Places.Select(p => p.Name));
        Assert.Equal(new AtlasShowDto(Lakeside, "Lakeside", null), Assert.Single(atlas.Places[0].Shows));
        Assert.Equal([new AtlasCountryDto("France", 1, 1), new AtlasCountryDto("Spain", 1, 1), new AtlasCountryDto("United States", 1, 1)], atlas.Countries);
        var toronto = Assert.Single(atlas.StandIns);
        Assert.Equal(("Toronto", new StandInShowDto(Lakeside, "Lakeside", null, "Chicago")), (toronto.Name, Assert.Single(toronto.Shows)));
    }

    [Fact]
    public async Task With_no_shows_given_the_atlas_is_of_the_popular_shows_and_can_be_of_where_they_were_filmed()
    {
        using var response = await app.Client.PostAsJsonAsync("/api/v1/atlas", new AtlasRequest(null, "filmed"), Ct);
        var atlas = (await response.Content.ReadFromJsonAsync<AtlasDto>(Ct))!;

        // Two shows have places; only one has anywhere it was filmed.
        Assert.Equal((false, "filmed", 2, 1), (atlas.Yours, atlas.Kind, atlas.Shows, atlas.Placed));
        Assert.Equal(["Evanston", "Toronto"], atlas.Places.Select(p => p.Name));
    }

    [Fact]
    public async Task An_atlas_of_more_than_a_thousand_shows_is_refused()
    {
        using var response = await app.Client.PostAsJsonAsync("/api/v1/atlas", new AtlasRequest(Enumerable.Range(0, 1001).Select(_ => Guid.NewGuid()).ToList()), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Cast_origins_name_who_was_born_outside_the_country_a_show_is_set_in()
    {
        var origins = await app.GetAsync<ShowCastOriginsDto>($"/api/v1/shows/{Lakeside}/cast-origins");

        // Three with a known birthplace who play a part: the one with none and the one playing himself aren't counted.
        Assert.Equal(("United States", 3), (origins.SetIn, origins.Known));
        var ines = Assert.Single(origins.Elsewhere);
        Assert.Equal((Ines, "Ines Castro", "Dr. Mara Quinn", "Portugal", true), (ines.PersonId, ines.Name, ines.Character, ines.BornIn, ines.Lead));
    }

    [Fact]
    public async Task A_show_set_in_two_countries_or_nowhere_known_has_no_cast_origins()
    {
        using var twoCountries = await app.Client.GetAsync($"/api/v1/shows/{Borderline}/cast-origins", Ct);
        using var nowhere = await app.Client.GetAsync($"/api/v1/shows/{QuietHours}/cast-origins", Ct);

        Assert.Equal(HttpStatusCode.NoContent, twoCountries.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, nowhere.StatusCode);
    }

    [Fact]
    public async Task Far_from_home_lists_popular_shows_with_a_lead_born_elsewhere_and_countries_only_with_enough_shows()
    {
        var lists = await app.GetAsync<FarFromHomeDto>("/api/v1/far-from-home");

        var lakeside = Assert.Single(lists.Leads);
        Assert.Equal(("Lakeside", "United States", "Ines Castro"), (lakeside.Title, lakeside.SetIn, Assert.Single(lakeside.Leads).Name));
        Assert.Empty(lists.Countries);
    }

    [Fact]
    public async Task A_shows_namesakes_come_oldest_first_with_the_cast_they_share()
    {
        var namesakes = await app.GetAsync<ShowNamesakesDto>($"/api/v1/shows/{Lakeside}/namesakes");

        Assert.Equal(("US", true), (namesakes.Country, namesakes.Checked));
        Assert.Equal([("old-lake", 1985), ("far-lake", 2001), ("doc-lake", 2010), ("uk-lake", 2018)], namesakes.Namesakes.Select(n => (n.ExternalId, n.Year!.Value)));
        var old = namesakes.Namesakes[0];
        Assert.Equal((1987, 6.5, null), (old.EndYear!.Value, old.Rating!.Value, old.ShowId));
        // Named by the part he plays in this show.
        Assert.Equal(new SharedActorDto(Kenji, "Kenji Mori", "Tom Reyes"), Assert.Single(old.SharedCast));
        Assert.All(namesakes.Namesakes.Skip(1), n => Assert.Empty(n.SharedCast));
    }

    [Fact]
    public async Task A_show_not_yet_checked_for_namesakes_says_so_and_an_unknown_show_isnt_found()
    {
        var notChecked = await app.GetAsync<ShowNamesakesDto>($"/api/v1/shows/{Borderline}/namesakes");
        using var unknown = await app.Client.GetAsync($"/api/v1/shows/{Guid.NewGuid()}/namesakes", Ct);

        Assert.False(notChecked.Checked);
        Assert.Empty(notChecked.Namesakes);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task The_namesake_lists_sort_pairs_of_the_same_kind_into_cast_back_abroad_and_years_apart()
    {
        var lists = await app.GetAsync<NamesakeListsDto>("/api/v1/namesakes");

        // The documentary of the same name is another kind of show, so it is in none of them.
        Assert.Equal(["old-lake"], lists.Back.Select(p => p.Other.ExternalId));
        Assert.Equal(["uk-lake"], lists.Abroad.Select(p => p.Other.ExternalId));
        Assert.Equal(["far-lake"], lists.YearsApart.Select(p => p.Other.ExternalId));
        Assert.Equal(new NamesakeShowDto(Lakeside, "Lakeside", null, 2018, "US"), lists.Back[0].Show);
    }

    [Fact]
    public async Task The_top_character_names_count_first_names_by_the_actors_gender()
    {
        var top = await app.GetAsync<NameTopDto>("/api/v1/character-names");

        // Five characters with a first and last name; "Walt", "Young Tom" and "Himself" aren't.
        Assert.Equal(5, top.Characters);
        Assert.Equal([new NameCountDto("Mara", 3), new NameCountDto("Quinn", 1)], top.Women);
        Assert.Equal([new NameCountDto("Tom", 1)], top.Men);
        // No decade has enough characters to rank.
        Assert.Empty(top.Decades);
    }

    [Fact]
    public async Task A_names_report_lists_its_characters_catalog_shows_first_and_where_it_is_a_surname()
    {
        var mara = await app.GetAsync<NameReportDto>("/api/v1/character-names/mara");
        var quinn = await app.GetAsync<NameReportDto>("/api/v1/character-names/QUINN");

        Assert.Equal(("Mara", 3, 1), (mara.Name, mara.Count, mara.Rank!.Value));
        Assert.Equal(BothMaras, mara.Characters.Take(2).Select(c => c.Character).Order());
        Assert.Equal(("Mara Stone", "Elsewhere", null, 1999, "Ines Castro"),
            (mara.Characters[2].Character, mara.Characters[2].Title, mara.Characters[2].ShowId, mara.Characters[2].Year!.Value, mara.Characters[2].Actor));
        Assert.Empty(mara.Surnames);
        // Tied with Tom for second.
        Assert.Equal(("Quinn", 1, 2), (quinn.Name, quinn.Count, quinn.Rank!.Value));
        Assert.Equal("Quinn Abbott", Assert.Single(quinn.Characters).Character);
        Assert.Equal(("Dr. Mara Quinn", (Guid?)Lakeside), (Assert.Single(quinn.Surnames).Character, quinn.Surnames[0].ShowId));
    }

    [Fact]
    public async Task A_name_no_character_has_counts_none_and_something_that_isnt_a_name_is_refused()
    {
        var zed = await app.GetAsync<NameReportDto>("/api/v1/character-names/zed");
        using var oneLetter = await app.Client.GetAsync("/api/v1/character-names/x", Ct);
        using var digits = await app.Client.GetAsync("/api/v1/character-names/ma3", Ct);

        Assert.Equal(("Zed", 0, null), (zed.Name, zed.Count, zed.Rank));
        Assert.Equal(HttpStatusCode.BadRequest, oneLetter.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, digits.StatusCode);
    }

    [Fact]
    public async Task Episode_titles_that_open_the_same_way_are_a_phrase_formula_with_the_exceptions_named()
    {
        var formula = await app.GetAsync<TitleFormulaDto>($"/api/v1/shows/{Lakeside}/title-formula");

        // "Episode 7" is a placeholder, not a title: five of seven.
        Assert.Equal(("phrase", "The One", 5, 7), (formula.Kind, formula.Prefix, formula.Matching, formula.Titled));
        Assert.Equal(["The One with the Boat", "The One with the Storm", "The One with the Dog"], formula.Examples.Select(e => e.Title));
        Assert.Equal(["Homecoming", "Trick or Treat"], formula.Exceptions.Select(e => e.Title));
    }

    [Fact]
    public async Task Numbered_chapters_are_a_numbered_formula_and_a_show_with_few_titles_has_none()
    {
        var formula = await app.GetAsync<TitleFormulaDto>($"/api/v1/shows/{Borderline}/title-formula");
        using var few = await app.Client.GetAsync($"/api/v1/shows/{QuietHours}/title-formula", Ct);

        Assert.Equal(("numbered", "Chapter", 6, 6), (formula.Kind, formula.Prefix, formula.Matching, formula.Titled));
        Assert.Empty(formula.Exceptions);
        Assert.Equal(HttpStatusCode.NotFound, few.StatusCode);
    }

    [Fact]
    public async Task The_title_formula_lists_keep_phrases_numbered_and_articles_apart()
    {
        var lists = await app.GetAsync<TitleFormulaListsDto>("/api/v1/title-formulas");

        Assert.Equal(new FormulaShowDto(Lakeside, "Lakeside", null, "The One", 5, 7, "The One with the Boat"), Assert.Single(lists.Phrases));
        Assert.Equal(("Borderline", "Chapter One"), (Assert.Single(lists.Numbered).Title, lists.Numbered[0].Example));
        Assert.Empty(lists.Articles);
    }

    [Fact]
    public async Task The_holidays_come_soonest_first_with_how_many_days_away()
    {
        var holidays = await app.GetAsync<List<HolidaySummaryDto>>("/api/v1/holidays");

        Assert.Equal(["halloween", "thanksgiving", "christmas", "new-year", "valentines"], holidays.Select(h => h.Key));
        Assert.Equal(new HolidaySummaryDto("halloween", "Halloween", new DateOnly(2026, 10, 31), 138), holidays[0]);
        // The fourth Thursday of November, and next year's Valentine's Day.
        Assert.Equal((new DateOnly(2026, 11, 26), new DateOnly(2027, 2, 14)), (holidays[1].Date, holidays[4].Date));
    }

    [Fact]
    public async Task A_holidays_episodes_name_it_in_the_title_or_mention_it_and_aired_around_it_most_popular_show_first()
    {
        var halloween = await app.GetAsync<HolidayDto>("/api/v1/holidays/halloween");

        Assert.Equal(("Halloween", new DateOnly(2026, 10, 31), 138), (halloween.Name, halloween.Date, halloween.DaysAway));
        // The March flashback only mentions it, and the show named for the holiday is listed apart.
        Assert.Equal([TrickOrTreat, HalloweenNight, TheParty], halloween.Episodes.Select(e => e.EpisodeId));
        Assert.Equal([(true, false), (true, true), (false, true)], halloween.Episodes.Select(e => (e.InTitle, e.StandsAlone)));
        Assert.Equal(("Corner Shop", 8.1), (halloween.Episodes[1].ShowTitle, halloween.Episodes[1].Rating!.Value));
        Assert.Equal(new HolidayShowDto(HalloweenTales, "Halloween Tales", null), Assert.Single(halloween.SeasonShows));
    }

    [Fact]
    public async Task A_holidays_episodes_can_be_narrowed_to_a_members_shows_and_an_unknown_holiday_isnt_found()
    {
        using var response = await app.Client.PostAsJsonAsync("/api/v1/holidays/halloween/shows", new HolidayShowsRequest([CornerShop, QuietHours]), Ct);
        var theirs = (await response.Content.ReadFromJsonAsync<HolidayDto>(Ct))!;
        using var unknown = await app.Client.GetAsync("/api/v1/holidays/pancake-day", Ct);

        Assert.Equal([HalloweenNight, TheParty], theirs.Episodes.Select(e => e.EpisodeId));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    private static CastMember Member(Guid id, string name, string character, int order, string? country, string gender) =>
        new() { Person = new Person { Id = id, Name = name, Country = country, Gender = gender }, Character = character, Order = order };

    private static Episode Episode(Guid id, int season, int number, string title, DateTimeOffset airs, string? overview = null, double? rating = null) => new()
    {
        Id = id,
        ExternalId = id.ToString("N"),
        SeasonNumber = season,
        EpisodeNumber = number,
        Title = title,
        AirsAtUtc = airs,
        Overview = overview,
        ExternalRating = rating,
    };

    /// <summary>
    /// A first season of daily episodes from <paramref name="first"/>, with these titles.
    /// </summary>
    private static void Titled(Show show, DateOnly first, params string[] titles)
    {
        for (var n = 0; n < titles.Length; n++)
        {
            show.Episodes.Add(Episode(Guid.NewGuid(), 1, n + 1, titles[n], new DateTimeOffset(first.AddDays(n).ToDateTime(new TimeOnly(20, 0)), TimeSpan.Zero)));
        }
    }

    private static ShowSetting Place(Guid showId, string kind, string placeId, string name, string country, double latitude, double longitude) =>
        new() { ShowId = showId, Kind = kind, PlaceId = placeId, Name = name, Country = country, Latitude = latitude, Longitude = longitude };

    private static ShowNamesake Namesake(string externalId, DateOnly premiered, string country, DateOnly? ended = null, double? rating = null,
        string kind = "scripted") => new()
        {
            ShowId = Lakeside,
            ExternalId = externalId,
            Title = "Lakeside",
            Premiered = premiered,
            Ended = ended,
            Country = country,
            Language = "English",
            Kind = kind,
            Rating = rating,
        };
}
