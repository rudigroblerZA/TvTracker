using System.Net;
using System.Net.Http.Json;
using Catalog.API.Apis;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.IntegrationEvents;

namespace Catalog.IntegrationTests;

/// <summary>
/// Who made a show and what else they made, a show's memorable lines, and the two games (Who Said It and the daily
/// puzzle), asked over HTTP (<see cref="CatalogApp"/>). One show with makers, a quotes page and two episodes; one of
/// its maker's other shows; and thirty-one near-identical hits for the puzzle to pick its answer from. The clock is
/// moved to a week after the puzzle's first day.
/// </summary>
public sealed class MakersQuotesAndGamesApiTests(CatalogApp app) : IClassFixture<CatalogApp>, IAsyncLifetime
{
    private static readonly DateTimeOffset Today = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid SaltRoad = Guid.NewGuid(), IronCoast = Guid.NewGuid(), NoQuotes = Guid.NewGuid(), Outsider = Guid.NewGuid();
    private static readonly Guid Noor = Guid.NewGuid(), Omar = Guid.NewGuid(), Pia = Guid.NewGuid();
    private static readonly Guid First = Guid.NewGuid(), Second = Guid.NewGuid(), IronPilot = Guid.NewGuid();

    // What each line of Salt Road's page was said by, under the fullest name the page gives the speaker.
    private static readonly Dictionary<string, string> SaidBy = new()
    {
        ["We leave at dawn, whatever the weather says."] = "Mara Quinn",
        ["Then I had better find my good boots tonight."] = "Tom",
        ["Nobody crosses the flats twice in one season."] = "Mara Quinn",
        ["I counted every mile and it still surprised me."] = "Tom",
        ["The well is dry and so is my patience."] = "Bea",
        ["Salt keeps everything except a promise."] = "Bea",
        ["We should have turned back at the ridge."] = "Tom",
        ["And miss the best part of the whole road?"] = "Mara Quinn",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        app.Time.SetUtcNow(Today);
        await using var db = app.Context();
        if (await db.Shows.AnyAsync(Ct))
        {
            return;
        }

        db.Shows.AddRange(
            new Show
            {
                Id = SaltRoad,
                Source = "test",
                ExternalId = "s1",
                Title = "Salt Road",
                Popularity = 80,
                Episodes = [Episode(First, 1, 1, "Dawn"), Episode(Second, 1, 2, "The Ridge")],
                Creatives =
                [
                    new ShowCreative
                    {
                        Person = new Person { Id = Noor, Name = "Noor Haddad", ExternalId = "pn", CareerRefreshedAtUtc = Today.UtcDateTime.AddDays(-2) },
                        Roles = ["Creator", "Executive Producer"], Order = 0,
                    },
                    new ShowCreative { Person = new Person { Id = Omar, Name = "Omar Reed" }, Roles = ["Executive Producer"], Order = 1 },
                    // Known to the provider, but what else she made hasn't been fetched.
                    new ShowCreative { Person = new Person { Id = Pia, Name = "Pia Lund", ExternalId = "pp" }, Roles = ["Developer"], Order = 2 },
                ],
            },
            new Show { Id = IronCoast, Source = "test", ExternalId = "m2", Title = "Iron Coast", Popularity = 60, Episodes = [Episode(IronPilot, 1, 1, "Landfall")] },
            new Show { Id = NoQuotes, Source = "test", ExternalId = "nq", Title = "Quiet Hours", Popularity = 5 },
            new Show
            {
                Id = Outsider,
                Source = "test",
                ExternalId = "out",
                Title = "Outsider",
                Popularity = 40,
                Status = ShowStatus.Ended,
                Network = "CBS",
                Genres = ["Comedy", "Drama"],
                FirstAirDate = new DateOnly(1990, 1, 1),
                Cast = [new CastMember { Person = new Person { Id = Guid.NewGuid(), Name = "Common Face" }, Character = "Clerk", Order = 0 }],
            });

        db.MadeShows.AddRange(
            Made("s1", "Salt Road", new DateOnly(2021, 1, 1), ShowStatus.Airing, 8.5),
            Made("m2", "Iron Coast", new DateOnly(2019, 5, 1), ShowStatus.Ended, 8.0, ended: new DateOnly(2022, 6, 1), popularity: 60),
            Made("m3", "Glass Bay", new DateOnly(2027, 2, 1), ShowStatus.Upcoming, null),
            Made("m4", "Untitled Project", null, ShowStatus.Upcoming, null),
            Made("m5", "Dust", new DateOnly(2026, 3, 1), ShowStatus.Airing, 7.5),
            Made("m6", "Quiz Night", new DateOnly(2010, 9, 1), ShowStatus.Ended, 9.0, kind: "game-show"));

        db.QuoteSources.AddRange(
            new ShowQuoteSource { ShowId = SaltRoad, Page = "Salt Road (TV series)", CheckedAtUtc = Today.UtcDateTime, FetchedAtUtc = Today.UtcDateTime },
            new ShowQuoteSource { ShowId = IronCoast, Page = "Iron Coast", CheckedAtUtc = Today.UtcDateTime, FetchedAtUtc = Today.UtcDateTime },
            // Looked for and not found.
            new ShowQuoteSource { ShowId = NoQuotes, Page = null, CheckedAtUtc = Today.UtcDateTime });
        db.Quotes.AddRange(
            Line(SaltRoad, 0, null, null, [""], ["A show about salt, and about the road."]),
            Line(SaltRoad, 1, 1, 1, ["Mara", "Tom"], ["We leave at dawn, whatever the weather says.", "Then I had better find my good boots tonight."]),
            Line(SaltRoad, 2, 1, 1, ["Mara Quinn"], ["Nobody crosses the flats twice in one season."]),
            Line(SaltRoad, 3, 1, 1, ["Tom"], ["I counted every mile and it still surprised me."]),
            Line(SaltRoad, 4, 1, 1, ["Bea", "Bea"], ["The well is dry and so is my patience.", "Salt keeps everything except a promise."]),
            Line(SaltRoad, 5, 1, 2, ["Tom", "Mara"], ["We should have turned back at the ridge.", "And miss the best part of the whole road?"]),
            // An episode the catalog doesn't have.
            Line(SaltRoad, 6, 9, 9, ["Tom"], ["This one belongs to no episode we have."]),
            Line(IronCoast, 0, 1, 1, ["Captain"], ["A long line about the tide that goes on for quite a while longer than the others do."]),
            Line(IronCoast, 1, 1, 1, ["Captain"], ["Hold fast."]),
            Line(IronCoast, 2, 1, 1, ["Captain"], ["Steady now."]),
            Line(IronCoast, 3, 1, 1, ["Captain"], ["Bring her about."]));

        // The puzzle's pool: more shows than the days it won't repeat one for, alike in all but name and cast.
        var common = new Person { Id = Guid.NewGuid(), Name = "Common Face" };
        for (var n = 1; n <= 31; n++)
        {
            var id = Guid.NewGuid();
            db.Shows.Add(new Show
            {
                Id = id,
                Source = "test",
                ExternalId = $"pool{n}",
                Title = $"Pool Show {n:00}",
                Popularity = 99,
                ExternalRating = 8,
                Status = ShowStatus.Airing,
                Network = "HBO",
                Genres = ["Drama"],
                Keywords = ["scripted", "english"],
                FirstAirDate = new DateOnly(2015, 1, 1),
                Episodes = [Episode(Guid.NewGuid(), 1, 1, "Pilot")],
                Cast =
                [
                    new CastMember { Person = new Person { Id = Guid.NewGuid(), Name = $"Lead {n:00}" }, Character = $"Hero {n:00}", Order = 0 },
                    new CastMember { Person = new Person { Id = Guid.NewGuid(), Name = $"Second {n:00}" }, Character = $"Sidekick {n:00}", Order = 1 },
                    new CastMember { Person = common, Character = "Neighbor", Order = 2 },
                ],
            });
        }
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_shows_makers_are_its_creators_and_developers_with_what_else_they_made_coming_up_first()
    {
        var makers = await app.GetAsync<ShowMakersDto>($"/api/v1/shows/{SaltRoad}/makers");

        // The executive producer who neither created nor developed it isn't a maker.
        Assert.Equal([("Noor Haddad", false), ("Pia Lund", true)], makers.Makers.Select(m => (m.Name, m.CreditsPending)));
        Assert.Equal(["Creator"], makers.Makers[0].Roles);
        // Dated upcoming shows, then the rest newest first, then upcoming ones with no date; never the show itself.
        Assert.Equal(["Glass Bay", "Dust", "Iron Coast", "Quiz Night", "Untitled Project"], makers.Makers[0].Shows.Select(s => s.Title));
        var (glassBay, dust, ironCoast, untitled) = (makers.Makers[0].Shows[0], makers.Makers[0].Shows[1], makers.Makers[0].Shows[2], makers.Makers[0].Shows[4]);
        Assert.Equal((true, true, false, false), (glassBay.New, dust.New, ironCoast.New, untitled.New));
        Assert.Equal(((Guid?)IronCoast, 2019, 2022), (ironCoast.ShowId, ironCoast.From!.Value, ironCoast.To!.Value));
        Assert.Null(glassBay.ShowId);
        Assert.Empty(makers.Makers[1].Shows);
    }

    [Fact]
    public async Task A_show_the_catalog_doesnt_have_has_no_makers()
    {
        using var response = await app.Client.GetAsync($"/api/v1/shows/{Guid.NewGuid()}/makers", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Makers_for_you_ranks_the_makers_of_loved_shows_and_picks_their_story_shows_the_member_doesnt_know()
    {
        using var member = app.ClientFor("member-1");

        using var response = await member.PostAsJsonAsync("/api/v1/makers/for-you",
            new MakersForYouRequest([new LovedShowInput(SaltRoad, 2)], [IronCoast]), Ct);
        var forYou = (await response.Content.ReadFromJsonAsync<MakersForYouDto>(Ct))!;

        Assert.Equal((1, 1), (forYou.LovedShows, forYou.MakersPending));
        Assert.Equal([("Noor Haddad", 2d, 2, false), ("Pia Lund", 2d, 0, true)], forYou.Makers.Select(m => (m.Name, m.Love, m.OtherShows, m.Pending)));
        Assert.Equal([new ShowRefDto(SaltRoad, "Salt Road")], forYou.Makers[0].LovedShows);
        // New: the dated upcoming show, then the one that started this year. The game show and the undated one are left out.
        Assert.Equal([("Glass Bay", 1.4), ("Dust", 1.5)], forYou.New.Select(p => (p.Show.Title, p.Score)));
        Assert.Equal(("Noor Haddad", "Salt Road"), (forYou.New[0].By[0].Name, forYou.New[0].By[0].Because.Title));
        // The older show is one they said they know.
        Assert.Empty(forYou.Picks);
    }

    [Fact]
    public async Task Makers_for_you_picks_an_older_show_the_member_hasnt_seen()
    {
        using var member = app.ClientFor("member-1");

        using var response = await member.PostAsJsonAsync("/api/v1/makers/for-you", new MakersForYouRequest([new LovedShowInput(SaltRoad, 2)], []), Ct);
        var forYou = (await response.Content.ReadFromJsonAsync<MakersForYouDto>(Ct))!;

        var pick = Assert.Single(forYou.Picks);
        Assert.Equal(("Iron Coast", (Guid?)IronCoast, 1.6), (pick.Show.Title, pick.Show.ShowId, pick.Score));
        Assert.Equal(3, forYou.Makers[0].OtherShows);
    }

    [Fact]
    public async Task Makers_for_you_needs_a_member_and_both_lists()
    {
        using var member = app.ClientFor("member-1");

        using var visitor = await app.Client.PostAsJsonAsync("/api/v1/makers/for-you", new MakersForYouRequest([], []), Ct);
        using var noKnown = await member.PostAsJsonAsync("/api/v1/makers/for-you", new { loved = Array.Empty<LovedShowInput>() }, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, visitor.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noKnown.StatusCode);
    }

    [Fact]
    public async Task A_shows_lines_lead_with_those_about_the_whole_show_and_count_only_episodes_the_catalog_has()
    {
        var quotes = await app.GetAsync<ShowQuotesDto>($"/api/v1/shows/{SaltRoad}/quotes");

        Assert.Equal("https://en.wikiquote.org/wiki/Salt_Road_(TV_series)", quotes.PageUrl);
        var about = Assert.Single(quotes.Lines);
        Assert.Equal(new QuoteLineDto(null, "A show about salt, and about the road."), Assert.Single(about.Lines));
        Assert.Null(quotes.FromEpisode);
        Assert.Equal([new QuoteEpisodeDto(First, 1, 1, 4), new QuoteEpisodeDto(Second, 1, 2, 1)], quotes.Episodes);
        Assert.Equal(6, quotes.Total);
    }

    [Fact]
    public async Task With_no_lines_about_the_whole_show_its_first_episodes_shortest_three_stand_in_in_page_order()
    {
        var quotes = await app.GetAsync<ShowQuotesDto>($"/api/v1/shows/{IronCoast}/quotes");

        Assert.Equal(new QuoteEpisodeDto(IronPilot, 1, 1, 4), quotes.FromEpisode);
        Assert.Equal(["Hold fast.", "Steady now.", "Bring her about."], quotes.Lines.Select(q => q.Lines[0].Text));
        Assert.Equal("Captain", quotes.Lines[0].Lines[0].Speaker);
        Assert.Equal(4, quotes.Total);
    }

    [Fact]
    public async Task An_episodes_lines_are_its_own_with_each_speaker()
    {
        var quotes = await app.GetAsync<EpisodeQuotesDto>($"/api/v1/episodes/{Second}/quotes");

        var exchange = Assert.Single(quotes.Quotes);
        Assert.Equal([new QuoteLineDto("Tom", "We should have turned back at the ridge."), new QuoteLineDto("Mara", "And miss the best part of the whole road?")], exchange.Lines);
        Assert.Equal(0, quotes.More);
        Assert.Equal(4, (await app.GetAsync<EpisodeQuotesDto>($"/api/v1/episodes/{First}/quotes")).Quotes.Count);
    }

    [Fact]
    public async Task A_show_with_no_quotes_page_has_no_lines()
    {
        using var looked = await app.Client.GetAsync($"/api/v1/shows/{NoQuotes}/quotes", Ct);
        using var never = await app.Client.GetAsync($"/api/v1/shows/{Outsider}/quotes", Ct);
        using var episode = await app.Client.GetAsync($"/api/v1/episodes/{Guid.NewGuid()}/quotes", Ct);

        Assert.Equal(HttpStatusCode.NotFound, looked.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, never.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, episode.StatusCode);
    }

    [Fact]
    public async Task Who_said_it_asks_lines_from_watched_episodes_once_each_with_the_shows_characters_to_choose_from()
    {
        using var response = await app.Client.PostAsJsonAsync("/api/v1/quiz/who-said-it", new WhoSaidItRequest([First, Second], 10), Ct);
        var round = (await response.Content.ReadFromJsonAsync<WhoSaidItRoundDto>(Ct))!;

        Assert.True(round.FromWatched);
        // Every line of the two episodes; the one from an episode the catalog doesn't have is never asked.
        Assert.Equal(SaidBy.Keys.Order(), round.Questions.Select(q => q.Line).Order());
        Assert.All(round.Questions, q =>
        {
            Assert.Equal(SaidBy[q.Line], q.Answer);
            Assert.Equal(["Bea", "Mara Quinn", "Tom"], q.Options.Order());
            Assert.Equal(("Salt Road", "https://en.wikiquote.org/wiki/Salt_Road_(TV_series)"), (q.ShowTitle, q.PageUrl));
            Assert.Equal(q.EpisodeNumber == 1 ? First : Second, q.EpisodeId);
        });
    }

    [Fact]
    public async Task Who_said_it_falls_back_to_first_episodes_of_popular_shows_when_the_watched_ones_cant_make_a_round()
    {
        // One exchange between two characters isn't enough to choose from.
        using var response = await app.Client.PostAsJsonAsync("/api/v1/quiz/who-said-it", new WhoSaidItRequest([Second]), Ct);
        var round = (await response.Content.ReadFromJsonAsync<WhoSaidItRoundDto>(Ct))!;

        Assert.False(round.FromWatched);
        Assert.Equal(WhoSaidItApi.DefaultCount, round.Questions.Count);
        Assert.All(round.Questions, q => Assert.Equal((First, 1, 1), (q.EpisodeId, q.SeasonNumber, q.EpisodeNumber)));
        Assert.Equal(round.Questions.Count, round.Questions.Select(q => q.Line).Distinct().Count());
    }

    [Fact]
    public async Task Who_said_it_refuses_more_than_5000_episodes()
    {
        using var response = await app.Client.PostAsJsonAsync("/api/v1/quiz/who-said-it",
            new WhoSaidItRequest(Enumerable.Range(0, 5001).Select(_ => Guid.NewGuid()).ToList()), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_days_puzzle_is_numbered_from_its_first_day_and_starts_with_one_clue()
    {
        var puzzle = await app.GetAsync<PuzzleDto>("/api/v1/puzzles/2026-11-05");

        Assert.Equal((8, new DateOnly(2026, 11, 5), 6), (puzzle.Number, puzzle.Date, puzzle.MaxGuesses));
        Assert.Equal(new PuzzleClueDto("kind", 0, "A scripted series"), Assert.Single(puzzle.Clues));
    }

    [Fact]
    public async Task Only_yesterdays_todays_and_tomorrows_puzzles_can_be_played()
    {
        using var yesterday = await app.Client.GetAsync("/api/v1/puzzles/2026-11-04", Ct);
        using var tomorrow = await app.Client.GetAsync("/api/v1/puzzles/2026-11-06", Ct);
        using var lastWeek = await app.Client.GetAsync("/api/v1/puzzles/2026-10-30", Ct);
        using var nextWeek = await app.Client.GetAsync("/api/v1/puzzles/2026-11-12", Ct);

        Assert.Equal(HttpStatusCode.OK, yesterday.StatusCode);
        Assert.Equal(HttpStatusCode.OK, tomorrow.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, lastWeek.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, nextWeek.StatusCode);
    }

    [Fact]
    public async Task A_wrong_guess_is_compared_with_the_answer_and_earns_the_next_clues_without_giving_it_away()
    {
        var guess = await GuessAsync(Outsider, attempt: 2);

        Assert.False(guess.Correct);
        Assert.Null(guess.Answer);
        Assert.Equal(["kind", "decade"], guess.Clues.Select(c => c.Key));
        Assert.Equal("It premiered in the 2010s", guess.Clues[1].Text);
        var feedback = guess.Feedback;
        Assert.Equal(("Outsider", 1990, "later", false), (feedback.Guess.Title, feedback.GuessYear!.Value, feedback.Year, feedback.YearClose));
        Assert.Equal(("CBS", "different"), (feedback.GuessNetwork, feedback.Network));
        Assert.Equal([new PuzzleGenreDto("Comedy", false), new PuzzleGenreDto("Drama", true)], feedback.Genres);
        Assert.False(feedback.SameKind);
        // The guess has no aired seasons and the answer one: more, but close.
        Assert.Equal((0, "more", true), (feedback.GuessSeasons, feedback.Seasons, feedback.SeasonsClose));
        Assert.Equal(("ended", false), (feedback.GuessStatus, feedback.SameStatus));
        Assert.Equal(["Common Face"], feedback.SharedCast);
    }

    [Fact]
    public async Task The_last_wrong_guess_gives_the_answer_and_guessing_it_wins_with_the_clues_earned_so_far()
    {
        var last = await GuessAsync(Outsider, attempt: 6);
        var answer = last.Answer!;
        var number = answer.Title[^2..];

        var fifth = await GuessAsync(Outsider, attempt: 5);
        var won = await GuessAsync(answer.Id, attempt: 3);

        Assert.StartsWith("Pool Show ", answer.Title, StringComparison.Ordinal);
        Assert.Equal(
            ["A scripted series", "It premiered in the 2010s", "It's on HBO", $"One of its characters: Sidekick {number}", $"It stars Lead {number} as Hero {number}"],
            fifth.Clues.Select(c => c.Text));
        Assert.True(won.Correct);
        Assert.Equal(answer, won.Answer);
        // Two wrong guesses came before the third: the clues those earned, not a third's.
        Assert.Equal(["kind", "decade"], won.Clues.Select(c => c.Key));
        Assert.Equal(("same", "same", "same", true, true), (won.Feedback.Year, won.Feedback.Network, won.Feedback.Seasons, won.Feedback.SameKind, won.Feedback.SameStatus));
    }

    [Fact]
    public async Task A_guess_needs_an_attempt_from_one_to_six_and_a_show_the_catalog_has()
    {
        using var seventh = await app.Client.PostAsJsonAsync("/api/v1/puzzles/2026-11-05/guesses", new PuzzleGuessRequest(Outsider, 7), Ct);
        using var unknown = await app.Client.PostAsJsonAsync("/api/v1/puzzles/2026-11-05/guesses", new PuzzleGuessRequest(Guid.NewGuid(), 1), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, seventh.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    private async Task<PuzzleGuessDto> GuessAsync(Guid showId, int attempt)
    {
        using var response = await app.Client.PostAsJsonAsync("/api/v1/puzzles/2026-11-05/guesses", new PuzzleGuessRequest(showId, attempt), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PuzzleGuessDto>(Ct))!;
    }

    private static Episode Episode(Guid id, int season, int number, string title) => new()
    {
        Id = id,
        ExternalId = id.ToString("N"),
        SeasonNumber = season,
        EpisodeNumber = number,
        Title = title,
        AirsAtUtc = Today.AddYears(-1).AddDays(number),
    };

    private static PersonMadeShow Made(string externalId, string title, DateOnly? premiered, ShowStatus status, double? rating, DateOnly? ended = null,
        double popularity = 50, string kind = "scripted") => new()
        {
            PersonId = Noor,
            ShowExternalId = externalId,
            Title = title,
            Premiered = premiered,
            Ended = ended,
            Status = status,
            Rating = rating,
            Popularity = popularity,
            Kind = kind,
            Roles = ["Creator"],
        };

    private static Quote Line(Guid showId, int position, int? season, int? episode, List<string> speakers, List<string> lines) =>
        new() { Id = Guid.NewGuid(), ShowId = showId, Position = position, SeasonNumber = season, EpisodeNumber = episode, Speakers = speakers, Lines = lines };
}
