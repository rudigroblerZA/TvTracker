using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.Tests;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Bring your history: an export file is read on the device and shown as what it holds; importing finds its shows in
/// the catalog, marks the episodes watched with their dates, sets what was planned or stopped and rates what was
/// rated, then says what was done.
/// </summary>
public partial class ImportHistoryPageTests : PageTests
{
    private const string Resolve = "catalog/api/v1/history/resolve", Watched = "tracking/api/v1/watched/import", Follows = "tracking/api/v1/follows";

    private const string TwoShows = """
        title,year,season,episode,watched_at
        Succession,2018,1,1,2024-02-03T21:00:00Z
        Succession,2018,1,2,2024-02-04T21:00:00Z
        Barry,2018,1,1,2024-03-09T20:00:00Z
        """;

    private const string OneEpisode = """
        title,year,season,episode,watched_at
        Barry,2018,1,1,2024-03-09T20:00:00Z
        """;

    private const string Statuses = """
        series_tvdb_id,title,status
        121361,Game of Thrones,up_to_date
        273181,Better Call Saul,not_started_yet
        73739,Lost,stopped
        81189,Breaking Bad,not_started_yet
        """;

    private const string ImdbRatings = """
        Const,Your Rating,Date Rated,Title,Title Type,Year
        tt0903747,10,2024-02-11,Breaking Bad,TV Series,2008
        tt0306414,7,2024-04-19,The Wire,TV Series,2002
        tt0068646,10,2024-01-01,The Godfather,Movie,1972
        """;

    /// <summary>
    /// What the catalog makes of each show asked for, by title: "found" unless said, with every episode asked for
    /// unless it is in <see cref="NoSuchEpisode"/>.
    /// </summary>
    private Dictionary<string, string> Outcomes { get; } = [];

    private HashSet<(string Title, int Season, int Number)> NoSuchEpisode { get; } = [];

    private Dictionary<string, Guid> ShowIds { get; } = [];

    private Dictionary<(string Title, int Season, int Number), Guid> EpisodeIds { get; } = [];

    private Guid IdOf(string title) => ShowIds.TryGetValue(title, out var id) ? id : ShowIds[title] = Guid.NewGuid();

    private Guid IdOf(string title, int season, int number) =>
        EpisodeIds.TryGetValue((title, season, number), out var id) ? id : EpisodeIds[(title, season, number)] = Guid.NewGuid();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Text(IElement element) => Spaces().Replace(element.TextContent, " ").Trim();

    /// <summary>
    /// The catalog, answering for the shows of an export as <see cref="Outcomes"/> says.
    /// </summary>
    private void TheCatalogAnswers() => Service.On(HttpMethod.Post, Resolve, Resolved);

    private HttpResponseMessage Resolved(StandInHttp.Asked asked)
    {
        using var request = JsonDocument.Parse(asked.Body);
        var shows = new List<HistoryShow>();
        foreach (var show in request.RootElement.GetProperty("shows").EnumerateArray())
        {
            var (key, title) = (show.GetProperty("key").GetString()!, show.GetProperty("title").GetString()!);
            var outcome = Outcomes.GetValueOrDefault(title, "found");
            shows.Add(outcome is "found" or "imported"
                ? new HistoryShow(key, IdOf(title), title, null, outcome, [.. show.GetProperty("episodes").EnumerateArray()
                    .Select(e => (Season: e.GetProperty("season").GetInt32(), Number: e.GetProperty("number").GetInt32()))
                    .Where(e => !NoSuchEpisode.Contains((title, e.Season, e.Number)))
                    .Select(e => new HistoryEpisode(e.Season, e.Number, IdOf(title, e.Season, e.Number)))])
                : new HistoryShow(key, null, null, null, outcome, []));
        }
        return Service.Json(new HistoryResolveResult(shows));
    }

    /// <summary>
    /// The titles each call to the catalog asked about, in order.
    /// </summary>
    private List<List<string>> AskedAbout() => [.. Service.Sent(HttpMethod.Post, Resolve).Select(body =>
    {
        using var request = JsonDocument.Parse(body);
        return request.RootElement.GetProperty("shows").EnumerateArray().Select(s => s.GetProperty("title").GetString()!).ToList();
    })];

    /// <summary>
    /// The page with a file chosen by a member, once it has been read.
    /// </summary>
    private IRenderedComponent<ImportHistoryPage> Choose(InputFileContent file)
    {
        SignIn();
        var cut = Render<ImportHistoryPage>();
        cut.FindComponent<InputFile>().UploadFiles(file);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Reading…", cut.Markup));
        return cut;
    }

    private IRenderedComponent<ImportHistoryPage> Choose(string csv, string name = "history.csv") => Choose(InputFileContent.CreateFromText(csv, name));

    /// <summary>
    /// The page after a member chose a file and imported it, once the import is over.
    /// </summary>
    private IRenderedComponent<ImportHistoryPage> Import(string csv, string name = "history.csv")
    {
        var cut = Choose(csv, name);
        Button(cut, "Import")!.Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".tool-links")));
        return cut;
    }

    private static InputFileContent Zip(params (string Name, string Content)[] files)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }
        return InputFileContent.CreateFromBinary(zip.ToArray(), "export.zip");
    }

    private static IElement? Button(IRenderedComponent<ImportHistoryPage> cut, string text) => cut.FindAll("button").SingleOrDefault(b => Text(b) == text);

    /// <summary>
    /// What the page lists of the file, or of the import once done.
    /// </summary>
    private static List<string> Lines(IRenderedComponent<ImportHistoryPage> cut) => [.. cut.FindAll("section.panel > h2 + ul > li").Select(Text)];

    // ---- Before a file.

    [Fact]
    public void A_visitor_is_asked_to_sign_in_and_given_nowhere_to_put_a_file()
    {
        var cut = Render<ImportHistoryPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in to import your history.", cut.Markup));
        Assert.Empty(cut.FindAll("input"));
        Assert.Equal("settings", cut.FindAll("a").Single(a => a.TextContent == "← Settings").GetAttribute("href"));
    }

    [Fact]
    public void A_member_is_asked_for_a_zip_csv_or_json_file()
    {
        SignIn();

        var cut = Render<ImportHistoryPage>();

        var input = cut.Find("input[type=file]");
        Assert.Equal(".zip,.csv,.json", input.GetAttribute("accept"));
        Assert.False(input.HasAttribute("disabled"));
        Assert.Equal("Export file (.zip, .csv or .json, up to 64 MB)", cut.Find($"label[for={input.Id}]").TextContent);
        Assert.Null(Button(cut, "Import"));
        // Nothing is asked of the services until a file is imported.
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith("POST", StringComparison.Ordinal));
    }

    // ---- What's in the file.

    [Fact]
    public void A_file_of_watches_is_summed_up_with_its_shows_its_dates_and_the_file_read()
    {
        var cut = Choose(TwoShows);

        Assert.Equal(["3 episodes watched across 2 shows, from a CSV file", "Dated from 3 Feb 2024 to 9 Mar 2024", "0 shows followed or saved for later"], Lines(cut));
        Assert.Equal(["history.csv: 3 watches, 0 follows"], cut.FindAll("details li").Select(Text));
        Assert.Contains("so 2 shows can take a few minutes.", cut.Markup);
        Assert.NotNull(Button(cut, "Import"));
        // Read on the device: nothing is sent until the member says to import.
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith("POST", StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("input[type=file]"));
    }

    [Fact]
    public void Watches_without_a_date_and_rows_that_cant_be_read_are_counted()
    {
        var cut = Choose("""
            title,year,season,episode,watched_at
            Succession,2018,1,1,2024-02-03T21:00:00Z
            Succession,2018,1,2,
            Succession,2018,1,3,
            Succession,2018,2,,2024-02-05T21:00:00Z
            ,2018,1,1,2024-02-05T21:00:00Z
            """);

        Assert.Equal(["3 episodes watched across 1 shows, from a CSV file", "Dated from 3 Feb 2024 to 3 Feb 2024; 2 without a date (they'll be marked as of today)",
            "0 shows followed or saved for later", "2 rows skipped (movies, or no show or episode number)"], Lines(cut));
    }

    [Fact]
    public void A_file_with_no_dates_at_all_says_every_watch_will_be_marked_as_of_today()
    {
        var cut = Choose("""
            title,season,episode
            Barry,1,1
            Barry,1,2
            """);

        Assert.Equal(["2 episodes watched across 1 shows, from a CSV file", "No dates in the file: every watch will be marked as of today.", "0 shows followed or saved for later"],
            Lines(cut));
    }

    [Fact]
    public void A_file_of_shows_and_their_statuses_counts_the_shows_and_names_where_it_is_from()
    {
        var cut = Choose(Statuses, "series.csv");

        Assert.Equal(["4 shows, from TV Time Out", "4 shows followed or saved for later"], Lines(cut));
        Assert.Equal(["series.csv: 0 watches, 4 follows"], cut.FindAll("details li").Select(Text));
    }

    [Fact]
    public void A_file_of_imdb_ratings_counts_the_series_rated_and_passes_over_the_films()
    {
        var cut = Choose(ImdbRatings, "ratings.csv");

        Assert.Equal(["2 shows, from IMDb", "2 shows rated (IMDb's 1 to 10 as 1 to 5 stars: a 7 or 8 is 4 stars)", "1 rows skipped (movies, or no show or episode number)"], Lines(cut));
        Assert.Equal(["ratings.csv: 2 series"], cut.FindAll("details li").Select(Text));
    }

    [Fact]
    public void A_file_with_nothing_to_import_says_so_and_another_can_be_chosen()
    {
        var cut = Choose("""
            colour,size
            red,large
            """);

        Assert.Contains("Nothing to import was found. The file needs a show and an episode number per row.", cut.Markup);
        Assert.Null(Button(cut, "Import"));

        Button(cut, "Choose another file")!.Click();

        Assert.NotNull(cut.Find("input[type=file]"));
        Assert.DoesNotContain("What's in it", cut.Markup);
    }

    [Fact]
    public void A_file_read_can_be_set_aside_for_another_before_anything_is_imported()
    {
        var cut = Choose(TwoShows);

        Button(cut, "Choose another file")!.Click();
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText(OneEpisode, "other.csv"));

        cut.WaitForAssertion(() => Assert.Equal(["other.csv: 1 watches, 0 follows"], cut.FindAll("details li").Select(Text)));
        Assert.Empty(Service.Sent(HttpMethod.Post, Resolve));
    }

    [Fact(Skip = "BUG: the file's summary says '1 episodes watched across 1 shows' and 'so 1 shows can take a few minutes'")]
    public void A_single_episode_of_a_single_show_is_counted_in_the_singular()
    {
        var cut = Choose(OneEpisode);

        Assert.Equal("1 episode watched across 1 show, from a CSV file", Lines(cut)[0]);
        Assert.Contains("so 1 show can take a few minutes.", cut.Markup);
    }

    [Fact(Skip = "BUG: 'That file couldn't be read…' is set but never shown: the ErrorNotice is only rendered once a file has been read, so the page goes back to the empty file box with nothing said")]
    public void A_file_that_isnt_what_its_name_says_is_said_to_be_unreadable()
    {
        var cut = Choose("this is not json", "export.json");

        Assert.Contains("That file couldn't be read as a zip, CSV or JSON export.", cut.Find("[role=alert]").TextContent);
        Assert.NotNull(cut.Find("input[type=file]"));
    }

    [Fact(Skip = "BUG: 'That file is over 64 MB.' is set but never shown, for the same reason: no ErrorNotice in the view the page is in when it is set")]
    public void A_file_over_64_MB_is_turned_away_with_a_word_why()
    {
        var cut = Choose(InputFileContent.CreateFromBinary(new byte[64 * 1024 * 1024 + 1], "huge.csv"));

        Assert.Contains("That file is over 64 MB.", cut.Find("[role=alert]").TextContent);
        Assert.NotNull(cut.Find("input[type=file]"));
    }

    // ---- The import.

    [Fact]
    public void An_import_asks_the_catalog_for_each_show_with_the_episodes_watched_then_marks_them_with_their_dates()
    {
        TheCatalogAnswers();
        Service.On(HttpMethod.Post, Watched, _ => Service.Json(new ImportWatchesResult(3)));

        var cut = Import(TwoShows);

        using var asked = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, Resolve)));
        var shows = asked.RootElement.GetProperty("shows");
        // By title, each with the episodes the file says were watched.
        Assert.Equal(["""{"key":"title:barry:2018","tvdbId":null,"title":"Barry","year":2018,"episodes":[{"season":1,"number":1}],"imdbId":null}""",
            """{"key":"title:succession:2018","tvdbId":null,"title":"Succession","year":2018,"episodes":[{"season":1,"number":1},{"season":1,"number":2}],"imdbId":null}"""],
            shows.EnumerateArray().Select(s => s.GetRawText()));

        using var marked = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, Watched)));
        // In the order watched, each at the time the file gives.
        Assert.Equal([(IdOf("Succession", 1, 1), "2024-02-03T21:00:00+00:00"), (IdOf("Succession", 1, 2), "2024-02-04T21:00:00+00:00"), (IdOf("Barry", 1, 1), "2024-03-09T20:00:00+00:00")],
            marked.RootElement.GetProperty("watches").EnumerateArray().Select(w => (w.GetProperty("episodeId").GetGuid(), w.GetProperty("watchedAtUtc").GetString()!)));

        Assert.Equal("Done", cut.Find("h2").TextContent);
        Assert.Equal(["3 episodes marked watched, with their dates", "2 shows matched"], Lines(cut));
        Assert.Empty(cut.FindAll("h3"));
        Assert.Equal(["year-in-tv", "streaks", "upnext"], cut.FindAll(".tool-links a").Select(a => a.GetAttribute("href")));
        // Nothing planned, stopped or rated in the file: nothing is asked about follows or ratings.
        Assert.Equal([$"POST {Resolve}", $"POST {Watched}"], Service.Calls.Where(c => !c.Contains("identity/", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_watch_without_a_date_is_marked_as_of_the_import()
    {
        TheCatalogAnswers();
        var before = DateTimeOffset.UtcNow;

        Import("""
            title,season,episode
            Barry,1,1
            """);

        using var marked = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, Watched)));
        Assert.InRange(marked.RootElement.GetProperty("watches")[0].GetProperty("watchedAtUtc").GetDateTimeOffset(), before, DateTimeOffset.UtcNow);
    }

    [Fact]
    public void Episodes_already_marked_and_shows_the_catalog_had_to_add_are_said_apart()
    {
        TheCatalogAnswers();
        Outcomes["Barry"] = "imported";
        Service.On(HttpMethod.Post, Watched, _ => Service.Json(new ImportWatchesResult(1)));

        var cut = Import(TwoShows);

        Assert.Equal(["1 episodes marked watched, with their dates (2 were already marked)", "2 shows matched, 1 of them added to the catalog for you"], Lines(cut));
    }

    [Fact]
    public void Shows_the_catalog_cant_find_are_listed_to_search_for_and_their_watches_arent_sent()
    {
        TheCatalogAnswers();
        Outcomes["Succession"] = "not-found";
        Outcomes["Tom & Jerry"] = "not-found";
        Service.On(HttpMethod.Post, Watched, _ => Service.Json(new ImportWatchesResult(1)));

        var cut = Import(TwoShows + "\nTom & Jerry,1940,1,1,2024-03-10T20:00:00Z");

        Assert.Equal(["1 episodes marked watched, with their dates", "1 shows matched"], Lines(cut));
        Assert.Equal("2 shows couldn't be found", cut.Find("h3").TextContent);
        var links = cut.FindAll("h3 ~ ul a");
        Assert.Equal(["Succession", "Tom & Jerry"], links.Select(a => a.TextContent));
        Assert.Equal(["search?q=Succession", "search?q=Tom%20%26%20Jerry"], links.Select(a => a.GetAttribute("href")));
        using var marked = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, Watched)));
        Assert.Equal(IdOf("Barry", 1, 1), Assert.Single(marked.RootElement.GetProperty("watches").EnumerateArray()).GetProperty("episodeId").GetGuid());
    }

    [Fact]
    public void A_show_known_only_by_an_id_is_listed_by_that_id_when_it_cant_be_found()
    {
        // The catalog answers for neither: a show it doesn't mention wasn't found.
        Service.On(HttpMethod.Post, Resolve, _ => Service.Json(new HistoryResolveResult([])));

        var cut = Import("""
            series_tvdb_id,season,episode
            121361,1,1
            """);

        Assert.Equal(["TVDB 121361"], cut.FindAll("h3 ~ ul a").Select(a => a.TextContent));
        Assert.Empty(Service.Sent(HttpMethod.Post, Watched));
    }

    [Fact]
    public void Watches_of_episodes_the_catalog_doesnt_have_and_shows_it_couldnt_look_up_are_counted()
    {
        TheCatalogAnswers();
        Outcomes["Barry"] = "failed";
        NoSuchEpisode.Add(("Succession", 1, 2));
        Service.On(HttpMethod.Post, Watched, _ => Service.Json(new ImportWatchesResult(1)));

        var cut = Import(TwoShows);

        Assert.Contains("1 watches had no matching episode (specials, or numbering the catalog counts differently)", Lines(cut));
        Assert.Contains("1 shows couldn't be looked up right now; import the file again later and they'll be tried again.", cut.Markup);
        // Not found is one thing, not looked up another: Barry isn't listed to search for.
        Assert.Empty(cut.FindAll("h3"));
    }

    [Fact]
    public void A_show_the_catalog_didnt_get_to_is_asked_about_again()
    {
        var calls = 0;
        Service.On(HttpMethod.Post, Resolve, asked =>
        {
            // Its time runs out before Succession the first time round.
            Outcomes["Succession"] = ++calls == 1 ? "later" : "found";
            return Resolved(asked);
        });

        var cut = Import(TwoShows);

        Assert.Equal([["Barry", "Succession"], ["Succession"]], AskedAbout());
        Assert.Contains("2 shows matched", Lines(cut));
    }

    [Fact]
    public void Shows_are_asked_about_ten_at_a_time_and_watches_five_hundred_at_a_time()
    {
        TheCatalogAnswers();
        var rows = Enumerable.Range(1, 12).SelectMany(show => Enumerable.Range(1, 50).Select(episode => $"Show {show:00},1,{episode}"));

        var cut = Import("title,season,episode\n" + string.Join('\n', rows));

        Assert.Equal([10, 2], AskedAbout().Select(batch => batch.Count));
        Assert.Equal("Show 01", AskedAbout()[0][0]);
        Assert.Equal([500, 100], Service.Sent(HttpMethod.Post, Watched).Select(body =>
        {
            using var sent = JsonDocument.Parse(body);
            return sent.RootElement.GetProperty("watches").GetArrayLength();
        }));
        Assert.Contains("12 shows matched", Lines(cut));
    }

    [Fact]
    public void Shows_planned_or_stopped_are_set_so_unless_the_member_already_follows_or_has_watched_them()
    {
        TheCatalogAnswers();
        // Followed here already: Lost (stopped in the export) and Breaking Bad (planned in it).
        Service.Get(Follows, new[]
        {
            new Follow(IdOf("Lost"), "Lost", null, ShowStatus.Ended, WatchStatus.Watching, 3, 121, DateTime.UtcNow),
            new Follow(IdOf("Breaking Bad"), "Breaking Bad", null, ShowStatus.Ended, WatchStatus.Watching, 3, 62, DateTime.UtcNow)
        });

        var cut = Import(Statuses, "series.csv");

        // Better Call Saul is new and planned; Lost is stopped where it stood; a planned show already followed is left as it is.
        Assert.Equal("""{"status":1}""", Assert.Single(Service.Sent(HttpMethod.Post, $"{Follows}/{IdOf("Better Call Saul")}")));
        Assert.Equal("""{"status":4}""", Assert.Single(Service.Sent(HttpMethod.Put, $"{Follows}/{IdOf("Lost")}/status")));
        Assert.DoesNotContain(Service.Calls, c => c.Contains($"{IdOf("Breaking Bad")}", StringComparison.Ordinal));
        Assert.Contains("4 shows matched", Lines(cut));
        Assert.Contains("2 shows set to plan to watch or stopped, as they were", Lines(cut));
        Assert.Empty(Service.Sent(HttpMethod.Post, Watched));
    }

    [Fact(Skip = "BUG: a show the export says is followed ('up_to_date', 'continuing') but has no watches in the file is counted in 'shows followed or saved for later' and then not followed: only planned and stopped shows are sent")]
    public void A_show_the_export_says_is_followed_is_followed_though_the_file_has_no_watches_of_it()
    {
        TheCatalogAnswers();

        Import(Statuses, "series.csv");

        Assert.Equal("""{"status":0}""", Assert.Single(Service.Sent(HttpMethod.Post, $"{Follows}/{IdOf("Game of Thrones")}")));
    }

    [Fact]
    public void A_planned_show_with_watches_in_the_export_isnt_planned_and_a_stopped_one_not_yet_followed_is_followed_as_stopped()
    {
        TheCatalogAnswers();
        Service.On(HttpMethod.Post, Watched, _ => Service.Json(new ImportWatchesResult(2)));

        var cut = Choose(Zip(
            ("episodes.csv", "series_tvdb_id,season,episode,is_watched,watched_at\n273181,1,1,1,2024-02-03T21:00:00Z\n73739,1,1,1,2024-02-04T21:00:00Z\n73739,1,2,0,\n"),
            ("series.csv", "series_tvdb_id,title,status\n273181,Better Call Saul,not_started_yet\n73739,Lost,stopped\n")));
        Assert.Equal(["2 episodes watched across 2 shows, from TV Time Out", "Dated from 3 Feb 2024 to 4 Feb 2024", "2 shows followed or saved for later"], Lines(cut));
        Assert.Equal(["episodes.csv: 2 watches, 0 follows", "series.csv: 0 watches, 2 follows"], cut.FindAll("details li").Select(Text));

        Button(cut, "Import")!.Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".tool-links")));

        Assert.Equal("""{"status":4}""", Assert.Single(Service.Sent(HttpMethod.Post, $"{Follows}/{IdOf("Lost")}")));
        Assert.DoesNotContain(Service.Calls, c => c.Contains($"{Follows}/{IdOf("Better Call Saul")}", StringComparison.Ordinal));
        Assert.Equal(["2 episodes marked watched, with their dates", "2 shows matched", "1 shows set to plan to watch or stopped, as they were"], Lines(cut));
    }

    [Fact]
    public void Ratings_are_given_as_stars_to_shows_not_yet_rated_and_a_rating_the_member_has_is_kept()
    {
        TheCatalogAnswers();
        Service.Get($"ratings/api/v1/shows/{IdOf("The Wire")}/rating", new MyRating(2, DateTime.UtcNow));

        var cut = Import(ImdbRatings, "ratings.csv");

        // A 10 is five stars.
        Assert.Equal("""{"stars":5}""", Assert.Single(Service.Sent(HttpMethod.Put, $"ratings/api/v1/shows/{IdOf("Breaking Bad")}/rating")));
        Assert.Empty(Service.Sent(HttpMethod.Put, $"ratings/api/v1/shows/{IdOf("The Wire")}/rating"));
        // Only ratings in the file: no line about episodes.
        Assert.Equal(["2 shows matched", "1 shows rated (1 you'd rated already kept your rating)"], Lines(cut));
        using var asked = JsonDocument.Parse(Assert.Single(Service.Sent(HttpMethod.Post, Resolve)));
        Assert.Equal(["tt0903747", "tt0306414"], asked.RootElement.GetProperty("shows").EnumerateArray().Select(s => s.GetProperty("imdbId").GetString()));
    }

    [Fact]
    public void A_rating_that_cant_be_saved_is_counted_and_the_rest_go_on_and_one_for_a_show_not_found_isnt_tried()
    {
        TheCatalogAnswers();
        Outcomes["The Wire"] = "not-found";
        Service.Fails(HttpMethod.Put, $"ratings/api/v1/shows/{IdOf("Breaking Bad")}/rating");

        var cut = Import(ImdbRatings + "\ntt11280740,9,2024-06-14,Severance,TV Series,2022", "ratings.csv");

        Assert.Equal("Done", cut.Find("h2").TextContent);
        Assert.Equal(["2 shows matched", "1 shows rated", "1 ratings couldn't be saved right now; import the file again later to try them again."], Lines(cut));
        Assert.Equal(["The Wire"], cut.FindAll("h3 ~ ul a").Select(a => a.TextContent));
        Assert.Equal(2, Service.Calls.Count(c => c.StartsWith("PUT ratings/", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_show_rated_under_an_imdb_id_alone_is_listed_by_it_when_it_cant_be_found()
    {
        Service.On(HttpMethod.Post, Resolve, _ => Service.Json(new HistoryResolveResult([])));

        var cut = Import("Const,Your Rating,Title Type\ntt0903747,10,TV Series", "ratings.csv");

        Assert.Equal(["IMDb tt0903747"], cut.FindAll("h3 ~ ul a").Select(a => a.TextContent));
        Assert.Equal(["0 episodes marked watched, with their dates", "0 shows matched"], Lines(cut));
    }

    [Fact]
    public void Once_done_another_file_can_be_imported()
    {
        TheCatalogAnswers();
        var cut = Import(OneEpisode);

        Button(cut, "Import another file")!.Click();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("input[type=file]")));
        Assert.DoesNotContain("Done", cut.Markup);
        Assert.Empty(cut.FindAll(".tool-links"));
    }

    [Fact(Skip = "BUG: the import's summary says '1 episodes marked watched, with their dates' and '1 shows matched'")]
    public void One_episode_of_one_show_imported_is_counted_in_the_singular()
    {
        TheCatalogAnswers();
        Service.On(HttpMethod.Post, Watched, _ => Service.Json(new ImportWatchesResult(1)));

        var cut = Import(OneEpisode);

        Assert.Equal(["1 episode marked watched, with its date", "1 show matched"], Lines(cut));
    }

    [Fact(Skip = "BUG: the import's summary says '(1 were already marked)' and '1 shows couldn't be found'")]
    public void One_episode_already_marked_and_one_show_not_found_are_each_counted_in_the_singular()
    {
        TheCatalogAnswers();
        Outcomes["Succession"] = "not-found";
        Service.On(HttpMethod.Post, Watched, _ => Service.Json(new ImportWatchesResult(0)));

        var cut = Import(TwoShows);

        Assert.Equal("0 episodes marked watched, with their dates (1 was already marked)", Lines(cut)[0]);
        Assert.Equal("1 show couldn't be found", cut.Find("h3").TextContent);
    }

    // ---- An import that doesn't get through.

    [Fact]
    public void An_import_that_fails_stops_there_and_says_what_was_done_before_it()
    {
        TheCatalogAnswers();
        Service.Fails(HttpMethod.Post, Watched);

        var cut = Import(TwoShows);

        Assert.Equal("Stopped", cut.Find("h2").TextContent);
        Assert.Equal(["0 episodes marked watched, with their dates", "2 shows matched"], Lines(cut));
        Assert.NotNull(Button(cut, "Import another file"));
    }

    [Fact(Skip = "BUG: an import that fails sets the error and then the summary, and the summary view has no ErrorNotice: the member sees 'Stopped' and counts, never why")]
    public void An_import_that_fails_says_what_went_wrong()
    {
        TheCatalogAnswers();
        Service.Fails(HttpMethod.Post, Watched);

        var cut = Import(TwoShows);

        Assert.Contains("Something went wrong on our side. Please try again.", cut.Find("[role=alert]").TextContent);
    }

    [Fact(Skip = "BUG: as above: with no connection the import ends on 'Stopped' with all zeros and no word of what happened")]
    public void An_import_without_a_connection_says_so()
    {
        var cut = Choose(TwoShows);
        Service.Unreachable = true;

        Button(cut, "Import")!.Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".tool-links")));

        Assert.Contains("Can't connect right now. Check your connection.", cut.Find("[role=alert]").TextContent);
    }

    [Fact]
    public void While_it_looks_for_the_shows_an_import_says_so_and_stopping_it_ends_it_there()
    {
        TheCatalogAnswers();
        var held = Hold(Resolve);
        var cut = Choose(TwoShows);

        Button(cut, "Import")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("Finding shows: 0 of 2…", cut.Find("[role=status]").TextContent));
        // Under way: it can be stopped, not started again or swapped for another file.
        Assert.Null(Button(cut, "Import"));
        Assert.Null(Button(cut, "Choose another file"));

        Button(cut, "Stop")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("Stopped", cut.Find("h2").TextContent));
        Assert.Equal(["0 episodes marked watched, with their dates", "0 shows matched"], Lines(cut));
        Assert.Empty(Service.Sent(HttpMethod.Post, Watched));
        // Stopped by the member: nothing went wrong.
        Assert.Empty(cut.FindAll("[role=alert]"));
        held.Release.TrySetResult();
    }

    [Fact]
    public void While_it_marks_the_episodes_an_import_says_how_far_it_is_and_carries_on_to_the_end()
    {
        TheCatalogAnswers();
        Service.On(HttpMethod.Post, Watched, _ => Service.Json(new ImportWatchesResult(3)));
        var held = Hold(Watched);
        var cut = Choose(TwoShows);

        Button(cut, "Import")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("Marking episodes: 0 of 3…", cut.Find("[role=status]").TextContent));
        // Two shows found of two shows and three watches.
        Assert.Equal("width: 40%", cut.Find(".gap-fill").GetAttribute("style"));

        held.Release.SetResult();

        cut.WaitForAssertion(() => Assert.Equal("Done", cut.Find("h2").TextContent));
        Assert.Equal(["3 episodes marked watched, with their dates", "2 shows matched"], Lines(cut));
    }

    /// <summary>
    /// Makes calls to <paramref name="path"/> wait until released, so the page can be read while one is under way.
    /// </summary>
    private Holding Hold(string path)
    {
        var holding = new Holding(Service.Http, path[(path.IndexOf('/', StringComparison.Ordinal) + 1)..]);
        Services.AddSingleton<IHttpClientFactory>(holding);
        return holding;
    }

    /// <summary>
    /// The stand-in services, with the calls to one route kept waiting until <see cref="Release"/> is set or the call
    /// is given up.
    /// </summary>
    private sealed class Holding(StandInHttp services, string route) : IHttpClientFactory
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HttpClient CreateClient(string name)
        {
            var to = services.CreateClient(name);
            return new HttpClient(new Waiting(to, route, Release.Task)) { BaseAddress = to.BaseAddress };
        }

        private sealed class Waiting(HttpClient to, string route, Task release) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri!.AbsolutePath.TrimStart('/') == route)
                {
                    await release.WaitAsync(cancellationToken);
                }
                // A request is sent once: the stand-in is handed a copy.
                using var copy = new HttpRequestMessage(request.Method, request.RequestUri);
                if (request.Content is not null)
                {
                    copy.Content = new StringContent(await request.Content.ReadAsStringAsync(cancellationToken), Encoding.UTF8, "application/json");
                }
                return await to.SendAsync(copy, cancellationToken);
            }
        }
    }
}
