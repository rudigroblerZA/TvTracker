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

    [Theory]
    [InlineData("GET", "/api/v1/groups/00000000-0000-0000-0000-000000000001/leagues")]
    [InlineData("GET", "/api/v1/groups/00000000-0000-0000-0000-000000000001/league-offers")]
    [InlineData("POST", "/api/v1/groups/00000000-0000-0000-0000-000000000001/leagues")]
    [InlineData("GET", "/api/v1/leagues/00000000-0000-0000-0000-000000000001")]
    [InlineData("PUT", "/api/v1/leagues/00000000-0000-0000-0000-000000000001/questions")]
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

        Assert.Equivalent(league, await SocialApp.GetAsync<LeagueDto>(bobClient, $"/api/v1/leagues/{league.Id}"));
        var listed = Assert.Single(await SocialApp.GetAsync<List<LeagueSummaryDto>>(bobClient, $"/api/v1/groups/{groupId}/leagues"));
        Assert.Equal((league.Id, "Severed", 3, false), (listed.Id, listed.ShowTitle, listed.Questions, listed.Locked));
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

        var changed = await SendAsync<LeagueDto>(bobClient, HttpMethod.Put, $"/api/v1/leagues/{league.Id}/questions",
            new NewQuestions([new("number", "How many twists?"), Two[0]]));

        Assert.Equal(["How many twists?", "Does it end on a cliffhanger?"], changed.Questions.Select(q => q.Text));
        Assert.Equivalent(changed, await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}"));

        // It airs (the clock of these tests only goes forward, so the air time comes to it): locked, for reading too.
        await using (var db = app.Context())
        {
            await db.Episodes.Where(e => e.EpisodeId == finale).ExecuteUpdateAsync(e => e.SetProperty(x => x.AirsAtUtc, app.Time.GetUtcNow()), Ct);
        }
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

        var export = await SocialApp.GetAsync<System.Text.Json.JsonElement>(bobClient, "/api/v1/me/export");
        Assert.Equal(finale, Assert.Single(export.GetProperty("leaguesOpened").EnumerateArray()).GetProperty("episodeId").GetGuid());

        await using (var db = app.Context())
        {
            await new ProfileEventHandlers(db, app.Time).HandleAsync(new UserDeletedIntegrationEvent(bob), Ct);
        }

        Assert.Equal(2, (await SocialApp.GetAsync<LeagueDto>(adaClient, $"/api/v1/leagues/{league.Id}")).Questions.Count);
        await using var check = app.Context();
        Assert.Null((await check.PredictionLeagues.SingleAsync(l => l.Id == league.Id, Ct)).OpenedByUserId);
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
}
