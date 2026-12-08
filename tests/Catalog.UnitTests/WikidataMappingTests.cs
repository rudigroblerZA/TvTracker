using Catalog.SyncWorker.Providers.Wikidata;
using TvTracker.IntegrationEvents;

namespace Catalog.UnitTests;

/// <summary>
/// Wikidata's statements read as the catalog's fields, with the shows the rules
/// were checked on.
/// </summary>
public class WikidataMappingTests
{
    [Fact]
    public void Genre_items_read_as_TVmazes_genres()
    {
        // Breaking Bad's and Severance's genres as Wikidata labels them.
        Assert.Equal(["Drama", "Crime", "Western"],
            WikidataMapping.Genres(["drama television series", "crime drama", "neo-Western"]));
        Assert.Equal(["Science-Fiction", "Thriller", "Comedy", "Drama"],
            WikidataMapping.Genres(["science fiction television series", "psychological thriller", "comedy-drama"]));
        Assert.Empty(WikidataMapping.Genres(["software", "television program"]));
    }

    [Fact]
    public void A_shows_kind_comes_from_its_type_then_its_genres()
    {
        Assert.Equal("animation", WikidataMapping.Kind(["Q581714"], ["sitcom"]));
        Assert.Equal("reality", WikidataMapping.Kind(["Q5398426"], ["reality television"]));
        // The Office (UK) is a mockumentary, not a documentary.
        Assert.Equal("scripted", WikidataMapping.Kind(["Q5398426"], ["mockumentary", "pseudo-documentary", "sitcom"]));
        Assert.Equal("documentary", WikidataMapping.Kind(["Q5398426"], ["documentary television series"]));
    }

    [Fact]
    public void Status_language_gender_and_dates()
    {
        var today = new DateOnly(2026, 11, 9);
        Assert.Equal(ShowStatus.Ended, WikidataMapping.Status(new(2008, 1, 20), new(2013, 9, 29), today));
        Assert.Equal(ShowStatus.Airing, WikidataMapping.Status(new(2022, 2, 18), null, today));
        Assert.Equal(ShowStatus.Upcoming, WikidataMapping.Status(null, null, today));

        Assert.Equal("english", WikidataMapping.Language("American English"));
        Assert.Equal("Female", WikidataMapping.Gender("http://www.wikidata.org/entity/Q6581072"));
        Assert.Null(WikidataMapping.Gender("http://www.wikidata.org/entity/Q48270"));
        Assert.Equal(new DateOnly(2008, 1, 20), WikidataMapping.Date("2008-01-20T00:00:00Z"));
        Assert.Null(WikidataMapping.Date("-0500-01-01T00:00:00Z"));
    }

    [Fact]
    public void Episodes_need_a_season_and_number_and_one_item_takes_each_place()
    {
        var episodes = WikidataMapping.Episodes(
        [
            new("Q2", "Cat's in the Bag...", 1, 2, new(2008, 1, 27), 48),
            new("Q1", "Pilot", 1, 1, null, 58),
            new("Q9", "Pilot (duplicate)", 1, 1, new(2008, 1, 20), null),
            new("Q5", "No season", null, 3, null, null),
            new("Q6", "Q6", 2, 1, null, 900)
        ]);

        Assert.Equal(["Q9", "Q2", "Q6"], episodes.Select(e => e.ExternalId));
        Assert.Equal(new DateTimeOffset(2008, 1, 20, 0, 0, 0, TimeSpan.Zero), episodes[0].AirsAtUtc);
        // An untitled item's label is its id; an implausible runtime is left out.
        Assert.Equal(("Episode 1", (int?)null), (episodes[2].Title, episodes[2].RuntimeMinutes));
    }

    [Theory]
    [InlineData("http://www.wikidata.org/entity/Q1079", "Q1079")]
    [InlineData("Q1079", "Q1079")]
    public void An_items_id_is_the_end_of_its_address(string uri, string id) => Assert.Equal(id, WikidataMapping.Id(uri));

    [Theory]
    [InlineData("Q1", true)]
    [InlineData("Q123456789012", true)]
    [InlineData("Q1234567890123", false)]
    [InlineData("Q0", false)]
    [InlineData("Q01", false)]
    [InlineData("q1", false)]
    [InlineData("P31", false)]
    [InlineData("", false)]
    [InlineData(" Q1", false)]
    [InlineData("Q1 ", false)]
    [InlineData("Q1\n", false)]
    [InlineData("Q1} ?s ?p ?o {", false)]
    public void Only_an_item_id_may_go_into_a_query(string id, bool allowed) => Assert.Equal(allowed, WikidataMapping.IsItemId(id));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2008")]
    [InlineData("not a date at all")]
    [InlineData("2008-02-30T00:00:00Z")]
    [InlineData("2008-00-00T00:00:00Z")]
    [InlineData("0000-01-01T00:00:00Z")]
    [InlineData("http://www.wikidata.org/.well-known/genid/abc")]
    public void A_date_that_doesnt_read_is_no_date(string? value) => Assert.Null(WikidataMapping.Date(value));

    [Fact]
    public void A_date_reads_with_or_without_its_time()
    {
        Assert.Equal(new DateOnly(2013, 9, 29), WikidataMapping.Date("2013-09-29"));
        Assert.Equal(new DateOnly(1, 1, 1), WikidataMapping.Date("0001-01-01T00:00:00Z"));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(10, 15)]
    [InlineData(66, 99)]
    [InlineData(67, 100)]
    [InlineData(300, 100)]
    public void Popularity_is_one_and_a_half_a_wiki_up_to_a_hundred(int sitelinks, double popularity) =>
        Assert.Equal(popularity, WikidataMapping.Popularity(sitelinks));

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("French", "french")]
    [InlineData(" Brazilian Portuguese ", "portuguese")]
    public void A_language_is_its_last_word_in_lower_case(string? label, string? keyword) => Assert.Equal(keyword, WikidataMapping.Language(label));

    [Fact]
    public void An_image_is_scaled_and_asked_for_over_https()
    {
        Assert.Equal("https://commons.wikimedia.org/wiki/Special:FilePath/Severance.png?width=680",
            WikidataMapping.Image("http://commons.wikimedia.org/wiki/Special:FilePath/Severance.png", 680));
        Assert.Null(WikidataMapping.Image(null, 680));
    }

    [Fact]
    public void A_show_is_ended_from_its_last_day_and_upcoming_until_its_first()
    {
        var today = new DateOnly(2026, 11, 9);
        Assert.Equal(ShowStatus.Ended, WikidataMapping.Status(new(2020, 1, 1), today, today));
        // An end date still to come is a finale announced.
        Assert.Equal(ShowStatus.Airing, WikidataMapping.Status(new(2020, 1, 1), today.AddDays(1), today));
        Assert.Equal(ShowStatus.Airing, WikidataMapping.Status(today, null, today));
        Assert.Equal(ShowStatus.Upcoming, WikidataMapping.Status(today.AddDays(1), null, today));
        // Ended, though nobody recorded when it began.
        Assert.Equal(ShowStatus.Ended, WikidataMapping.Status(null, new(2001, 5, 1), today));
    }

    [Fact]
    public void A_genre_word_counts_at_the_start_of_a_word_and_each_genre_once()
    {
        Assert.Equal(["War"], WikidataMapping.Genres(["war film", "software", "anti-war film"]));
        Assert.Equal(["Comedy", "Drama"], WikidataMapping.Genres(["dramedy", "comedy-drama", "Sitcom"]));
        Assert.Equal(["Science-Fiction"], WikidataMapping.Genres(["Sci-Fi", "science fiction television series"]));
        Assert.Equal(["Comedy", "Romance", "Drama", "History"], WikidataMapping.Genres(["romantic comedy", "period drama"]));
        Assert.Empty(WikidataMapping.Genres([]));
    }

    [Theory]
    [InlineData("animated sitcom", "animation")]
    [InlineData("anime", "animation")]
    [InlineData("Reality television", "reality")]
    [InlineData("television talk show", "talk show")]
    [InlineData("quiz show", "game show")]
    [InlineData("television news", "news")]
    [InlineData("variety show", "variety")]
    [InlineData("docuseries", "documentary")]
    [InlineData("crime drama", "scripted")]
    // Joined to another word, it's another thing.
    [InlineData("mock-documentary", "scripted")]
    public void A_series_kind_comes_from_a_kind_word_in_its_genres(string genre, string kind) =>
        Assert.Equal(kind, WikidataMapping.Kind(["Q5398426"], [genre]));

    [Fact]
    public void A_show_with_no_types_or_genres_is_scripted() => Assert.Equal("scripted", WikidataMapping.Kind([], []));

    [Fact]
    public void Of_two_items_claiming_a_place_the_dated_one_then_the_older_item_is_kept()
    {
        var episodes = WikidataMapping.Episodes(
        [
            new("Q200", "Later item", 1, 1, new(2020, 1, 1), 30),
            new("Q90", "Older item", 1, 1, new(2020, 1, 8), 30),
            new("Q5", "Undated", 1, 1, null, 30),
            new("Q300", "A special", 0, 1, new(2019, 12, 25), 30),
            new("Q301", "Minus one", 1, -1, null, 30)
        ]);

        // Q90 is the older item than Q200, which a comparison of the ids as text would get wrong.
        Assert.Equal("Q90", Assert.Single(episodes).ExternalId);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, 1)]
    [InlineData(600, 600)]
    [InlineData(601, null)]
    [InlineData(-30, null)]
    public void A_runtime_is_kept_only_when_plausible(int minutes, int? kept) =>
        Assert.Equal(kept, Assert.Single(WikidataMapping.Episodes([new("Q1", "Pilot", 1, 1, null, minutes)])).RuntimeMinutes);

    [Fact]
    public void An_episode_with_no_title_or_a_blank_one_is_named_by_its_number()
    {
        var episodes = WikidataMapping.Episodes([new("Q1", null, 3, 7, null, null), new("Q2", "  ", 3, 8, null, null)]);

        Assert.Equal(["Episode 7", "Episode 8"], episodes.Select(e => e.Title));
        Assert.All(episodes, e => Assert.Null(e.AirsAtUtc));
    }
}
