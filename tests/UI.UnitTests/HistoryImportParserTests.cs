using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// Bring your history's parser on the sample exports (samples/history-import), whose README says what each should give,
/// and the parser's rules: zone-less times in the viewer's zone, one watch per episode, account files unread.
/// </summary>
public class HistoryImportParserTests
{
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    private static ParsedHistory Sample(string file)
    {
        using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "samples", file));
        return HistoryImportParser.Parse(stream, file, NewYork);
    }

    private static ParsedHistory Text(string fileName, string content, TimeZoneInfo? zone = null) =>
        HistoryImportParser.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)), fileName, zone ?? NewYork);

    [Theory]
    [InlineData("tv-time-gdpr-export.zip", 8, 83, 7)]
    [InlineData("tv-time-out-episodes.csv", 2, 18, 0)]
    [InlineData("tv-time-out-series.csv", 4, 0, 4)]
    [InlineData("trakt-export.json", 3, 22, 1)]
    [InlineData("generic-by-title.csv", 3, 19, 0)]
    [InlineData("imdb-ratings.csv", 5, 0, 0)]
    [InlineData("imdb-watchlist.csv", 3, 0, 2)]
    public void Each_sample_reads_as_its_readme_says(string file, int shows, int watches, int follows)
    {
        var history = Sample(file);

        Assert.Equal(watches, history.Watches.Count);
        Assert.Equal(follows, history.Follows.Count);
        // A file of statuses only names shows through its follows.
        Assert.Equal(shows, file == "tv-time-out-series.csv" ? history.Follows.Count : history.Shows.Count);
    }

    [Fact]
    public void IMDb_series_ratings_become_stars_and_episodes_and_movies_are_skipped()
    {
        var ratings = Sample("imdb-ratings.csv");

        // 10 and 9 are 5 stars, 8 and 7 four, 5 three; Ozymandias (an episode) and The Godfather are skipped.
        Assert.Equal([("tt0903747", 5), ("tt0108778", 4), ("tt0306414", 5), ("tt7366338", 4), ("tt11280740", 3)],
            ratings.Ratings.Select(r => (ratings.Shows[r.ShowKey].ImdbId, r.Stars)));
        Assert.Equal(2, ratings.Skipped);

        // On the watchlist, a series you've rated is a rating; the rest are planned.
        var watchlist = Sample("imdb-watchlist.csv");
        Assert.Equal(["Silo", "Shōgun"], watchlist.Follows.Select(f => watchlist.Shows[f.ShowKey].Title));
        Assert.Equal(5, Assert.Single(watchlist.Ratings).Stars);
    }

    [Fact]
    public void A_rated_series_on_the_watchlist_is_rated_not_planned()
    {
        // Both IMDb files in one archive, the watchlist read second: Severance is rated, so it's been watched.
        using var zip = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in new[]
            {
                ("ratings.csv", "Const,Your Rating,Date Rated,Title,Title Type,Year\ntt11280740,9,2024-06-14,Severance,TV Series,2022\n"),
                ("watchlist.csv", "Position,Const,Created,Title,Title Type,Year,Your Rating\n1,tt11280740,2024-07-01,Severance,TV Series,2022,\n2,tt14688458,2024-07-01,Silo,TV Series,2023,\n")
            })
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(text);
            }
        }
        zip.Position = 0;
        var history = HistoryImportParser.Parse(zip, "imdb.zip", NewYork);

        Assert.Equal(5, Assert.Single(history.Ratings).Stars);
        Assert.Equal("imdb:tt14688458", Assert.Single(history.Follows).ShowKey);
    }

    [Fact]
    public void The_tv_time_archive_never_opens_its_account_files()
    {
        var files = Sample("tv-time-gdpr-export.zip").Files;

        Assert.DoesNotContain(files, f => f.Contains("login_tokens", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(files, f => f.Contains("user_devices", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(files, f => f.Contains("tracking-prod-records-v2", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_time_without_a_zone_is_read_in_the_viewers_zone_and_one_with_a_zone_as_given()
    {
        var history = Text("history.csv", "title,season,episode,watched_at\nSilo,1,1,2024-11-05 21:30:00\nSilo,1,2,2024-11-06T02:30:00Z\n");

        // Tuesday 21:30 in New York is 02:30 UTC on Wednesday: the evening stays an evening.
        Assert.Equal(new DateTimeOffset(2024, 11, 6, 2, 30, 0, TimeSpan.Zero), history.Watches.Single(w => w.Episode == 1).WatchedAtUtc);
        Assert.Equal(new DateTimeOffset(2024, 11, 6, 2, 30, 0, TimeSpan.Zero), history.Watches.Single(w => w.Episode == 2).WatchedAtUtc);
    }

    [Fact]
    public void An_episode_watched_twice_keeps_its_earliest_time()
    {
        var history = Text("history.csv", "title,season,episode,watched_at\nSilo,1,1,2025-03-01 20:00:00\nSilo,1,1,2024-11-05 21:30:00\n");

        var watch = Assert.Single(history.Watches);
        Assert.Equal(2024, watch.WatchedAtUtc!.Value.Year);
    }

    [Fact]
    public void A_row_without_an_episode_number_is_skipped_not_guessed()
    {
        var history = Text("history.csv", "title,season,episode,watched_at\nSilo,1,,2024-11-05 21:30:00\nSilo,1,2,2024-11-06 21:30:00\n");

        Assert.Single(history.Watches);
        Assert.Equal(1, history.Skipped);
    }

    // ---- An export that is more than it looks: every limit is counted as the file is read.

    private static readonly HistoryImportLimits Small = HistoryImportLimits.Default with { MaxEntryBytes = 4_000, MaxTotalBytes = 6_000 };

    private static MemoryStream Zip(params (string Name, string Text)[] entries)
    {
        var zip = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name, System.IO.Compression.CompressionLevel.SmallestSize).Open());
                writer.Write(text);
            }
        }
        zip.Position = 0;
        return zip;
    }

    private static string Episodes(int count) =>
        "title,season,episode\n" + string.Concat(Enumerable.Range(1, count).Select(e => $"Silo,1,{e}\n"));

    [Fact]
    public void An_archive_within_the_limits_reads_as_before()
    {
        using var zip = Zip(("a.csv", Episodes(200)), ("b.csv", Episodes(300)));

        Assert.Equal(300, HistoryImportParser.Parse(zip, "export.zip", NewYork, Small).Watches.Count);
    }

    [Fact]
    public void A_file_that_unpacks_past_the_limit_for_one_file_is_refused()
    {
        // 90 KB of one row over and over, which zips to less than the limit it unpacks past.
        using var zip = Zip(("history.csv", "title,season,episode\n" + string.Concat(Enumerable.Repeat("Silo,1,1\n", 10_000))));
        Assert.True(zip.Length < 4_000);

        var refused = Assert.Throws<HistoryImportTooLargeException>(() => HistoryImportParser.Parse(zip, "export.zip", NewYork, Small));

        Assert.Contains("unpacked", refused.Message);
    }

    [Fact]
    public void Files_that_together_unpack_past_the_limit_for_the_archive_are_refused()
    {
        // Each is under the limit for a file (4,000 bytes); the three are over the archive's (6,000).
        using var zip = Zip(("a.csv", Episodes(250)), ("b.csv", Episodes(250)), ("c.csv", Episodes(250)));

        var refused = Assert.Throws<HistoryImportTooLargeException>(() => HistoryImportParser.Parse(zip, "export.zip", NewYork, Small));

        Assert.Contains("unpacks to more than", refused.Message);
    }

    [Fact]
    public void A_json_file_in_an_archive_is_counted_as_it_is_unpacked_too()
    {
        using var zip = Zip(("history.json", "[" + string.Join(',', Enumerable.Repeat("{\"a\":1}", 5_000)) + "]"));

        Assert.Throws<HistoryImportTooLargeException>(() => HistoryImportParser.Parse(zip, "export.zip", NewYork, Small));
    }

    [Fact]
    public void A_json_file_is_read_up_to_the_same_size_as_any_other()
    {
        // Some 20 MB, as a heavy Trakt history is: indented, with the show and the episode told again in every item.
        var padding = new string(' ', 400);
        var json = new System.Text.StringBuilder("[");
        for (var i = 0; i < 40_000; i++)
        {
            json.Append(i == 0 ? "" : ",").Append("{\"watched_at\":\"2024-01-01T20:00:00Z\",").Append(padding)
                .Append("\"episode\":{\"season\":1,\"number\":").Append(i + 1).Append("},\"show\":{\"title\":\"Silo\"}}");
        }
        var bytes = System.Text.Encoding.UTF8.GetBytes(json.Append(']').ToString());
        Assert.True(bytes.Length > 16 * 1024 * 1024);

        Assert.Equal(40_000, HistoryImportParser.Parse(new MemoryStream(bytes), "history.json", NewYork).Watches.Count);
    }

    [Fact]
    public void A_json_item_too_long_to_be_history_is_refused()
    {
        var limits = HistoryImportLimits.Default with { MaxJsonItemBytes = 100_000 };
        ParsedHistory Read(int length) => HistoryImportParser.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            $$"""[{"note":"{{new string('x', length)}}","listed_at":"2024-01-01T00:00:00Z","show":{"title":"Silo"} }]""")), "history.json", NewYork, limits);

        Assert.Single(Read(90_000).Follows);
        Assert.Throws<HistoryImportTooLargeException>(() => Read(110_000));
    }

    [Theory]
    // The lists are found among what else the object holds, wherever an item falls across what is read at a time.
    [InlineData(0)]
    [InlineData(65_400)]
    [InlineData(65_500)]
    [InlineData(200_000)]
    public void Lists_wrapped_in_an_object_are_read_and_the_rest_passed_over(int padding)
    {
        var json = $$$"""
            {"user":{"history":[{"show":{"title":"Not this"},"listed_at":"x"}]},"note":"{{{new string('x', padding)}}}","ids":[1,[2]],
             "watchlist":[{"listed_at":"2024-01-01T00:00:00Z","show":{"title":"Severance"}}],
             "history":[{"watched_at":"2024-01-01T20:00:00Z","episode":{"season":1,"number":1},"show":{"title":"Silo"}},
                        {"watched_at":"2024-01-02T20:00:00Z","episode":{"season":1,"number":2},"show":{"title":"Silo"}}],
             "count":3}
            """;

        var parsed = HistoryImportParser.Parse(new MemoryStream([.. System.Text.Encoding.UTF8.Preamble, .. System.Text.Encoding.UTF8.GetBytes(json)]), "all.json", NewYork);

        Assert.Equal(2, parsed.Watches.Count);
        Assert.Single(parsed.Follows);
        Assert.Equal(["Severance", "Silo"], parsed.Shows.Values.Select(s => s.Title).Order());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""[{"listed_at":"2024-01-01T00:00:00Z","show":{"title":"Silo"}}""")]
    [InlineData("""[{"listed_at":"2024-01-01T00:00:00Z","show":{"title":"Si""")]
    [InlineData("""[] []""")]
    public void A_json_file_that_stops_half_way_or_isnt_one_is_not_imported_in_part(string json) =>
        Assert.ThrowsAny<System.Text.Json.JsonException>(() =>
            HistoryImportParser.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)), "history.json", NewYork));

    [Fact]
    public void An_archive_of_too_many_files_is_refused_before_any_is_read()
    {
        using var zip = Zip([.. Enumerable.Range(1, 6).Select(i => ($"notes-{i}.txt", "x"))]);

        var refused = Assert.Throws<HistoryImportTooLargeException>(() =>
            HistoryImportParser.Parse(zip, "export.zip", NewYork, HistoryImportLimits.Default with { MaxEntries = 5 }));

        Assert.Contains("more than 5 files", refused.Message);
    }

    [Fact]
    public void An_export_of_too_many_rows_is_refused()
    {
        var limits = HistoryImportLimits.Default with { MaxRows = 100 };

        Assert.Equal(99, HistoryImportParser.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Episodes(99))), "history.csv", NewYork, limits).Watches.Count);
        Assert.Throws<HistoryImportTooLargeException>(() =>
            HistoryImportParser.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Episodes(500))), "history.csv", NewYork, limits));
        var json = "[" + string.Join(',', Enumerable.Repeat("{\"listed_at\":\"2024-01-01T00:00:00Z\",\"show\":{\"title\":\"Silo\"}}", 500)) + "]";
        Assert.Throws<HistoryImportTooLargeException>(() =>
            HistoryImportParser.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)), "history.json", NewYork, limits));
    }

    [Fact]
    public void A_field_or_a_row_too_long_to_be_history_is_refused()
    {
        var limits = HistoryImportLimits.Default with { MaxFieldChars = 200, MaxRowChars = 1_000 };
        ParsedHistory Read(string csv) => HistoryImportParser.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv)), "history.csv", NewYork, limits);

        // A field of the longest length allowed is read.
        Assert.Single(Read($"title,season,episode,note\nSilo,1,1,{new string('x', 200)}\n").Watches);
        // A quote never closed: the rest of the file is one field.
        Assert.Throws<HistoryImportTooLargeException>(() => Read("title,season,episode,note\nSilo,1,1,\"" + new string('x', 5_000)));
        // Short fields, and no end to the row.
        Assert.Throws<HistoryImportTooLargeException>(() => Read("title,season,episode\nSilo,1,1" + string.Concat(Enumerable.Repeat(",x", 5_000))));
    }

    [Fact]
    public void The_limits_a_member_meets_leave_room_for_any_real_export()
    {
        var limits = HistoryImportLimits.Default;

        Assert.True(limits.MaxEntries >= 1_000);
        Assert.True(limits.MaxEntryBytes >= 64L * 1024 * 1024);
        Assert.True(limits.MaxTotalBytes >= limits.MaxEntryBytes && limits.MaxTotalBytes <= 1024L * 1024 * 1024);
        // An item is parsed whole: room for a show with thousands of episodes, and far under a file's.
        Assert.True(limits.MaxJsonItemBytes >= 1024 * 1024 && limits.MaxJsonItemBytes <= limits.MaxEntryBytes / 8);
        Assert.True(limits.MaxRows >= 1_000_000);
        Assert.True(limits.MaxFieldChars >= 10_000 && limits.MaxRowChars >= limits.MaxFieldChars);
    }
}
