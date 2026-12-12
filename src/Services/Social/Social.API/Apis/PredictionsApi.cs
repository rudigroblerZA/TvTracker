using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Social.API.Predictions;
using Social.Data;
using TvTracker;

namespace Social.API.Apis;

/// <param name="Kind">"yes-no", "pick-one" or "number".</param>
/// <param name="Options">What a pick-one question offers; left out or empty for the other kinds.</param>
public record NewQuestion(string? Kind, string? Text, IReadOnlyList<string?>? Options = null);

public record NewLeague(Guid EpisodeId, IReadOnlyList<NewQuestion>? Questions = null);

public record NewQuestions(IReadOnlyList<NewQuestion>? Questions);

public record QuestionDto(Guid Id, string Kind, string Text, IReadOnlyList<string> Options, int Points);

/// <param name="LocksAtUtc">When the episode first airs; null while the provider has no time for it.</param>
/// <param name="Locked">Whether that time has come: nothing about the league can be changed any more.</param>
public record LeagueSummaryDto(Guid Id, Guid ShowId, string? ShowTitle, string? PosterUrl, int Season, int Episode, DateTime? LocksAtUtc, bool Locked, int Questions);

public record LeagueDto(Guid Id, Guid GroupId, string GroupName, Guid ShowId, string? ShowTitle, string? PosterUrl, int Season, int Episode,
    DateTime? LocksAtUtc, bool Locked, IReadOnlyList<QuestionDto> Questions);

/// <summary>
/// An episode a league could be opened on.
/// </summary>
public record LeagueEpisodeDto(Guid EpisodeId, Guid ShowId, string? ShowTitle, string? PosterUrl, int Season, int Episode, DateTime AirsAtUtc);

public record QuestionTemplateDto(string Kind, string Text);

/// <param name="Episodes">Season finales in the next month of shows the group's members follow, soonest first.</param>
public record LeagueOffersDto(IReadOnlyList<LeagueEpisodeDto> Episodes, IReadOnlyList<QuestionTemplateDto> Templates, int MaxQuestions);

/// <summary>
/// Plot twist: a group's prediction league on one episode, usually a finale.
/// <list type="bullet">
/// <item><b>A league</b> belongs to a group, which has one an episode. Any member opens it and writes its questions,
/// from templates or their own words; any member can change the questions until it locks.</item>
/// <item><b>It locks</b> when the episode first airs, one moment for everyone. That time is the episode's own, read
/// when asked, so an air date the provider moves moves the lock with it.</item>
/// <item><b>What is offered</b> to open one on: season finales in the next month of shows the members follow. Only
/// the follows of members who share their activity count, and the caller's own.</item>
/// <item><b>Episode titles</b> are never part of an answer here: a finale's title can give its story away.</item>
/// </list>
/// Picks, the lock's reveal, settling and scores are still to come. The rules themselves are
/// <see cref="PredictionRules"/>.
/// </summary>
public static class PredictionsApi
{
    public static void MapPredictionsApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization()
            .RequireFeature(FeatureFlags.Social).RequireFeature(FeatureFlags.WatchGroups).RequireFeature(FeatureFlags.PlotTwist);
        api.MapGet("/groups/{groupId:guid}/leagues", GetLeaguesAsync);
        api.MapGet("/groups/{groupId:guid}/league-offers", GetOffersAsync);
        api.MapPost("/groups/{groupId:guid}/leagues", OpenLeagueAsync);
        api.MapGet("/leagues/{leagueId:guid}", GetLeagueAsync);
        api.MapPut("/leagues/{leagueId:guid}/questions", SetQuestionsAsync);
    }

    private static Dictionary<string, string[]> Error(string field, string message) => new() { [field] = [message] };

    private static async Task<Results<Ok<List<LeagueSummaryDto>>, NotFound>> GetLeaguesAsync(
        Guid groupId, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        if (!await GroupsApi.IsMemberAsync(db, groupId, SocialApi.UserId(user), ct))
        {
            return TypedResults.NotFound();
        }
        var now = time.GetUtcNow();
        var leagues = await (
            from league in db.PredictionLeagues.AsNoTracking().Where(l => l.GroupId == groupId)
            join episode in db.Episodes.AsNoTracking() on league.EpisodeId equals episode.EpisodeId
            join show in db.Shows.AsNoTracking() on league.ShowId equals show.ShowId into shows
            from show in shows.DefaultIfEmpty()
            orderby league.CreatedAtUtc descending
            select new
            {
                league.Id,
                league.ShowId,
                Title = (string?)show.Title,
                show.PosterUrl,
                episode.SeasonNumber,
                episode.EpisodeNumber,
                episode.AirsAtUtc,
                Questions = db.PredictionQuestions.Count(q => q.LeagueId == league.Id)
            }).ToListAsync(ct);
        return TypedResults.Ok(leagues.Select(l => new LeagueSummaryDto(l.Id, l.ShowId, l.Title, l.PosterUrl, l.SeasonNumber, l.EpisodeNumber,
            l.AirsAtUtc?.UtcDateTime, PredictionRules.IsLocked(l.AirsAtUtc, now), l.Questions)).ToList());
    }

    private static async Task<Results<Ok<LeagueOffersDto>, NotFound>> GetOffersAsync(
        Guid groupId, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (!await GroupsApi.IsMemberAsync(db, groupId, me, ct))
        {
            return TypedResults.NotFound();
        }
        var now = time.GetUtcNow();
        var until = now + PredictionRules.OfferedAhead;
        var members = db.GroupMembers.Where(m => m.GroupId == groupId).Select(m => m.UserId);
        // What a member follows is theirs to show: only those who share their activity count, and the caller.
        var sharing = db.Profiles.Where(p => members.Contains(p.UserId) && (p.ShareActivity || p.UserId == me)).Select(p => p.UserId);
        var followed = db.UserShows.Where(s => s.Followed && sharing.Contains(s.UserId)).Select(s => s.ShowId);
        var taken = db.PredictionLeagues.Where(l => l.GroupId == groupId).Select(l => l.EpisodeId);

        var soon = await db.Episodes.AsNoTracking()
            .Where(e => e.SeasonNumber > 0 && e.AirsAtUtc > now && e.AirsAtUtc <= until && followed.Contains(e.ShowId) && !taken.Contains(e.EpisodeId))
            .ToListAsync(ct);
        var showIds = soon.Select(e => e.ShowId).Distinct().ToList();
        // Every episode of those shows' seasons, to tell which of the ones airing soon is its season's last.
        var seasons = await db.Episodes.AsNoTracking().Where(e => showIds.Contains(e.ShowId) && e.SeasonNumber > 0)
            .Select(e => new { e.EpisodeId, e.ShowId, e.SeasonNumber, e.EpisodeNumber }).ToListAsync(ct);
        var finales = PredictionRules.Finales(seasons, e => e.ShowId, e => e.SeasonNumber, e => e.EpisodeNumber).Select(e => e.EpisodeId).ToHashSet();
        var shows = await db.Shows.AsNoTracking().Where(s => showIds.Contains(s.ShowId)).ToDictionaryAsync(s => s.ShowId, ct);

        var episodes = soon.Where(e => finales.Contains(e.EpisodeId)).OrderBy(e => e.AirsAtUtc).ThenBy(e => e.EpisodeId)
            .Select(e => new LeagueEpisodeDto(e.EpisodeId, e.ShowId, shows.GetValueOrDefault(e.ShowId)?.Title, shows.GetValueOrDefault(e.ShowId)?.PosterUrl,
                e.SeasonNumber, e.EpisodeNumber, e.AirsAtUtc!.Value.UtcDateTime))
            .ToList();
        return TypedResults.Ok(new LeagueOffersDto(episodes,
            [.. PredictionRules.Templates.Select(t => new QuestionTemplateDto(PredictionRules.Name(t.Kind), t.Text))], PredictionRules.MaxQuestions));
    }

    /// <summary>
    /// The questions as rows, or what is wrong with the first that has something wrong.
    /// </summary>
    private static (List<PredictionQuestion> Questions, Dictionary<string, string[]>? Problem) Questions(Guid leagueId, IReadOnlyList<NewQuestion>? asked)
    {
        var questions = new List<PredictionQuestion>();
        if (asked is null || asked.Count == 0)
        {
            return (questions, null);
        }
        if (asked.Count > PredictionRules.MaxQuestions)
        {
            return (questions, Error("questions", $"A league has at most {PredictionRules.MaxQuestions} questions."));
        }
        foreach (var (question, position) in asked.Select((q, i) => (q, i)))
        {
            if (PredictionRules.Kind(question.Kind) is not { } kind)
            {
                return (questions, Error($"questions[{position}].kind", "A question is yes-no, pick-one or number."));
            }
            var options = PredictionRules.Options(kind, question.Options);
            if (PredictionRules.Problem(question.Text, kind, options) is { } problem)
            {
                return (questions, Error($"questions[{position}]", problem));
            }
            questions.Add(new PredictionQuestion
            {
                Id = Guid.CreateVersion7(),
                LeagueId = leagueId,
                Position = position,
                Kind = kind,
                Text = question.Text!.Trim(),
                Options = options,
                Points = PredictionRules.Points(kind)
            });
        }
        return (questions, null);
    }

    private static async Task<Results<Ok<LeagueDto>, NotFound, ValidationProblem, Conflict>> OpenLeagueAsync(
        Guid groupId, NewLeague request, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (!await GroupsApi.IsMemberAsync(db, groupId, me, ct))
        {
            return TypedResults.NotFound();
        }
        if (await db.Episodes.AsNoTracking().SingleOrDefaultAsync(e => e.EpisodeId == request.EpisodeId, ct) is not { } episode)
        {
            return TypedResults.ValidationProblem(Error("episodeId", "That episode isn't known here yet."));
        }
        if (!PredictionRules.CanOpen(episode.AirsAtUtc, time.GetUtcNow()))
        {
            return TypedResults.ValidationProblem(Error("episodeId", "A league is opened before its episode airs, and needs an air time to lock at."));
        }
        var league = new PredictionLeague
        {
            Id = Guid.CreateVersion7(),
            GroupId = groupId,
            ShowId = episode.ShowId,
            EpisodeId = episode.EpisodeId,
            OpenedByUserId = me,
            CreatedAtUtc = time.GetUtcNow().UtcDateTime
        };
        var (questions, problem) = Questions(league.Id, request.Questions);
        if (problem is not null)
        {
            return TypedResults.ValidationProblem(problem);
        }
        db.PredictionLeagues.Add(league);
        db.PredictionQuestions.AddRange(questions);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (SocialApi.IsUniqueViolation(ex))
        {
            // The group has a league on this episode already (the index allows one).
            return TypedResults.Conflict();
        }
        return TypedResults.Ok((await LeagueAsync(db, league.Id, time, ct))!);
    }

    /// <summary>
    /// The league, if the caller is in its group.
    /// </summary>
    private static async Task<PredictionLeague?> LeagueOfMineAsync(SocialContext db, Guid leagueId, string me, CancellationToken ct) =>
        await db.PredictionLeagues.AsNoTracking().SingleOrDefaultAsync(l => l.Id == leagueId, ct) is { } league && await GroupsApi.IsMemberAsync(db, league.GroupId, me, ct)
            ? league
            : null;

    private static async Task<Results<Ok<LeagueDto>, NotFound>> GetLeagueAsync(Guid leagueId, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct) =>
        await LeagueOfMineAsync(db, leagueId, SocialApi.UserId(user), ct) is not null && await LeagueAsync(db, leagueId, time, ct) is { } league
            ? TypedResults.Ok(league)
            : TypedResults.NotFound();

    /// <summary>
    /// Replaces the league's questions with these, in this order. Refused once the league has locked.
    /// </summary>
    private static async Task<Results<Ok<LeagueDto>, NotFound, ValidationProblem, Conflict>> SetQuestionsAsync(
        Guid leagueId, NewQuestions request, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        if (await LeagueOfMineAsync(db, leagueId, SocialApi.UserId(user), ct) is not { } league)
        {
            return TypedResults.NotFound();
        }
        var airs = await db.Episodes.AsNoTracking().Where(e => e.EpisodeId == league.EpisodeId).Select(e => e.AirsAtUtc).SingleOrDefaultAsync(ct);
        if (PredictionRules.IsLocked(airs, time.GetUtcNow()))
        {
            return TypedResults.Conflict();
        }
        var (questions, problem) = Questions(leagueId, request.Questions);
        if (problem is not null)
        {
            return TypedResults.ValidationProblem(problem);
        }
        // In one transaction that first takes the league's row, so two members saving at once leave one's questions,
        // not a mix of the two.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.PredictionLeagues.Where(l => l.Id == leagueId).ExecuteUpdateAsync(l => l.SetProperty(x => x.CreatedAtUtc, x => x.CreatedAtUtc), ct);
            await db.PredictionQuestions.Where(q => q.LeagueId == leagueId).ExecuteDeleteAsync(ct);
            db.PredictionQuestions.AddRange(questions);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });
        return TypedResults.Ok((await LeagueAsync(db, leagueId, time, ct))!);
    }

    private static async Task<LeagueDto?> LeagueAsync(SocialContext db, Guid leagueId, TimeProvider time, CancellationToken ct)
    {
        if (await db.PredictionLeagues.AsNoTracking().SingleOrDefaultAsync(l => l.Id == leagueId, ct) is not { } league
            || await db.Episodes.AsNoTracking().SingleOrDefaultAsync(e => e.EpisodeId == league.EpisodeId, ct) is not { } episode)
        {
            return null;
        }
        var group = await db.Groups.AsNoTracking().Where(g => g.Id == league.GroupId).Select(g => g.Name).SingleOrDefaultAsync(ct) ?? "";
        var show = await db.Shows.AsNoTracking().SingleOrDefaultAsync(s => s.ShowId == league.ShowId, ct);
        var questions = await db.PredictionQuestions.AsNoTracking().Where(q => q.LeagueId == leagueId).OrderBy(q => q.Position).ToListAsync(ct);
        return new LeagueDto(league.Id, league.GroupId, group, league.ShowId, show?.Title, show?.PosterUrl, episode.SeasonNumber, episode.EpisodeNumber,
            episode.AirsAtUtc?.UtcDateTime, PredictionRules.IsLocked(episode.AirsAtUtc, time.GetUtcNow()),
            [.. questions.Select(q => new QuestionDto(q.Id, PredictionRules.Name(q.Kind), q.Text, q.Options, q.Points))]);
    }
}
