using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;
using TvTracker.UI.Services;

namespace UI.UnitTests.Pages;

/// <summary>
/// Guess the show: one show a day by the device's date, each guess answered with how close it is and one more clue,
/// and the day's guesses and the running record kept on the device.
/// </summary>
public partial class PuzzlePageTests : PageTests
{
    private const string Suggest = "catalog/api/v1/shows/suggest";

    private const string StatsKey = "puzzle:stats";

    // The picker waits for a pause in typing before it asks, so its suggestions are waited for with room to spare.
    private static readonly TimeSpan Typing = TimeSpan.FromSeconds(10);

    private static readonly ShowSummary Lost = Show("Lost"), Fringe = Show("Fringe"), Severance = Show("Severance");

    private static readonly PuzzleClue Decade = new("decade", 0, "Premiered in the 2020s"), Genre = new("genre", 1, "A thriller"), Star = new("star", 2, "Stars Adam Scott");

    // The stand-in device gives no time zone, so the day is UTC's.
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Path => $"catalog/api/v1/puzzles/{Today:yyyy-MM-dd}";

    private static string Guesses => $"{Path}/guesses";

    private static string StateKey => $"puzzle:{Today:yyyy-MM-dd}";

    private static ShowSummary Show(string title) => new(Guid.NewGuid(), title, null, null, ShowStatus.Ended, null, []);

    private static PuzzleShow Of(ShowSummary show) => new(show.Id, show.Title, null);

    /// <summary>
    /// What a guess is answered with: nothing like the answer unless said, six seasons, ended, on ABC in 2004.
    /// </summary>
    private static PuzzleFeedback Feedback(ShowSummary guess, string year = "later", string network = "different", string seasons = "fewer") =>
        new(Of(guess), 2004, year, false, "ABC", network, [new PuzzleGenre("Drama", false)], "Scripted", false, 6, seasons, false, "Ended", false, []);

    private static PuzzleGuess Wrong(ShowSummary guess, PuzzleFeedback? feedback = null, PuzzleShow? answer = null, params PuzzleClue[] clues) =>
        new(false, feedback ?? Feedback(guess), clues.Length > 0 ? clues : [Decade, Genre], answer);

    private static PuzzleGuess Right(ShowSummary guess) =>
        new(true, Feedback(guess, "same", "same", "same") with { YearClose = false, SameKind = true, SameStatus = true, SharedCast = ["Adam Scott"] }, [Decade, Genre, Star], Of(guess));

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Text(IElement element) => Spaces().Replace(element.TextContent, " ").Trim();

    /// <summary>
    /// What the device holds of the day: the guesses made, the clues the last of them gave and the answer once it's over.
    /// </summary>
    private void Played(params PuzzleGuess[] guesses) => Device.Preferences[StateKey] =
        JsonSerializer.Serialize(new { guesses, clues = guesses.LastOrDefault()?.Clues ?? [], answer = guesses.LastOrDefault()?.Answer }, ApiClientBase.JsonOptions);

    private void Record(int played, int won, int streak, int best, DateOnly? lastPlayed = null, DateOnly? lastWon = null) => Device.Preferences[StatsKey] =
        JsonSerializer.Serialize(new { played, won, streak, bestStreak = best, lastPlayed, lastWon }, ApiClientBase.JsonOptions);

    /// <summary>
    /// The page on a day with puzzle #42, six guesses and one clue to start with, once it is in.
    /// </summary>
    private IRenderedComponent<PuzzlePage> Open(int maxGuesses = 6)
    {
        Service.Get(Path, new Puzzle(42, Today, maxGuesses, [Decade]));
        var cut = Render<PuzzlePage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    /// <summary>
    /// Types a title into the picker and picks the show suggested for it.
    /// </summary>
    private void Guess(IRenderedComponent<PuzzlePage> cut, ShowSummary show)
    {
        Service.Get($"{Suggest}?q={Uri.EscapeDataString(show.Title)}", new[] { show });
        cut.Find("input[type=search]").Input(show.Title);
        cut.WaitForElement("[role=option]", Typing).Click();
    }

    private static List<string> Clues(IRenderedComponent<PuzzlePage> cut) => [.. cut.FindAll(".puzzle-clues li").Select(Text)];

    private static List<string> Guessed(IRenderedComponent<PuzzlePage> cut) => [.. cut.FindAll(".puzzle-guess .strong").Select(Text)];

    /// <summary>
    /// A guess's chips, each as what it is about, what it says and how near it is.
    /// </summary>
    private static List<string> Chips(IElement guess) =>
        [.. guess.QuerySelectorAll(".puzzle-chip").Select(c => $"{c.GetAttribute("title")}: {Text(c)} ({c.ClassList.Single(k => k != "puzzle-chip")})")];

    private static List<string> RecordShown(IRenderedComponent<PuzzlePage> cut) => [.. cut.FindAll(".service-total > div").Select(Text)];

    [Fact]
    public void The_days_puzzle_opens_with_its_number_its_first_clue_and_a_place_to_guess()
    {
        var cut = Open();

        Assert.Equal("#42 · 0 of 6 guesses", Text(cut.Find(".puzzle-head")));
        Assert.Equal(["Premiered in the 2020s"], Clues(cut));
        Assert.Equal("Your guess", cut.Find("input[type=search]").GetAttribute("aria-label"));
        Assert.Empty(cut.FindAll(".puzzle-guess"));
        Assert.DoesNotContain("Green matches", cut.Markup);
        // Nothing finished on this device yet, so there is no record to show.
        Assert.DoesNotContain("Your record", cut.Markup);
        Assert.Equal("discover", cut.FindAll("a").Single(a => a.TextContent == "← Discover").GetAttribute("href"));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void The_clues_come_in_the_order_they_are_given_out()
    {
        Service.Get(Path, new Puzzle(42, Today, 6, [Star, Decade, Genre]));

        var cut = Render<PuzzlePage>();

        cut.WaitForAssertion(() => Assert.Equal(["Premiered in the 2020s", "A thriller", "Stars Adam Scott"], Clues(cut)));
    }

    [Fact]
    public void A_day_without_a_puzzle_says_to_come_back_tomorrow()
    {
        // Nothing answers: the client reads the 404 as no puzzle.
        var cut = Render<PuzzlePage>();

        cut.WaitForAssertion(() => Assert.Contains("There's no puzzle today. Try again tomorrow.", cut.Markup));
        Assert.Empty(cut.FindAll("input"));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_puzzle_that_cant_be_loaded_says_so_and_trying_again_loads_it()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Render<PuzzlePage>();

        var alert = cut.WaitForElement("[role=alert]");
        Assert.Contains("Something went wrong on our side. Please try again.", alert.TextContent);
        Assert.DoesNotContain("Loading…", cut.Markup);
        Assert.DoesNotContain("There's no puzzle today", cut.Markup);

        Service.Get(Path, new Puzzle(42, Today, 6, [Decade]));
        alert.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Equal("#42 · 0 of 6 guesses", Text(cut.Find(".puzzle-head"))));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_wrong_guess_is_sent_with_its_turn_counted_and_brings_its_closeness_and_another_clue()
    {
        var cut = Open();
        Service.On(HttpMethod.Post, Guesses, _ => Service.Json(Wrong(Lost)));

        Guess(cut, Lost);

        cut.WaitForAssertion(() => Assert.Equal(["Lost"], Guessed(cut)));
        Assert.Equal($$"""{"showId":"{{Lost.Id}}","attempt":1}""", Assert.Single(Service.Sent(HttpMethod.Post, Guesses)));
        Assert.Equal("#42 · 1 of 6 guesses", Text(cut.Find(".puzzle-head")));
        Assert.Equal(["Premiered in the 2020s", "A thriller"], Clues(cut));
        Assert.Contains("Green matches, amber is close", cut.Markup);
        // Still on: another guess can be made, and nothing is counted until the day is over.
        Assert.NotNull(cut.Find("input[type=search]"));
        Assert.DoesNotContain("Your record", cut.Markup);
        Assert.False(Device.Preferences.ContainsKey(StatsKey));
    }

    [Fact]
    public void The_second_guess_is_the_second_turn_and_goes_above_the_first()
    {
        Played(Wrong(Lost));
        var cut = Open();
        Service.On(HttpMethod.Post, Guesses, _ => Service.Json(Wrong(Fringe, clues: [Decade, Genre, Star])));

        Guess(cut, Fringe);

        cut.WaitForAssertion(() => Assert.Equal(["Fringe", "Lost"], Guessed(cut)));
        Assert.Equal($$"""{"showId":"{{Fringe.Id}}","attempt":2}""", Assert.Single(Service.Sent(HttpMethod.Post, Guesses)));
        Assert.Equal("#42 · 2 of 6 guesses", Text(cut.Find(".puzzle-head")));
        Assert.Equal(["Premiered in the 2020s", "A thriller", "Stars Adam Scott"], Clues(cut));
    }

    [Fact]
    public void A_guess_says_for_each_thing_what_it_has_how_near_that_is_and_which_way_the_answer_lies()
    {
        Played(
            Wrong(Lost, new PuzzleFeedback(Of(Lost), 2004, "later", false, "ABC", "different", [new PuzzleGenre("Drama", true), new PuzzleGenre("Fantasy", false)], "Scripted", true,
                6, "fewer", false, "Ended", false, ["Adam Scott", "John Turturro"])),
            Wrong(Fringe, new PuzzleFeedback(Of(Fringe), 2024, "earlier", true, "Hulu", "service", [], null, false, 1, "more", true, "Running", true, [])),
            Wrong(Severance, new PuzzleFeedback(Of(Severance), null, "same", false, null, "same", [], "Reality", false, 0, "same", false, "Ended", false, [])));

        var guesses = Open().FindAll(".puzzle-guess");

        // Newest first.
        Assert.Equal(["Premiered: ? (hit)", "Network: No network (hit)", "Kind: Reality (miss)", "Seasons: 0 seasons (hit)", "Status: Ended (miss)"], Chips(guesses[0]));
        Assert.Equal(["Premiered: 2024 ↓ (near)", "Network: Hulu (near)", "Kind: unknown kind (miss)", "Seasons: 1 season ↑ (near)", "Status: Running (hit)"], Chips(guesses[1]));
        Assert.Equal(["Premiered: 2004 ↑ (miss)", "Network: ABC (miss)", "Genre: Drama (hit)", "Genre: Fantasy (miss)", "Kind: Scripted (hit)", "Seasons: 6 seasons ↓ (miss)", "Status: Ended (miss)"],
            Chips(guesses[2]));
        Assert.Equal("Shares Adam Scott, John Turturro", Text(guesses[2].QuerySelector("div.small")!));
        Assert.DoesNotContain("Shares", guesses[0].TextContent);
    }

    [Fact]
    public void The_right_guess_ends_the_day_with_the_show_how_many_it_took_and_a_square_for_each_guess()
    {
        Played(Wrong(Lost));
        var cut = Open();
        Service.On(HttpMethod.Post, Guesses, _ => Service.Json(Right(Severance)));

        Guess(cut, Severance);

        cut.WaitForAssertion(() => Assert.Contains("Got it in 2.", cut.Markup));
        var answer = cut.Find(".puzzle-answer");
        Assert.Equal($"shows/{Severance.Id}", answer.QuerySelector("a")!.GetAttribute("href"));
        Assert.Equal("Severance", answer.QuerySelector("a")!.TextContent);
        // The first guess matched nothing; the second is the answer.
        Assert.Equal("⬛🟩", cut.Find("[aria-label='Your guesses']").TextContent);
        Assert.Empty(cut.FindAll("input[type=search]"));
        Assert.Equal(["Severance", "Lost"], Guessed(cut));
        // The right guess is the show itself: what it shares with it isn't a clue.
        Assert.DoesNotContain("Shares", cut.Markup);
        Assert.Equal(["1 played", "100% solved", "1 in a row", "1 best run"], RecordShown(cut));
        Assert.Contains("Kept on this device.", cut.Markup);
    }

    [Fact]
    public void Solving_on_the_first_guess_says_so()
    {
        var cut = Open();
        Service.On(HttpMethod.Post, Guesses, _ => Service.Json(Right(Severance)));

        Guess(cut, Severance);

        cut.WaitForAssertion(() => Assert.Contains("Got it in 1.", cut.Markup));
        Assert.Equal("🟩", cut.Find("[aria-label='Your guesses']").TextContent);
    }

    [Fact]
    public void The_last_wrong_guess_ends_the_day_with_the_answer_and_breaks_the_run()
    {
        Record(played: 4, won: 4, streak: 4, best: 4, lastPlayed: Today.AddDays(-1), lastWon: Today.AddDays(-1));
        Played(Wrong(Lost));
        var cut = Open(maxGuesses: 2);
        Service.On(HttpMethod.Post, Guesses, _ => Service.Json(Wrong(Fringe, answer: Of(Severance))));

        Guess(cut, Fringe);

        cut.WaitForAssertion(() => Assert.Contains("Out of guesses. It was:", cut.Markup));
        Assert.Equal($"shows/{Severance.Id}", cut.Find(".puzzle-answer a").GetAttribute("href"));
        Assert.DoesNotContain("Got it", cut.Markup);
        Assert.Equal("⬛⬛", cut.Find("[aria-label='Your guesses']").TextContent);
        Assert.Empty(cut.FindAll("input[type=search]"));
        Assert.Equal(["5 played", "80% solved", "0 in a row", "4 best run"], RecordShown(cut));
    }

    [Fact]
    public void A_guess_with_three_or_more_things_right_gets_an_amber_square()
    {
        // Close on the year, the same streaming service and a genre in common: three of seven.
        var close = Feedback(Lost) with { YearClose = true, Network = "service", Genres = [new PuzzleGenre("Drama", true)] };
        // The year and the cast only: two.
        var far = Feedback(Fringe) with { Year = "same", SharedCast = ["Adam Scott"] };
        Played(Wrong(Lost, close), Wrong(Fringe, far), Right(Severance));

        var cut = Open();

        Assert.Equal("🟨⬛🟩", cut.Find("[aria-label='Your guesses']").TextContent);
    }

    [Fact]
    public void A_win_the_day_after_a_win_lengthens_the_run_and_the_best_run_with_it()
    {
        Record(played: 3, won: 2, streak: 2, best: 2, lastPlayed: Today.AddDays(-1), lastWon: Today.AddDays(-1));
        var cut = Open();
        Service.On(HttpMethod.Post, Guesses, _ => Service.Json(Right(Severance)));

        Guess(cut, Severance);

        cut.WaitForAssertion(() => Assert.Equal(["4 played", "75% solved", "3 in a row", "3 best run"], RecordShown(cut)));
    }

    [Fact]
    public void A_win_after_a_day_missed_starts_the_run_again_and_keeps_the_best()
    {
        Record(played: 6, won: 5, streak: 5, best: 5, lastPlayed: Today.AddDays(-3), lastWon: Today.AddDays(-3));
        var cut = Open();
        Service.On(HttpMethod.Post, Guesses, _ => Service.Json(Right(Severance)));

        Guess(cut, Severance);

        cut.WaitForAssertion(() => Assert.Equal(["7 played", "85% solved", "1 in a row", "5 best run"], RecordShown(cut)));
    }

    [Fact(Skip = "BUG: the record shows the stored run (\"5 in a row\") however long ago the last win was; it only resets when the next day is finished")]
    public void A_run_broken_by_a_day_missed_isnt_shown_as_still_going()
    {
        Record(played: 6, won: 5, streak: 5, best: 5, lastPlayed: Today.AddDays(-3), lastWon: Today.AddDays(-3));

        var cut = Open();

        Assert.Equal(["6 played", "83% solved", "0 in a row", "5 best run"], RecordShown(cut));
    }

    [Fact]
    public void A_run_that_reached_yesterday_is_still_going_today()
    {
        Record(played: 3, won: 2, streak: 2, best: 4, lastPlayed: Today.AddDays(-1), lastWon: Today.AddDays(-1));

        var cut = Open();

        Assert.Equal(["3 played", "66% solved", "2 in a row", "4 best run"], RecordShown(cut));
    }

    [Fact]
    public void The_days_guesses_and_the_record_are_kept_on_the_device()
    {
        var cut = Open();
        Service.On(HttpMethod.Post, Guesses, _ => Service.Json(Right(Severance)));

        Guess(cut, Severance);
        cut.WaitForAssertion(() => Assert.Contains("Got it in 1.", cut.Markup));

        using var state = JsonDocument.Parse(Device.Preferences[StateKey]);
        Assert.Equal(Severance.Id, state.RootElement.GetProperty("guesses")[0].GetProperty("feedback").GetProperty("guess").GetProperty("id").GetGuid());
        Assert.Equal(Severance.Id, state.RootElement.GetProperty("answer").GetProperty("id").GetGuid());
        using var stats = JsonDocument.Parse(Device.Preferences[StatsKey]);
        Assert.Equal(1, stats.RootElement.GetProperty("played").GetInt32());
        Assert.Equal(1, stats.RootElement.GetProperty("won").GetInt32());
        Assert.Equal($"{Today:yyyy-MM-dd}", stats.RootElement.GetProperty("lastWon").GetString());
    }

    [Fact]
    public void Coming_back_to_a_finished_day_shows_how_it_went_and_asks_for_no_guess()
    {
        Played(Wrong(Lost), Right(Severance));
        Record(played: 1, won: 1, streak: 1, best: 1, lastPlayed: Today, lastWon: Today);

        var cut = Open();

        Assert.Contains("Got it in 2.", cut.Markup);
        Assert.Equal("#42 · 2 of 6 guesses", Text(cut.Find(".puzzle-head")));
        Assert.Equal(["Premiered in the 2020s", "A thriller", "Stars Adam Scott"], Clues(cut));
        Assert.Empty(cut.FindAll("input[type=search]"));
        Assert.Equal(["1 played", "100% solved", "1 in a row", "1 best run"], RecordShown(cut));
        Assert.Empty(Service.Sent(HttpMethod.Post, Guesses));
    }

    [Fact]
    public void Coming_back_mid_way_carries_on_from_the_guesses_made()
    {
        Played(Wrong(Lost));

        var cut = Open();

        Assert.Equal(["Lost"], Guessed(cut));
        Assert.Equal("#42 · 1 of 6 guesses", Text(cut.Find(".puzzle-head")));
        Assert.Equal(["Premiered in the 2020s", "A thriller"], Clues(cut));
        Assert.NotNull(cut.Find("input[type=search]"));
    }

    [Fact]
    public void A_show_already_guessed_isnt_offered_again()
    {
        Played(Wrong(Lost));
        var cut = Open();
        Service.Get($"{Suggest}?q=Lost", new[] { Lost });

        cut.Find("input[type=search]").Input("Lost");

        cut.WaitForAssertion(() => Assert.Contains("You've already picked that one.", cut.Markup), Typing);
        Assert.Empty(cut.FindAll("[role=option]"));
    }

    [Fact]
    public void What_the_device_holds_that_cant_be_read_is_passed_over()
    {
        Device.Preferences[StateKey] = "{not json";
        Device.Preferences[StatsKey] = "nor this";

        var cut = Open();

        Assert.Equal("#42 · 0 of 6 guesses", Text(cut.Find(".puzzle-head")));
        Assert.DoesNotContain("Your record", cut.Markup);
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_guess_that_cant_be_checked_says_so_isnt_counted_and_can_be_made_again()
    {
        var cut = Open();
        Service.Fails(HttpMethod.Post, Guesses);

        Guess(cut, Lost);

        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll(".puzzle-guess"));
        Assert.Equal("#42 · 0 of 6 guesses", Text(cut.Find(".puzzle-head")));
        Assert.DoesNotContain("Checking…", cut.Markup);
        Assert.False(Device.Preferences.ContainsKey(StateKey));

        Service.On(HttpMethod.Post, Guesses, _ => Service.Json(Wrong(Lost)));
        Guess(cut, Lost);

        cut.WaitForAssertion(() => Assert.Equal(["Lost"], Guessed(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
        // Still the first turn: the one that failed didn't use it up.
        Assert.All(Service.Sent(HttpMethod.Post, Guesses), sent => Assert.EndsWith("\"attempt\":1}", sent, StringComparison.Ordinal));
    }

    [Fact(Skip = "BUG: a guess answered 404 (no puzzle for that day any more) is dropped without a word: the pick vanishes and nothing is said")]
    public void A_guess_the_service_has_no_answer_for_says_so()
    {
        // The day turned over on the server, or the puzzle was withdrawn: a 404, which the client reads as nothing.
        var cut = Open();
        Service.Fails(HttpMethod.Post, Guesses, System.Net.HttpStatusCode.NotFound);

        Guess(cut, Lost);

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Post, Guesses)));
        cut.WaitForElement("[role=alert]", TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Sharing_a_win_gives_the_number_the_turns_and_the_squares_but_not_the_show()
    {
        var sharing = new Sharing(Device);
        Services.AddSingleton<IPlatformServices>(sharing);
        Played(Wrong(Lost), Right(Severance));
        var cut = Open();

        cut.FindAll("button").Single(b => b.TextContent == "Share result").Click();

        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), b => b.TextContent == "Copied"));
        Assert.Equal(("Couch Club · Guess the show #42 · 2/6 ⬛🟩", "https://tv.example/puzzle"), Assert.Single(sharing.Shared));
    }

    [Fact]
    public void Sharing_a_loss_gives_an_x_for_the_turns()
    {
        var sharing = new Sharing(Device);
        Services.AddSingleton<IPlatformServices>(sharing);
        Played(Wrong(Lost), Wrong(Fringe, answer: Of(Severance)));
        var cut = Open(maxGuesses: 2);

        cut.FindAll("button").Single(b => b.TextContent == "Share result").Click();

        cut.WaitForAssertion(() => Assert.Equal(("Couch Club · Guess the show #42 · X/2 ⬛⬛", "https://tv.example/puzzle"), Assert.Single(sharing.Shared)));
    }

    [Fact]
    public void A_result_that_couldnt_be_shared_isnt_said_to_be_copied()
    {
        // The stand-in device shares nothing.
        Played(Right(Severance));
        var cut = Open();

        cut.FindAll("button").Single(b => b.TextContent == "Share result").Click();

        Assert.Contains(cut.FindAll("button"), b => b.TextContent == "Share result");
        Assert.DoesNotContain("Copied", cut.Markup);
    }

    /// <summary>
    /// A device that shares what it is given, and is the stand-in device for the rest.
    /// </summary>
    private sealed class Sharing(Device device) : IPlatformServices
    {
        public List<(string Title, string Url)> Shared { get; } = [];

        public bool SupportsPush => device.SupportsPush;

        public string PublicWebAddress => device.PublicWebAddress;

        public Task<string?> GetDeviceTimeZoneAsync() => device.GetDeviceTimeZoneAsync();

        public Task<bool> EnablePushAsync() => device.EnablePushAsync();

        public Task SaveTextFileAsync(string fileName, string content) => device.SaveTextFileAsync(fileName, content);

        public Task<string?> GetPreferenceAsync(string key) => device.GetPreferenceAsync(key);

        public Task SetPreferenceAsync(string key, string? value) => device.SetPreferenceAsync(key, value);

        public Task<bool> ShareLinkAsync(string title, string url)
        {
            Shared.Add((title, url));
            return Task.FromResult(true);
        }
    }
}
