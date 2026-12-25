using System.Net;
using TvTracker.IntegrationEvents;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// The words and numbers pages share: counts, lengths of time, years, ratings, a report's bars and sums, a season's
/// verdict, and what an error from a service is called.
/// </summary>
public class FormatTests
{
    [Fact]
    public void Counts_and_lists_read_as_a_sentence_would()
    {
        Assert.Equal("1 episode", Format.Count(1, "episode"));
        Assert.Equal("0 episodes", Format.Count(0, "episode"));
        Assert.Equal("3 series", Format.Count(3, "series", "series"));
        Assert.Equal("", Format.List([]));
        Assert.Equal("A", Format.List(["A"]));
        Assert.Equal("A and B", Format.List(["A", "B"]));
        Assert.Equal("A, B and C", Format.List(["A", "B", "C"]));
        Assert.Equal("S02E09", Format.EpisodeCode(2, 9));
        Assert.Equal("S12E104", Format.EpisodeCode(12, 104));
    }

    [Theory]
    [InlineData(45, "45 min")]
    [InlineData(60, "1 h")]
    [InlineData(95, "1 h 35 min")]
    [InlineData(60 * 24, "1 day 0 h")]
    [InlineData(60 * 24 * 3 + 125, "3 days 2 h")]
    public void A_length_of_time_is_in_the_largest_units_that_fit(int minutes, string expected) => Assert.Equal(expected, Format.Duration(minutes));

    [Theory]
    [InlineData(119, "1 h 59 min")]
    [InlineData(120, "2 h")]
    // Whole hours for a long stretch, where days would mislead.
    [InlineData(60 * 365, "365 h")]
    public void Watching_time_is_in_hours_however_long(int minutes, string expected) =>
        Assert.Equal(expected, Format.Hours(minutes).Replace(",", ""));

    [Theory]
    [InlineData(1, "1 day")]
    [InlineData(13, "13 days")]
    [InlineData(14, "2 weeks")]
    [InlineData(59, "8 weeks")]
    [InlineData(60, "2 months")]
    [InlineData(350, "11 months")]
    [InlineData(365, "1 year")]
    [InlineData(400, "1 year 1 month")]
    [InlineData(1000, "2 years 9 months")]
    // Past a decade the months are noise.
    [InlineData(4000, "10 years")]
    public void A_wait_is_said_as_people_say_it(int days, string expected) => Assert.Equal(expected, Format.Wait(days));

    [Fact]
    public void Years_ago_counts_whole_years_passed_not_calendar_years()
    {
        var today = new DateOnly(2026, 6, 15);

        Assert.Null(Format.YearsAgo(new DateOnly(2025, 6, 16), today));
        Assert.Equal("a year ago", Format.YearsAgo(new DateOnly(2025, 6, 15), today));
        Assert.Equal("a year ago", Format.YearsAgo(new DateOnly(2024, 6, 16), today));
        Assert.Equal("18 years ago", Format.YearsAgo(new DateOnly(2008, 1, 20), today));
        // A leap day's anniversary in a year without one.
        Assert.Equal("2 years ago", Format.YearsAgo(new DateOnly(2024, 2, 29), new DateOnly(2026, 2, 28)));
    }

    [Fact]
    public void A_run_of_years_shows_its_end_only_when_it_has_one_of_its_own()
    {
        Assert.Equal("2005–2013", Format.Years(2005, 2013, running: false));
        Assert.Equal("2023–", Format.Years(2023, 2025, running: true));
        Assert.Equal("1963", Format.Years(1963, 1963, running: false));
        Assert.Equal("1963", Format.Years(1963, null, running: false));
        Assert.Equal("year unknown", Format.Years(null, 2013, running: false));
    }

    [Fact]
    public void Ratings_shares_and_prices_dont_follow_the_devices_culture()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new("de-DE");
        try
        {
            Assert.Equal("7.9", Format.Rating(7.94));
            Assert.Equal("$8.99", Format.Usd(8.99m));
            Assert.Equal("1,234.50 ZAR", ReportFormat.Amount(1234.5m, "ZAR"));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
        Assert.Equal("42%", Format.Percent(0.42));
        Assert.Equal(("great", "good", "ok", "low"), (Format.RatingTone(8.5), Format.RatingTone(8.0), Format.RatingTone(7.0), Format.RatingTone(6.99)));
    }

    [Fact]
    public void Growth_compares_four_weeks_with_the_four_before()
    {
        Assert.Equal("no new follows in 4 weeks", Format.Growth(0, 9));
        Assert.Equal("+12 in 4 weeks", Format.Growth(12, 0));
        Assert.Equal("+12 in 4 weeks (up 50%)", Format.Growth(12, 8));
        Assert.Equal("+6 in 4 weeks (down 25%)", Format.Growth(6, 8));
    }

    [Fact]
    public void A_moment_is_said_relative_to_now()
    {
        var now = DateTimeOffset.UtcNow;

        Assert.Equal("in 3 days", Format.Relative(now.AddDays(3).AddMinutes(5)));
        Assert.Equal("1 day ago", Format.Relative(now.AddHours(-30)));
        Assert.Equal("2 h ago", Format.Relative(now.AddHours(-2).AddMinutes(-5)));
        // Never "0 min".
        Assert.Equal("1 min ago", Format.Relative(now.AddSeconds(-5)));
    }

    [Fact]
    public void An_unknown_value_is_shown_as_it_came()
    {
        Assert.Equal("Plan to watch", Format.WatchStatusLabel(WatchStatus.PlanToWatch));
        Assert.Equal("42", Format.WatchStatusLabel((WatchStatus)42));
        Assert.Equal("Getting better season by season", Format.Trend("rising"));
        Assert.Equal("sideways", Format.Trend("sideways"));
        Assert.Equal("ZZZ", Format.Country("ZZZ"));
    }

    [Fact]
    public void A_reports_bar_is_never_too_thin_to_see_and_a_share_of_nothing_is_a_dash()
    {
        Assert.Equal(0, ReportFormat.Width(0, 500));
        Assert.Equal(0, ReportFormat.Width(3, 0));
        Assert.Equal(2, ReportFormat.Width(1, 500));
        Assert.Equal(50, ReportFormat.Width(250, 500));
        Assert.Equal("–", ReportFormat.Share(0, 0));
        Assert.Equal("25%", ReportFormat.Share(1, 4));
        Assert.Equal("–", ReportFormat.Sum([]));
        Assert.Equal("12.50 USD + 89.00 ZAR", ReportFormat.Sum([new Money("USD", 12.5m), new Money("ZAR", 89m)]));
        Assert.Equal("12.5", ReportFormat.Amount(12.5m, null, decimals: 1));
    }

    private static SeasonVerdict Season(string verdict, double? others = null, string? finale = null, int? started = null, int? finished = null) =>
        new(3, new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 8.62, verdict, others, finale, started, finished);

    [Fact]
    public void A_seasons_verdict_has_a_headline_a_tone_and_only_the_details_that_are_known()
    {
        Assert.Equal(("Its best season yet", "good"), (SeasonVerdictText.Headline(Season(SeasonVerdicts.BestYet)), SeasonVerdictText.Tone(Season(SeasonVerdicts.BestYet))));
        Assert.Equal(("One of its weaker seasons", "warn"), (SeasonVerdictText.Headline(Season(SeasonVerdicts.Below)), SeasonVerdictText.Tone(Season(SeasonVerdicts.Below))));
        Assert.Equal(("First season", "info"), (SeasonVerdictText.Headline(Season(SeasonVerdicts.FirstSeason)), SeasonVerdictText.Tone(Season(SeasonVerdicts.FirstSeason))));
        // A verdict this build doesn't know still says something true.
        Assert.Equal(("Rated 8.6", "info"), (SeasonVerdictText.Headline(Season("uneven")), SeasonVerdictText.Tone(Season("uneven"))));

        Assert.Equal("Rated 8.6", SeasonVerdictText.Details(Season(SeasonVerdicts.InLine)));
        Assert.Equal("Rated 8.6 · others 8.1 · finale a high point · 12 of 20 here finished it",
            SeasonVerdictText.Details(Season(SeasonVerdicts.Above, others: 8.1, finale: FinaleVerdicts.Strong, started: 20, finished: 12)));
        // Watchers are shown as a pair or not at all.
        Assert.Equal("Rated 8.6 · finale below the season", SeasonVerdictText.Details(Season(SeasonVerdicts.Below, finale: FinaleVerdicts.Weak, started: 20)));
    }

    private static HttpRequestException Refused(HttpStatusCode status, string body) => new($"{(int)status} {status}: {body}", null, status);

    [Fact]
    public void An_error_is_described_for_people_with_the_services_own_reason_where_it_gave_one()
    {
        Assert.Equal("Your session has ended. Please sign in again.", ErrorNotice.Describe(new SignInRequiredException()));
        Assert.Equal("Can't connect right now. Check your connection, or try again in a moment.", ErrorNotice.Describe(new HttpRequestException("No route to host.")));
        Assert.Equal("A list needs a name.",
            ErrorNotice.Describe(Refused(HttpStatusCode.BadRequest, """{"title":"Validation","errors":{"Name":["A list needs a name.","Too short."]},"detail":"Invalid."}""")));
        Assert.Equal("Your plan has 3 lists.", ErrorNotice.Describe(Refused(HttpStatusCode.Forbidden, """{"detail":"Your plan has 3 lists."}""")));
        Assert.Equal("Slow down: 10 searches a minute.", ErrorNotice.Describe(Refused(HttpStatusCode.TooManyRequests, """{"detail":"Slow down: 10 searches a minute."}""")));
        Assert.Equal("That's a lot of requests at once. Please wait a moment and try again.", ErrorNotice.Describe(Refused(HttpStatusCode.TooManyRequests, "")));
        // A reason cut short mid-JSON, or none: the general message, never the raw text.
        Assert.Equal("Something went wrong on our side. Please try again.", ErrorNotice.Describe(Refused(HttpStatusCode.Conflict, """{"detail":"It was cha""")));
        // What went wrong inside a service isn't for the page, whatever it says.
        Assert.Equal("Something went wrong on our side. Please try again.",
            ErrorNotice.Describe(Refused(HttpStatusCode.InternalServerError, """{"detail":"NullReferenceException at Catalog.API"}""")));
        Assert.Equal("Something went wrong. Please try again.", ErrorNotice.Describe(new InvalidOperationException("boom")));
    }
}
