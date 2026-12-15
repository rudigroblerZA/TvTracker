using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Social.API.Apis;
using Social.API.IntegrationEvents;
using Social.Data;
using TvTracker.IntegrationEvents;

namespace Social.IntegrationTests;

/// <summary>
/// Plot twist over HTTP: what a group is offered, opening a league, its questions, and the lock.
/// </summary>
public sealed class PredictionsApiTests(SocialApp app) : IClassFixture<SocialApp>
{
    private static readonly NewQuestion[] Two = [new("yes-no", "Does it end on a cliffhanger?"), new("pick-one", "Who gets the last line?", ["Ada", "Bob"])];

    private async Task<(string Id, HttpClient Client)> MemberAsync(string name, bool shares = true)
    {
        var id = await app.PersonAsync(name, shares: shares);
        return (id, app.ClientFor(id, name));
    }

    private static async Task<HttpResponseMessage> RespondAsync(HttpClient client, HttpMethod method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body ?? new { }) };
        return await client.SendAsync(request, Ct);
    }

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? body = null)
    {
        using var response = await RespondAsync(client, method, url, body);
        return await SocialApp.ReadAsync<T>(response, $"{method} {url}");
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, HttpMethod method, string url, object? body = null)
    {
        using var response = await RespondAsync(client, method, url, body);
        return response.StatusCode;
    }

    private static async Task<Guid> GroupOfAsync(HttpClient creator, params HttpClient[] others)
    {
        var group = await SendAsync<GroupDto>(creator, HttpMethod.Post, "/api/v1/groups", new NewGroup("Housemates"));
        var invite = await SendAsync<InviteDto>(creator, HttpMethod.Post, "/api/v1/invites", new NewInvite(group.Id));
        foreach (var other in others)
        {
            await SendAsync<AcceptedInviteDto>(other, HttpMethod.Post, $"/api/v1/invites/{invite.Code}/accept");
        }
        return group.Id;
    }

    /// <summary>
    /// A show with one season of <paramref name="episodes"/>, a day apart, the last airing <paramref name="finaleIn"/>
    /// from now; the finale's id.
    /// </summary>
    private async Task<(Guid ShowId, Guid FinaleId)> ShowAsync(string title, TimeSpan finaleIn, int episodes = 3, string? followedBy = null)
    {
        var show = new ShowCopy { ShowId = Guid.NewGuid(), Title = title };
        var rows = Enumerable.Range(1, episodes).Select(n => new EpisodeCopy
        {
            EpisodeId = Guid.NewGuid(),
            ShowId = show.ShowId,
            SeasonNumber = 1,
            EpisodeNumber = n,
            AirsAtUtc = app.Time.GetUtcNow() + finaleIn - TimeSpan.FromDays(episodes - n)
        }).ToList();
        await app.HasAsync([show, .. rows]);
        if (followedBy is not null)
        {
            await app.HasAsync(new UserShow { UserId = followedBy, ShowId = show.ShowId, Followed = true });
        }
        return (show.ShowId, rows[^1].EpisodeId);
    }

    /// <summary>
    /// The episode airs. The clock of these tests only goes forward, so the air time comes to it.
    /// </summary>
    private async Task AirsAsync(Guid episodeId)
    {
        await using var db = app.Context();
        await db.Episodes.Where(e => e.EpisodeId == episodeId).ExecuteUpdateAsync(e => e.SetProperty(x => x.AirsAtUtc, app.Time.GetUtcNow()), Ct);
    }

    private Task WatchedAsync(Guid showId, Guid episodeId, params string[] members) =>
        app.HasAsync([.. members.Select(m => new UserWatch { UserId = m, ShowId = showId, EpisodeId = episodeId, WatchedAtUtc = app.Time.GetUtcNow().UtcDateTime })]);

    private static Task<LeagueDto> PredictAsync(HttpClient client, Guid leagueId, params (Guid Question, string? Value)[] answers) =>
        SendAsync<LeagueDto>(client, HttpMethod.Put, $"/api/v1/leagues/{leagueId}/predictions", new NewPredictions([.. answers.Select(a => new NewPrediction(a.Question, a.Value))]));

    private static Task<LeagueDto> SayAsync(HttpClient client, Guid questionId, string value) =>
        SendAsync<LeagueDto>(client, HttpMethod.Put, $"/api/v1/questions/{questionId}/answer-vote", new NewAnswerVote(value));

    private static readonly NewQuestion[] Three = [.. Two, new("number", "How many twists?")];

    /// <summary>
    /// A league of the three, all playing, on a finale three days off; its questions are <see cref="Three"/>.
    /// </summary>
    private async Task<(LeagueDto League, Guid ShowId, Guid Finale, Guid GroupId)> LeagueOfAsync(HttpClient opener, params HttpClient[] others)
    {
        var groupId = await GroupOfAsync(opener, others);
        var (showId, finale) = await ShowAsync("Severed", TimeSpan.FromDays(3));
        var league = await SendAsync<LeagueDto>(opener, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale, Three));
        foreach (var other in others)
        {
            // Players are listed in the order they joined.
            app.Time.Advance(TimeSpan.FromSeconds(1));
            await SendAsync<LeagueDto>(other, HttpMethod.Post, $"/api/v1/leagues/{league.Id}/players");
        }
        return (league, showId, finale, groupId);
    }

    [Fact]
    public async Task A_player_answers_and_changes_their_answers_and_sees_nobody_elses()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var (league, _, _, _) = await LeagueOfAsync(adaClient, bobClient);
        Guid cliffhanger = league.Questions[0].Id, lastLine = league.Questions[1].Id, twists = league.Questions[2].Id;

        await PredictAsync(bobClient, league.Id, (cliffhanger, "no"));
        var mine = await PredictAsync(adaClient, league.Id, (cliffhanger, " YES "), (lastLine, "bob"), (twists, "03"));

        Assert.Equal(["yes", "Bob", "3"], mine.Questions.Select(q => q.Mine));
        Assert.All(mine.Questions, q => Assert.Empty(q.Picks!));
        Assert.All(mine.Questions, q => Assert.Null(q.Result));
        Assert.Equal([("Ada", 3), ("Bob", 1)], mine.Players!.Select(p => (p.Name, p.Answered)));
        Assert.All(mine.Players!, p => Assert.Null(p.Points));

        // One changed, one taken back, one left alone.
        mine = await PredictAsync(adaClient, league.Id, (cliffhanger, "no"), (lastLine, ""));
        Assert.Equal(["no", null, "3"], mine.Questions.Select(q => q.Mine));
        Assert.Equal(["no", null, null], (await SocialApp.GetAsync<LeagueDto>(bobClient, $"/api/v1/leagues/{league.Id}")).Questions.Select(q => q.Mine));
    }

    [Theory]
    [InlineData(0, "maybe")]
    [InlineData(1, "Cy")]
    [InlineData(2, "a few")]
    [InlineData(2, "-1")]
    public async Task An_answer_that_isnt_one_is_refused_and_nothing_is_kept(int question, string value)
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (league, _, _, _) = await LeagueOfAsync(adaClient);

        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(adaClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/predictions",
            new NewPredictions([new(league.Questions[0].Id, "yes"), new(league.Questions[question].Id, value)])));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(adaClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/predictions",
            new NewPredictions([new(Guid.NewGuid(), "yes")])));

        Assert.All((await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}")).Questions, q => Assert.Null(q.Mine));
    }

    [Fact]
    public async Task A_question_somebody_has_answered_cant_be_changed_or_removed()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var (league, _, _, _) = await LeagueOfAsync(adaClient, bobClient);
        await PredictAsync(bobClient, league.Id, (league.Questions[0].Id, "yes"));

        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(adaClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/questions", new NewQuestions([Three[1], Three[2]])));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(adaClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/questions",
            new NewQuestions([new("yes-no", "Does it end on a cliffhanger, really?"), Three[1], Three[2]])));
        Assert.Equal(3, (await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}")).Questions.Count);

        // Around it, questions come, go and move, and the answer stays with its question.
        var changed = await SendAsync<LeagueDto>(adaClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/questions",
            new NewQuestions([new("yes-no", "Is there a time jump?"), Three[2], Three[0]]));
        Assert.Equal(["Is there a time jump?", "How many twists?", "Does it end on a cliffhanger?"], changed.Questions.Select(q => q.Text));
        Assert.Equal(league.Questions[0].Id, changed.Questions[2].Id);
        Assert.Equal("yes", (await SocialApp.GetAsync<LeagueDto>(bobClient, $"/api/v1/leagues/{league.Id}")).Questions[2].Mine);
    }

    [Fact]
    public async Task At_the_lock_answers_are_closed_and_everyones_are_shown()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var (_, cyClient) = await MemberAsync("Cy");
        var (league, _, finale, groupId) = await LeagueOfAsync(adaClient, bobClient);
        var cliffhanger = league.Questions[0].Id;
        await PredictAsync(adaClient, league.Id, (cliffhanger, "yes"), (league.Questions[2].Id, "2"));
        await PredictAsync(bobClient, league.Id, (cliffhanger, "no"));

        await AirsAsync(finale);

        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(adaClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/predictions", new NewPredictions([new(cliffhanger, "no")])));
        var locked = await SocialApp.GetAsync<LeagueDto>(bobClient, $"/api/v1/leagues/{league.Id}");
        Assert.Equal(("locked", true, false, false), (locked.State, locked.Locked, locked.Watched, locked.ResultsShown));
        Assert.Equal([("Ada", "yes"), ("Bob", "no")], locked.Questions[0].Picks!.Select(p => (p.Name, p.Value)));
        Assert.Empty(locked.Questions[1].Picks!);
        Assert.Equal([("Ada", "2")], locked.Questions[2].Picks!.Select(p => (p.Name, p.Value)));
        // A member who joins after the lock sees them too, and has none of their own.
        var invite = await SendAsync<InviteDto>(adaClient, HttpMethod.Post, "/api/v1/invites", new NewInvite(groupId));
        await SendAsync<AcceptedInviteDto>(cyClient, HttpMethod.Post, $"/api/v1/invites/{invite.Code}/accept");
        Assert.Empty((await SocialApp.GetAsync<LeagueDto>(cyClient, $"/api/v1/leagues/{league.Id}")).Questions);
        var late = await SendAsync<LeagueDto>(cyClient, HttpMethod.Post, $"/api/v1/leagues/{league.Id}/players");
        Assert.Equal(2, late.Questions[0].Picks!.Count);
        Assert.All(late.Questions, q => Assert.Null(q.Mine));
    }

    [Fact]
    public async Task Only_a_player_who_has_watched_says_what_happened_and_only_after_the_lock()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var (league, showId, finale, _) = await LeagueOfAsync(adaClient, bobClient);
        var cliffhanger = league.Questions[0].Id;
        await WatchedAsync(showId, finale, ada);

        // Not before it has aired, whatever their history says.
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(adaClient, HttpMethod.Put, $"/api/v1/questions/{cliffhanger}/answer-vote", new NewAnswerVote("yes")));
        await AirsAsync(finale);

        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(bobClient, HttpMethod.Put, $"/api/v1/questions/{cliffhanger}/answer-vote", new NewAnswerVote("yes")));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(adaClient, HttpMethod.Put, $"/api/v1/questions/{cliffhanger}/answer-vote", new NewAnswerVote("maybe")));
        var said = await SayAsync(adaClient, cliffhanger, "Yes");

        // Alone, she proposes: it waits a day for the others.
        Assert.Equal(("settling", true, true), (said.State, said.Watched, said.ResultsShown));
        var result = said.Questions[0].Result!;
        Assert.Equal((false, null, "yes", (app.Time.GetUtcNow() + TimeSpan.FromHours(24)).UtcDateTime), (result.Settled, result.Answer, result.MyVote, result.SettlesAtUtc));
        Assert.Equal([("yes", 1)], result.Votes.Select(v => (v.Value, v.Votes)));
    }

    [Fact]
    public async Task How_it_went_is_kept_from_a_player_who_hasnt_watched_unless_they_ask()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (_, cyClient) = await MemberAsync("Cy");
        var (league, showId, finale, _) = await LeagueOfAsync(adaClient, bobClient, cyClient);
        var cliffhanger = league.Questions[0].Id;
        await PredictAsync(cyClient, league.Id, (cliffhanger, "yes"));
        await AirsAsync(finale);
        await WatchedAsync(showId, finale, ada, bob);
        await SayAsync(adaClient, cliffhanger, "yes");
        await SayAsync(bobClient, cliffhanger, "yes");

        var unwatched = await SocialApp.GetAsync<LeagueDto>(cyClient, $"/api/v1/leagues/{league.Id}");

        Assert.Equal(("settling", false, false), (unwatched.State, unwatched.Watched, unwatched.ResultsShown));
        Assert.All(unwatched.Questions, q => Assert.Null(q.Result));
        Assert.All(unwatched.Players!, p => Assert.Null(p.Points));
        // Their own and the others' picks aren't the story: those they see.
        Assert.Equal("yes", Assert.Single(unwatched.Questions[0].Picks!).Value);

        var anyway = await SocialApp.GetAsync<LeagueDto>(cyClient, $"/api/v1/leagues/{league.Id}?spoilers=true");
        Assert.Equal((true, false), (anyway.ResultsShown, anyway.Watched));
        Assert.Equal((true, "yes"), (anyway.Questions[0].Result!.Settled, anyway.Questions[0].Result!.Answer));
        Assert.Equal(("Cy", 10), (anyway.Players![0].Name, anyway.Players[0].Points));
        // Seeing isn't settling.
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(cyClient, HttpMethod.Put, $"/api/v1/questions/{league.Questions[1].Id}/answer-vote", new NewAnswerVote("Ada")));
    }

    [Fact]
    public async Task Two_who_agree_settle_an_answer_at_once_and_it_scores()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (cy, cyClient) = await MemberAsync("Cy");
        var (league, showId, finale, groupId) = await LeagueOfAsync(adaClient, bobClient, cyClient);
        Guid cliffhanger = league.Questions[0].Id, lastLine = league.Questions[1].Id, twists = league.Questions[2].Id;
        await PredictAsync(adaClient, league.Id, (cliffhanger, "yes"), (lastLine, "Ada"), (twists, "3"));
        await PredictAsync(bobClient, league.Id, (cliffhanger, "no"), (lastLine, "Bob"), (twists, "4"));
        await PredictAsync(cyClient, league.Id, (cliffhanger, "yes"), (twists, "9"));
        await AirsAsync(finale);
        await WatchedAsync(showId, finale, ada, bob, cy);

        await SayAsync(adaClient, cliffhanger, "yes");
        var settled = await SayAsync(bobClient, cliffhanger, "yes");

        Assert.Equal((true, "yes", null), (settled.Questions[0].Result!.Settled, settled.Questions[0].Result!.Answer, settled.Questions[0].Result!.SettlesAtUtc));
        Assert.Equal("settling", settled.State);
        // Final is final.
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(cyClient, HttpMethod.Put, $"/api/v1/questions/{cliffhanger}/answer-vote", new NewAnswerVote("no")));
        // Bob first says one thing and then agrees: what he says last counts.
        await SayAsync(bobClient, lastLine, "Ada");
        await SayAsync(bobClient, lastLine, "Bob");
        await SayAsync(cyClient, lastLine, "Bob");
        await SayAsync(adaClient, twists, "4");
        var scored = await SayAsync(cyClient, twists, "4");

        Assert.Equal("scored", scored.State);
        Assert.Equal(["yes", "Bob", "4"], scored.Questions.Select(q => q.Result!.Answer));
        // Bob: last line 15 + twists exact 15. Ada: cliffhanger 10 + twists one off 8. Cy: cliffhanger 10.
        Assert.Equal([("Bob", 30), ("Ada", 18), ("Cy", 10)], scored.Players!.Select(p => (p.Name, p.Points!.Value)));
        Assert.Equal("scored", Assert.Single(await SocialApp.GetAsync<List<LeagueSummaryDto>>(adaClient, $"/api/v1/groups/{groupId}/leagues")).State);
        // Each player is told the results are in, once, and nothing of how it went.
        var told = News(league.Id, PlotTwistNewsIntegrationEvent.Results);
        Assert.Equal(new[] { ada, bob, cy }.Order(), told.Select(e => e.UserId).Order());
        Assert.All(told, e => Assert.Equal(("Housemates", "Severed", null), (e.GroupName, e.ShowTitle, e.ByName)));
    }

    [Fact]
    public async Task What_one_player_said_is_final_a_day_later_and_a_tie_scores_nobody()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (league, showId, finale, _) = await LeagueOfAsync(adaClient, bobClient);
        Guid cliffhanger = league.Questions[0].Id, lastLine = league.Questions[1].Id;
        await PredictAsync(adaClient, league.Id, (cliffhanger, "yes"), (lastLine, "Ada"));
        await AirsAsync(finale);
        await WatchedAsync(showId, finale, ada, bob);
        await SayAsync(adaClient, cliffhanger, "yes");
        await SayAsync(adaClient, lastLine, "Ada");
        await SayAsync(bobClient, lastLine, "Bob");

        app.Time.Advance(TimeSpan.FromHours(23));
        await app.SettleDueLeaguesAsync();
        Assert.All((await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}")).Questions, q => Assert.False(q.Result!.Settled));

        app.Time.Advance(TimeSpan.FromHours(1));
        await app.SettleDueLeaguesAsync();

        var after = await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}");
        Assert.Equal((true, "yes"), (after.Questions[0].Result!.Settled, after.Questions[0].Result!.Answer));
        Assert.Equal((true, null), (after.Questions[1].Result!.Settled, after.Questions[1].Result!.Answer));
        // The third was never said, so the league isn't scored yet.
        Assert.Equal("settling", after.State);
        Assert.Empty(News(league.Id, PlotTwistNewsIntegrationEvent.Results));

        // The last answer waits its day too, and with it the results are in: told by the background look.
        await SayAsync(bobClient, league.Questions[2].Id, "2");
        app.Time.Advance(TimeSpan.FromHours(24));
        await app.SettleDueLeaguesAsync();
        await app.SettleDueLeaguesAsync();
        Assert.Equal(new[] { ada, bob }.Order(), News(league.Id, PlotTwistNewsIntegrationEvent.Results).Select(e => e.UserId).Order());
        Assert.Equal([("Ada", 10), ("Bob", 0)], after.Players!.Select(p => (p.Name, p.Points!.Value)));
    }

    private List<PlotTwistNewsIntegrationEvent> News(Guid leagueId, string kind) =>
        [.. app.Bus.Of<PlotTwistNewsIntegrationEvent>().Where(e => e.LeagueId == leagueId && e.Kind == kind)];

    [Fact]
    public async Task Opening_a_league_tells_the_other_members()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (cy, cyClient) = await MemberAsync("Cy");
        var groupId = await GroupOfAsync(adaClient, bobClient, cyClient);
        var (_, finale) = await ShowAsync("Severed", TimeSpan.FromDays(3));

        var league = await SendAsync<LeagueDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale, Two));

        var told = News(league.Id, PlotTwistNewsIntegrationEvent.Opened);
        Assert.Equal(new[] { bob, cy }.Order(), told.Select(e => e.UserId).Order());
        Assert.All(told, e => Assert.Equal(("Housemates", "Severed", "Ada"), (e.GroupName, e.ShowTitle, e.ByName)));
        Assert.DoesNotContain(told, e => e.UserId == ada);
    }

    [Fact]
    public async Task A_day_before_the_lock_those_who_havent_answered_everything_are_reminded_once()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (cy, cyClient) = await MemberAsync("Cy");
        var (league, _, _, groupId) = await LeagueOfAsync(adaClient, bobClient);
        // Cy is in the group and doesn't play; Ada has answered everything, Bob one of three.
        var invite = await SendAsync<InviteDto>(adaClient, HttpMethod.Post, "/api/v1/invites", new NewInvite(groupId));
        await SendAsync<AcceptedInviteDto>(cyClient, HttpMethod.Post, $"/api/v1/invites/{invite.Code}/accept");
        await PredictAsync(adaClient, league.Id, (league.Questions[0].Id, "yes"), (league.Questions[1].Id, "Ada"), (league.Questions[2].Id, "1"));
        await PredictAsync(bobClient, league.Id, (league.Questions[0].Id, "no"));

        // More than a day to go: nobody is told.
        app.Time.Advance(TimeSpan.FromDays(1));
        await app.SettleDueLeaguesAsync();
        Assert.Empty(News(league.Id, PlotTwistNewsIntegrationEvent.LocksSoon));

        app.Time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromHours(1));
        await app.SettleDueLeaguesAsync();
        await app.SettleDueLeaguesAsync();

        Assert.Equal(new[] { bob, cy }.Order(), News(league.Id, PlotTwistNewsIntegrationEvent.LocksSoon).Select(e => e.UserId).Order());
        _ = ada;
    }

    [Fact]
    public async Task A_league_opened_within_a_day_of_its_lock_reminds_nobody()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var (_, finale) = await ShowAsync("Severed", TimeSpan.FromHours(20));
        var league = await SendAsync<LeagueDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale, Two));

        await app.SettleDueLeaguesAsync();

        Assert.Empty(News(league.Id, PlotTwistNewsIntegrationEvent.LocksSoon));
        Assert.Single(News(league.Id, PlotTwistNewsIntegrationEvent.Opened));
    }

    [Fact]
    public async Task Leaving_the_group_takes_a_players_part_in_its_leagues()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (league, showId, finale, groupId) = await LeagueOfAsync(adaClient, bobClient);
        await PredictAsync(bobClient, league.Id, (league.Questions[0].Id, "yes"));
        await AirsAsync(finale);
        await WatchedAsync(showId, finale, ada, bob);
        await SayAsync(bobClient, league.Questions[0].Id, "yes");

        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(bobClient, HttpMethod.Delete, $"/api/v1/groups/{groupId}/members/me"));

        var left = await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}");
        Assert.Equal("Ada", Assert.Single(left.Players!).Name);
        Assert.Empty(left.Questions[0].Picks!);
        Assert.Empty(left.Questions[0].Result!.Votes);
        await using var db = app.Context();
        Assert.False(await db.Predictions.AnyAsync(p => p.UserId == bob, Ct));
        Assert.False(await db.AnswerVotes.AnyAsync(v => v.UserId == bob, Ct));
    }

    [Theory]
    [InlineData("GET", "/api/v1/groups/00000000-0000-0000-0000-000000000001/leagues")]
    [InlineData("GET", "/api/v1/groups/00000000-0000-0000-0000-000000000001/league-offers")]
    [InlineData("POST", "/api/v1/groups/00000000-0000-0000-0000-000000000001/leagues")]
    [InlineData("GET", "/api/v1/leagues/00000000-0000-0000-0000-000000000001")]
    [InlineData("PUT", "/api/v1/leagues/00000000-0000-0000-0000-000000000001/questions")]
    [InlineData("POST", "/api/v1/leagues/00000000-0000-0000-0000-000000000001/players")]
    [InlineData("PUT", "/api/v1/leagues/00000000-0000-0000-0000-000000000001/predictions")]
    [InlineData("PUT", "/api/v1/questions/00000000-0000-0000-0000-000000000001/answer-vote")]
    public async Task A_visitor_is_turned_away(string method, string url)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);

        using var response = await app.Visitor.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Someone_outside_the_group_finds_nothing_there()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (_, eveClient) = await MemberAsync("Eve");
        var groupId = await GroupOfAsync(adaClient);
        var (_, finale) = await ShowAsync("Severed", TimeSpan.FromDays(3), followedBy: ada);
        var league = await SendAsync<LeagueDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale, Two));

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(eveClient, HttpMethod.Get, $"/api/v1/groups/{groupId}/leagues"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(eveClient, HttpMethod.Get, $"/api/v1/groups/{groupId}/league-offers"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(eveClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(eveClient, HttpMethod.Get, $"/api/v1/leagues/{league.Id}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(eveClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/questions", new NewQuestions([])));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(eveClient, HttpMethod.Post, $"/api/v1/leagues/{league.Id}/players"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(eveClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/predictions", new NewPredictions([])));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(eveClient, HttpMethod.Put, $"/api/v1/questions/{league.Questions[0].Id}/answer-vote", new NewAnswerVote("yes")));
    }

    [Fact]
    public async Task What_is_offered_is_the_finales_soon_of_shows_the_group_follows()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (cy, cyClient) = await MemberAsync("Cy", shares: false);
        var groupId = await GroupOfAsync(adaClient, bobClient, cyClient);
        var (soonShow, soon) = await ShowAsync("Soon", TimeSpan.FromDays(3), followedBy: bob);
        var (_, sooner) = await ShowAsync("Sooner", TimeSpan.FromDays(1), followedBy: ada);
        await ShowAsync("Far off", TimeSpan.FromDays(45), followedBy: ada);
        await ShowAsync("Aired", TimeSpan.FromDays(-1), followedBy: ada);
        await ShowAsync("Nobody's", TimeSpan.FromDays(2));
        // Cy keeps what they follow to themselves: the others aren't shown it, Cy is.
        var (_, cys) = await ShowAsync("Cy's own", TimeSpan.FromDays(2), followedBy: cy);

        var offers = await SocialApp.GetAsync<LeagueOffersDto>(adaClient, $"/api/v1/groups/{groupId}/league-offers");

        Assert.Equal([sooner, soon], offers.Episodes.Select(e => e.EpisodeId));
        Assert.Equal((soonShow, "Soon", 1, 3), (offers.Episodes[1].ShowId, offers.Episodes[1].ShowTitle, offers.Episodes[1].Season, offers.Episodes[1].Episode));
        Assert.Equal(10, offers.Templates.Count);
        Assert.Equal(10, offers.MaxQuestions);
        var cysOffers = await SocialApp.GetAsync<LeagueOffersDto>(cyClient, $"/api/v1/groups/{groupId}/league-offers");
        Assert.Equal([sooner, cys, soon], cysOffers.Episodes.Select(e => e.EpisodeId));

        // One with a league is no longer offered.
        await SendAsync<LeagueDto>(bobClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(sooner));
        offers = await SocialApp.GetAsync<LeagueOffersDto>(adaClient, $"/api/v1/groups/{groupId}/league-offers");
        Assert.Equal([soon], offers.Episodes.Select(e => e.EpisodeId));
    }

    [Fact]
    public async Task A_member_opens_a_league_with_its_questions_and_the_group_sees_it()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var (showId, finale) = await ShowAsync("Severed", TimeSpan.FromDays(3), followedBy: ada);

        var league = await SendAsync<LeagueDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues",
            new NewLeague(finale, [new("yes-no", "  Does it end on a cliffhanger? "), new("pick-one", "Who gets the last line?", [" Ada", "Bob", "ada", ""]), new("number", "How many twists?", ["ignored"])]));

        Assert.Equal((groupId, "Housemates", showId, "Severed", 1, 3), (league.GroupId, league.GroupName, league.ShowId, league.ShowTitle, league.Season, league.Episode));
        Assert.Equal((app.Time.GetUtcNow() + TimeSpan.FromDays(3)).UtcDateTime, league.LocksAtUtc);
        Assert.False(league.Locked);
        Assert.Equal(["Does it end on a cliffhanger?", "Who gets the last line?", "How many twists?"], league.Questions.Select(q => q.Text));
        Assert.Equal(["yes-no", "pick-one", "number"], league.Questions.Select(q => q.Kind));
        Assert.Equal([10, 15, 15], league.Questions.Select(q => q.Points));
        Assert.Equal(["Ada", "Bob"], league.Questions[1].Options);
        Assert.Empty(league.Questions[2].Options);

        // Whoever opens it plays it.
        Assert.True(league.Playing);
        Assert.Equal(ada, Assert.Single(league.Players!).UserId);

        Assert.Equivalent(league, await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}"));
        var listed = Assert.Single(await SocialApp.GetAsync<List<LeagueSummaryDto>>(bobClient, $"/api/v1/groups/{groupId}/leagues"));
        Assert.Equal((league.Id, "Severed", 3, false, "open", false), (listed.Id, listed.ShowTitle, listed.Questions, listed.Locked, listed.State, listed.Playing));
        Assert.True(Assert.Single(await SocialApp.GetAsync<List<LeagueSummaryDto>>(adaClient, $"/api/v1/groups/{groupId}/leagues")).Playing);
    }

    [Fact]
    public async Task Only_players_are_shown_the_questions()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var (_, finale) = await ShowAsync("Severed", TimeSpan.FromDays(3));
        var league = await SendAsync<LeagueDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale, Two));

        var outside = await SocialApp.GetAsync<LeagueDto>(bobClient, $"/api/v1/leagues/{league.Id}");

        Assert.False(outside.Playing);
        Assert.Empty(outside.Questions);
        Assert.Equal((2, "Severed", 1), (outside.QuestionCount, outside.ShowTitle, outside.Players!.Count));
        // Nor can they change or answer what they aren't shown.
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(bobClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/questions", new NewQuestions(Two)));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(bobClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/predictions",
            new NewPredictions([new(league.Questions[0].Id, "yes")])));

        app.Time.Advance(TimeSpan.FromSeconds(1));
        var joined = await SendAsync<LeagueDto>(bobClient, HttpMethod.Post, $"/api/v1/leagues/{league.Id}/players");
        // Twice is once.
        await SendAsync<LeagueDto>(bobClient, HttpMethod.Post, $"/api/v1/leagues/{league.Id}/players");

        Assert.True(joined.Playing);
        Assert.Equal(2, joined.Questions.Count);
        Assert.Equal(["Ada", "Bob"], (await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}")).Players!.Select(p => p.Name));
        Assert.Equal(bob, joined.Players![1].UserId);
    }

    [Fact]
    public async Task A_group_has_one_league_an_episode()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var otherGroup = await GroupOfAsync(bobClient);
        var (_, finale) = await ShowAsync("Severed", TimeSpan.FromDays(3), followedBy: ada);
        await SendAsync<LeagueDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale));

        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(bobClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale)));
        // Another group has its own.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(bobClient, HttpMethod.Post, $"/api/v1/groups/{otherGroup}/leagues", new NewLeague(finale)));
    }

    [Fact]
    public async Task A_league_isnt_opened_on_an_episode_that_is_unknown_has_aired_or_has_no_air_time()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var groupId = await GroupOfAsync(adaClient);
        var (showId, aired) = await ShowAsync("Aired", TimeSpan.FromDays(-1));
        var undated = new EpisodeCopy { EpisodeId = Guid.NewGuid(), ShowId = showId, SeasonNumber = 2, EpisodeNumber = 1 };
        await app.HasAsync(undated);

        foreach (var episodeId in new[] { Guid.NewGuid(), aired, undated.EpisodeId })
        {
            using var response = await RespondAsync(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(episodeId));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        Assert.Empty(await SocialApp.GetAsync<List<LeagueSummaryDto>>(adaClient, $"/api/v1/groups/{groupId}/leagues"));
    }

    [Fact]
    public async Task A_question_that_wont_do_is_refused_and_nothing_is_kept()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var groupId = await GroupOfAsync(adaClient);
        var (_, finale) = await ShowAsync("Severed", TimeSpan.FromDays(3));
        NewQuestion[][] bad =
        [
            [new("essay", "Why?")],
            [new("yes-no", " ")],
            [new("yes-no", "Fine?"), new("pick-one", "Who?", ["Only one"])],
            [.. Enumerable.Range(0, 11).Select(i => new NewQuestion("yes-no", $"Question {i}?"))],
        ];

        foreach (var questions in bad)
        {
            Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale, questions)));
        }
        Assert.Empty(await SocialApp.GetAsync<List<LeagueSummaryDto>>(adaClient, $"/api/v1/groups/{groupId}/leagues"));

        var league = await SendAsync<LeagueDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale, Two));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(adaClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/questions", new NewQuestions(bad[2])));
        Assert.Equal(2, (await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}")).Questions.Count);
    }

    [Fact]
    public async Task Any_member_changes_the_questions_until_the_episode_airs()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var (_, finale) = await ShowAsync("Severed", TimeSpan.FromDays(3));
        var league = await SendAsync<LeagueDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale, Two));

        await SendAsync<LeagueDto>(bobClient, HttpMethod.Post, $"/api/v1/leagues/{league.Id}/players");

        var changed = await SendAsync<LeagueDto>(bobClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/questions",
            new NewQuestions([new("number", "How many twists?"), Two[0]]));

        Assert.Equal(["How many twists?", "Does it end on a cliffhanger?"], changed.Questions.Select(q => q.Text));
        Assert.Equal(changed.Questions.Select(q => q.Id), (await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}")).Questions.Select(q => q.Id));
        // The one that stayed as it was is the same question.
        Assert.Equal(league.Questions[0].Id, changed.Questions[1].Id);

        // It airs (the clock of these tests only goes forward, so the air time comes to it): locked, for reading too.
        await AirsAsync(finale);
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(adaClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/questions", new NewQuestions(Two)));
        var locked = await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}");
        Assert.True(locked.Locked);
        Assert.Equal(2, locked.Questions.Count);
        Assert.True(Assert.Single(await SocialApp.GetAsync<List<LeagueSummaryDto>>(adaClient, $"/api/v1/groups/{groupId}/leagues")).Locked);
    }

    [Fact]
    public async Task An_air_date_that_moves_moves_the_lock_with_it()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var groupId = await GroupOfAsync(adaClient);
        var (_, finale) = await ShowAsync("Severed", TimeSpan.FromDays(3));
        var league = await SendAsync<LeagueDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale, Two));
        var moved = app.Time.GetUtcNow() + TimeSpan.FromDays(10);

        await using (var db = app.Context())
        {
            await db.Episodes.Where(e => e.EpisodeId == finale).ExecuteUpdateAsync(e => e.SetProperty(x => x.AirsAtUtc, moved), Ct);
        }

        Assert.Equal(moved.UtcDateTime, (await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}")).LocksAtUtc);
    }

    [Fact]
    public async Task A_deleted_members_league_stays_for_the_group_without_their_id()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var groupId = await GroupOfAsync(adaClient, bobClient);
        var (_, finale) = await ShowAsync("Severed", TimeSpan.FromDays(3));
        var league = await SendAsync<LeagueDto>(bobClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale, Two));

        await SendAsync<LeagueDto>(adaClient, HttpMethod.Post, $"/api/v1/leagues/{league.Id}/players");
        await PredictAsync(bobClient, league.Id, (league.Questions[0].Id, "yes"));

        var export = await SocialApp.GetAsync<System.Text.Json.JsonElement>(bobClient, "/api/v1/me/export");
        Assert.Equal(finale, Assert.Single(export.GetProperty("leaguesOpened").EnumerateArray()).GetProperty("episodeId").GetGuid());
        Assert.Equal(league.Id, Assert.Single(export.GetProperty("leaguesPlayed").EnumerateArray()).GetProperty("leagueId").GetGuid());
        Assert.Equal("yes", Assert.Single(export.GetProperty("predictions").EnumerateArray()).GetProperty("value").GetString());
        Assert.Empty(export.GetProperty("answerVotes").EnumerateArray());

        await using (var db = app.Context())
        {
            await new ProfileEventHandlers(db, app.Time).HandleAsync(new UserDeletedIntegrationEvent(bob), Ct);
        }

        Assert.Equal(2, (await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}")).Questions.Count);
        await using var check = app.Context();
        Assert.Null((await check.PredictionLeagues.SingleAsync(l => l.Id == league.Id, Ct)).OpenedByUserId);
        Assert.False(await check.PredictionPlayers.AnyAsync(p => p.UserId == bob, Ct));
        Assert.False(await check.Predictions.AnyAsync(p => p.UserId == bob, Ct));
    }

    [Fact]
    public async Task The_last_to_leave_takes_the_groups_leagues()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var groupId = await GroupOfAsync(adaClient);
        var (_, finale) = await ShowAsync("Severed", TimeSpan.FromDays(3));
        var league = await SendAsync<LeagueDto>(adaClient, HttpMethod.Post, $"/api/v1/groups/{groupId}/leagues", new NewLeague(finale, Two));

        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(adaClient, HttpMethod.Delete, $"/api/v1/groups/{groupId}/members/me"));

        await using var db = app.Context();
        Assert.False(await db.PredictionLeagues.AnyAsync(l => l.Id == league.Id, Ct));
        Assert.False(await db.PredictionQuestions.AnyAsync(q => q.LeagueId == league.Id, Ct));
    }

    [Fact]
    public async Task Once_someone_has_said_what_happened_a_moved_air_time_doesnt_reopen_the_answers()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var (league, showId, finale, groupId) = await LeagueOfAsync(adaClient, bobClient);
        var cliffhanger = league.Questions[0].Id;
        await AirsAsync(finale);
        await WatchedAsync(showId, finale, ada);
        await SayAsync(adaClient, cliffhanger, "yes");

        // The provider puts the air time a week on, then drops it.
        foreach (var airs in new DateTimeOffset?[] { app.Time.GetUtcNow() + TimeSpan.FromDays(7), null })
        {
            await using (var db = app.Context())
            {
                await db.Episodes.Where(e => e.EpisodeId == finale).ExecuteUpdateAsync(e => e.SetProperty(x => x.AirsAtUtc, airs), Ct);
            }

            Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(bobClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/predictions", new NewPredictions([new(cliffhanger, "yes")])));
            Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(bobClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/questions", new NewQuestions(Two)));
            var still = await SocialApp.GetAsync<LeagueDto>(bobClient, $"/api/v1/leagues/{league.Id}");
            Assert.Equal((true, "settling"), (still.Locked, still.State));
            Assert.True(Assert.Single(await SocialApp.GetAsync<List<LeagueSummaryDto>>(bobClient, $"/api/v1/groups/{groupId}/leagues")).Locked);
        }
    }

    [Fact]
    public async Task An_answer_only_said_by_someone_who_left_waits_for_a_first_say_again()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (cy, cyClient) = await MemberAsync("Cy");
        var (league, showId, finale, groupId) = await LeagueOfAsync(adaClient, bobClient, cyClient);
        var cliffhanger = league.Questions[0].Id;
        await AirsAsync(finale);
        await WatchedAsync(showId, finale, ada, bob, cy);
        await SayAsync(bobClient, cliffhanger, "yes");

        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(bobClient, HttpMethod.Delete, $"/api/v1/groups/{groupId}/members/me"));
        app.Time.Advance(TimeSpan.FromDays(2));
        await app.SettleDueLeaguesAsync();

        var waiting = await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}");
        Assert.Equal((false, null), (waiting.Questions[0].Result!.Settled, waiting.Questions[0].Result!.SettlesAtUtc));
        // The next say starts its own day: it isn't final on the strength of the one that left.
        var said = await SayAsync(cyClient, cliffhanger, "no");
        Assert.Equal((false, (app.Time.GetUtcNow() + TimeSpan.FromHours(24)).UtcDateTime), (said.Questions[0].Result!.Settled, said.Questions[0].Result!.SettlesAtUtc));
    }

    /// <summary>
    /// Comes back once <paramref name="work"/> is seen waiting for a lock; or, when it doesn't wait, once it has
    /// ended or had three seconds to.
    /// </summary>
    private async Task SeenWaitingForALockAsync(Task work)
    {
        await using var watching = app.Context();
        for (var i = 0; i < 300 && !work.IsCompleted
            && await watching.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())").SingleAsync(Ct) == 0; i++)
        {
            await Task.Delay(10, Ct);
        }
    }

    [Fact]
    public async Task Leaving_waits_for_an_answer_being_said_and_then_leaves_its_day_running()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (cy, _) = await MemberAsync("Cy");
        var (league, showId, finale, groupId) = await LeagueOfAsync(adaClient, bobClient, app.ClientFor(cy, "Cy"));
        var cliffhanger = league.Questions[0].Id;
        await AirsAsync(finale);
        await WatchedAsync(showId, finale, ada, bob, cy);
        await SayAsync(bobClient, cliffhanger, "yes");

        // Cy's say, partway: it holds the league and hasn't saved its vote yet.
        await using var saying = app.Context();
        await using var transaction = await saying.Database.BeginTransactionAsync(Ct);
        await GroupsApi.LockAsync(saying, $"league:{league.Id}", Ct);

        var leaving = StatusAsync(bobClient, HttpMethod.Delete, $"/api/v1/groups/{groupId}/members/me");
        await SeenWaitingForALockAsync(leaving);
        Assert.False(leaving.IsCompleted, "Bob left without waiting for the say in flight.");

        saying.AnswerVotes.Add(new AnswerVote { QuestionId = cliffhanger, UserId = cy, LeagueId = league.Id, Value = "no", VotedAtUtc = app.Time.GetUtcNow().UtcDateTime });
        await saying.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
        Assert.Equal(HttpStatusCode.NoContent, await leaving);

        // Cy's answer is still one that has been said: its day runs, though Bob's went with him.
        await using var db = app.Context();
        Assert.Equal([cy], await db.AnswerVotes.Where(v => v.QuestionId == cliffhanger).Select(v => v.UserId).ToListAsync(Ct));
        Assert.NotNull((await db.PredictionQuestions.AsNoTracking().SingleAsync(q => q.Id == cliffhanger, Ct)).ProposedAtUtc);
    }

    [Fact]
    public async Task Leaving_waits_for_the_leavers_own_first_answer_and_takes_it_along()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (cy, _) = await MemberAsync("Cy");
        var (league, showId, finale, groupId) = await LeagueOfAsync(adaClient, bobClient, app.ClientFor(cy, "Cy"));
        var cliffhanger = league.Questions[0].Id;
        await AirsAsync(finale);
        await WatchedAsync(showId, finale, ada, bob, cy);

        // Bob's own say, from another tab, partway: it holds the league and hasn't saved his vote yet. He has said
        // nothing in this league before, so nothing of his names it but his place in it.
        await using var saying = app.Context();
        await using var transaction = await saying.Database.BeginTransactionAsync(Ct);
        await GroupsApi.LockAsync(saying, $"league:{league.Id}", Ct);

        var leaving = StatusAsync(bobClient, HttpMethod.Delete, $"/api/v1/groups/{groupId}/members/me");
        await SeenWaitingForALockAsync(leaving);
        Assert.False(leaving.IsCompleted, "Bob left without waiting for his own say in flight.");

        saying.AnswerVotes.Add(new AnswerVote { QuestionId = cliffhanger, UserId = bob, LeagueId = league.Id, Value = "yes", VotedAtUtc = app.Time.GetUtcNow().UtcDateTime });
        await saying.SaveChangesAsync(Ct);
        await saying.PredictionQuestions.Where(q => q.Id == cliffhanger).ExecuteUpdateAsync(s => s.SetProperty(q => q.ProposedAtUtc, app.Time.GetUtcNow().UtcDateTime), Ct);
        await transaction.CommitAsync(Ct);
        Assert.Equal(HttpStatusCode.NoContent, await leaving);

        // The vote went with him, and the question isn't left proposed with nobody's answer behind it.
        await using var db = app.Context();
        Assert.Empty(await db.AnswerVotes.Where(v => v.QuestionId == cliffhanger).ToListAsync(Ct));
        Assert.Null((await db.PredictionQuestions.AsNoTracking().SingleAsync(q => q.Id == cliffhanger, Ct)).ProposedAtUtc);
    }

    [Fact]
    public async Task Leaving_doesnt_wait_on_a_league_whose_results_are_in()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (cy, _) = await MemberAsync("Cy");
        var (league, _, _, groupId) = await LeagueOfAsync(adaClient, bobClient, app.ClientFor(cy, "Cy"));
        await using (var told = app.Context())
        {
            await told.PredictionLeagues.Where(l => l.Id == league.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.ResultsToldAtUtc, app.Time.GetUtcNow().UtcDateTime), Ct);
        }

        // Someone holds the league (reading its results, say): with every answer final there is nothing for a leaver
        // to wait for.
        await using var holding = app.Context();
        await using var transaction = await holding.Database.BeginTransactionAsync(Ct);
        await GroupsApi.LockAsync(holding, $"league:{league.Id}", Ct);

        var left = await StatusAsync(bobClient, HttpMethod.Delete, $"/api/v1/groups/{groupId}/members/me").WaitAsync(TimeSpan.FromSeconds(20), Ct);

        Assert.Equal(HttpStatusCode.NoContent, left);
        await using var db = app.Context();
        Assert.Empty(await db.PredictionPlayers.Where(p => p.UserId == bob).ToListAsync(Ct));
    }

    [Fact]
    public async Task Taking_a_player_out_that_is_cut_short_takes_nothing()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (cy, _) = await MemberAsync("Cy");
        var (league, showId, finale, _) = await LeagueOfAsync(adaClient, bobClient, app.ClientFor(cy, "Cy"));
        var cliffhanger = league.Questions[0].Id;
        await PredictAsync(bobClient, league.Id, (cliffhanger, "yes"));
        await AirsAsync(finale);
        await WatchedAsync(showId, finale, ada, bob, cy);
        await SayAsync(bobClient, cliffhanger, "yes");

        await using (var failing = app.Context(new TvTracker.Tests.FailsOn("UPDATE prediction_questions")))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => PredictionsApi.RemovePlayerAsync(failing, bob, null, Ct));
        }

        // His vote was deleted before the failure, and is back: a question is never left said with nobody saying it.
        await using var db = app.Context();
        Assert.True(await db.AnswerVotes.AnyAsync(v => v.QuestionId == cliffhanger && v.UserId == bob, Ct));
        Assert.NotNull((await db.PredictionQuestions.AsNoTracking().SingleAsync(q => q.Id == cliffhanger, Ct)).ProposedAtUtc);
        Assert.True(await db.Predictions.AnyAsync(p => p.UserId == bob && p.LeagueId == league.Id, Ct));
        Assert.True(await db.PredictionPlayers.AnyAsync(p => p.UserId == bob && p.LeagueId == league.Id, Ct));
    }

    [Fact]
    public async Task A_player_social_has_no_profile_of_still_plays_under_a_name_that_says_no_more()
    {
        var (ada, adaClient) = await MemberAsync("Ada");
        var (_, bobClient) = await MemberAsync("Bob");
        var (league, _, _, _) = await LeagueOfAsync(adaClient, bobClient);
        await PredictAsync(adaClient, league.Id, (league.Questions[0].Id, "yes"));
        await using (var db = app.Context())
        {
            await db.Profiles.Where(p => p.UserId == ada).ExecuteDeleteAsync(Ct);
        }

        var mine = await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}");

        Assert.True(mine.Playing);
        Assert.Equal(3, mine.Questions.Count);
        Assert.Equal("yes", mine.Questions[0].Mine);
        Assert.Equal([("Someone", 1), ("Bob", 0)], (await SocialApp.GetAsync<LeagueDto>(bobClient, $"/api/v1/leagues/{league.Id}")).Players!.Select(p => (p.Name, p.Answered)));
    }

    [Fact]
    public async Task A_question_answered_twice_in_one_request_is_refused()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (league, _, _, _) = await LeagueOfAsync(adaClient);
        var cliffhanger = league.Questions[0].Id;
        await PredictAsync(adaClient, league.Id, (cliffhanger, "no"));

        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(adaClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/predictions",
            new NewPredictions([new(cliffhanger, ""), new(cliffhanger, "yes")])));

        Assert.Equal("no", (await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}")).Questions[0].Mine);
    }

    [Fact]
    public async Task A_members_deletion_delivered_twice_is_applied_once()
    {
        var (_, adaClient) = await MemberAsync("Ada");
        var (bob, bobClient) = await MemberAsync("Bob");
        var (league, _, _, _) = await LeagueOfAsync(adaClient, bobClient);
        var deleted = new UserDeletedIntegrationEvent(bob);

        for (var delivery = 0; delivery < 2; delivery++)
        {
            await using var db = app.Context();
            await new ProfileEventHandlers(db, app.Time).HandleAsync(deleted, Ct);
        }

        Assert.Equal("Ada", Assert.Single((await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}")).Players!).Name);
    }
}
