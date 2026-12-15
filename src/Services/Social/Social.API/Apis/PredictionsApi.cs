using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Social.API.Predictions;
using Social.Data;
using TvTracker;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;

namespace Social.API.Apis;

/// <param name="Kind">"yes-no", "pick-one" or "number".</param>
/// <param name="Options">What a pick-one question offers; left out or empty for the other kinds.</param>
public record NewQuestion(string? Kind, string? Text, IReadOnlyList<string?>? Options = null);

public record NewLeague(Guid EpisodeId, IReadOnlyList<NewQuestion>? Questions = null);

public record NewQuestions(IReadOnlyList<NewQuestion>? Questions);

/// <summary>
/// A player's answers: a blank one takes theirs back.
/// </summary>
public record NewPrediction(Guid QuestionId, string? Value);

public record NewPredictions(IReadOnlyList<NewPrediction>? Answers);

/// <param name="Value">What the caller, having watched, says the answer was.</param>
public record NewAnswerVote(string? Value);

/// <summary>
/// What a player answered, shown once the league has locked.
/// </summary>
public record PickDto(string UserId, string Name, string Value);

public record AnswerTallyDto(string Value, int Votes);

/// <summary>
/// How a question's answer stands, for a player who has watched the episode (or asked to see anyway).
/// </summary>
/// <param name="Answer">The final answer; null while unsettled, and when it was settled without one.</param>
/// <param name="SettlesAtUtc">When what has been said becomes final if nothing changes; null before anyone has said, and once settled.</param>
/// <param name="MyVote">What the caller said the answer was.</param>
public record QuestionResultDto(bool Settled, string? Answer, DateTime? SettlesAtUtc, string? MyVote, IReadOnlyList<AnswerTallyDto> Votes);

/// <param name="Mine">The caller's own answer.</param>
/// <param name="Picks">Every player's answer; empty until the league locks.</param>
/// <param name="Result">Null unless the caller may see how the episode went.</param>
public record QuestionDto(Guid Id, string Kind, string Text, IReadOnlyList<string> Options, int Points,
    string? Mine = null, IReadOnlyList<PickDto>? Picks = null, QuestionResultDto? Result = null);

/// <param name="Answered">How many of the questions they have answered.</param>
/// <param name="Points">Their score over the settled questions; null unless the caller may see how the episode went.</param>
public record PlayerDto(string UserId, string Name, int Answered, int? Points);

/// <param name="LocksAtUtc">When the episode first airs; null while the provider has no time for it.</param>
/// <param name="Locked">Whether that time has come: nothing about the league can be changed any more.</param>
public record LeagueSummaryDto(Guid Id, Guid ShowId, string? ShowTitle, string? PosterUrl, int Season, int Episode, DateTime? LocksAtUtc, bool Locked, int Questions,
    string State = PredictionRules.Open, bool Playing = false);

/// <param name="State">"open", "locked", "settling" or "scored".</param>
/// <param name="Playing">Whether the caller plays: only players get the questions.</param>
/// <param name="Watched">Whether the caller's own history has the episode, which is what lets them settle answers.</param>
/// <param name="ResultsShown">Whether this answer holds how the episode went: answers said, final answers and scores.</param>
/// <param name="QuestionCount">How many questions there are, for someone who isn't shown them.</param>
public record LeagueDto(Guid Id, Guid GroupId, string GroupName, Guid ShowId, string? ShowTitle, string? PosterUrl, int Season, int Episode,
    DateTime? LocksAtUtc, bool Locked, IReadOnlyList<QuestionDto> Questions, string State = PredictionRules.Open, bool Playing = false, bool Watched = false,
    bool ResultsShown = false, int QuestionCount = 0, IReadOnlyList<PlayerDto>? Players = null);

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
/// from templates or their own words.</item>
/// <item><b>Players:</b> a member plays by joining; nobody has to. Only players get the questions, since a question
/// can itself give away what happened earlier in the show. Whoever opens a league plays it.</item>
/// <item><b>Open:</b> players answer and change their answers, and see nobody else's. Any player can add, remove or
/// reorder questions, but not change or remove one somebody has answered.</item>
/// <item><b>It locks</b> when the episode first airs, one moment for everyone, and everyone's answers are shown side
/// by side. That time is the episode's own, read when asked, so an air date the provider moves moves the lock;
/// except that once someone has said what happened, the league stays locked whatever the air time becomes.</item>
/// <item><b>Settling:</b> a player whose own history has the episode says what each answer was; the others who have
/// watched say the same or something else. <see cref="PredictionRules.Settle"/> decides when that is final, at once
/// or a day later (<see cref="Predictions.LeagueSettler"/>).</item>
/// <item><b>Results are each player's to unlock:</b> what was said, the answers and the scores are in an answer only
/// for a player who has watched the episode, or who asks for them anyway (<c>?spoilers=true</c>).</item>
/// <item><b>What is offered</b> to open one on: season finales in the next month of shows the members follow. Only
/// the follows of members who share their activity count, and the caller's own.</item>
/// <item><b>Episode titles</b> are never part of an answer here: a finale's title can give its story away.</item>
/// <item><b>News</b> (<see cref="PlotTwistNewsIntegrationEvent"/>, for Notifications): the other members when a
/// league opens; a day before the lock, the members who haven't answered everything; the players when every answer
/// is final. Each once, and none says anything of the story.</item>
/// </list>
/// The rules themselves are <see cref="PredictionRules"/>.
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
        api.MapPost("/leagues/{leagueId:guid}/players", JoinAsync);
        api.MapPut("/leagues/{leagueId:guid}/predictions", PredictAsync);
        api.MapPut("/questions/{questionId:guid}/answer-vote", VoteOnAnswerAsync);
    }

    private static Dictionary<string, string[]> Error(string field, string message) => new() { [field] = [message] };

    private static async Task<Results<Ok<List<LeagueSummaryDto>>, NotFound>> GetLeaguesAsync(
        Guid groupId, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (!await GroupsApi.IsMemberAsync(db, groupId, me, ct))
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
                Questions = db.PredictionQuestions.Count(q => q.LeagueId == league.Id),
                Proposed = db.PredictionQuestions.Count(q => q.LeagueId == league.Id && q.ProposedAtUtc != null),
                Settled = db.PredictionQuestions.Count(q => q.LeagueId == league.Id && q.SettledAtUtc != null),
                Playing = db.PredictionPlayers.Any(p => p.LeagueId == league.Id && p.UserId == me)
            }).ToListAsync(ct);
        return TypedResults.Ok(leagues.Select(l =>
        {
            var locked = PredictionRules.IsLocked(l.AirsAtUtc, now, answerSaid: l.Proposed > 0 || l.Settled > 0);
            return new LeagueSummaryDto(l.Id, l.ShowId, l.Title, l.PosterUrl, l.SeasonNumber, l.EpisodeNumber, l.AirsAtUtc?.UtcDateTime, locked, l.Questions,
                PredictionRules.State(locked, l.Questions, l.Proposed, l.Settled), l.Playing);
        }).ToList());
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
        Guid groupId, NewLeague request, ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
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
        db.PredictionPlayers.Add(new PredictionPlayer { LeagueId = league.Id, UserId = me, JoinedAtUtc = league.CreatedAtUtc });
        // The others are told there is a league to play, in the same save as the league.
        var others = await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == groupId && m.UserId != me).Select(m => m.UserId).ToListAsync(ct);
        await TellAsync(db, outbox, league, PlotTwistNewsIntegrationEvent.Opened, others, await GroupsApi.NameAsync(db, me, ct), ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (SocialApi.IsUniqueViolation(ex))
        {
            // The group has a league on this episode already (the index allows one).
            return TypedResults.Conflict();
        }
        await outbox.PublishAddedAsync(ct);
        return TypedResults.Ok((await LeagueAsync(db, league.Id, me, anyway: false, time, ct))!);
    }

    /// <summary>
    /// Adds the league's news for each of these members to what the caller saves.
    /// </summary>
    private static async Task TellAsync(SocialContext db, IIntegrationEventOutbox outbox, PredictionLeague league, string kind, List<string> members,
        string? byName, CancellationToken ct)
    {
        if (members.Count == 0)
        {
            return;
        }
        var group = await GroupsApi.GroupNameAsync(db, league.GroupId, ct);
        var show = await db.Shows.AsNoTracking().Where(s => s.ShowId == league.ShowId).Select(s => s.Title).SingleOrDefaultAsync(ct) ?? "a show";
        foreach (var member in members)
        {
            outbox.Add(new PlotTwistNewsIntegrationEvent(member, league.Id, group, show, kind, byName));
        }
    }

    /// <summary>
    /// The league, if the caller is in its group.
    /// </summary>
    private static async Task<PredictionLeague?> LeagueOfMineAsync(SocialContext db, Guid leagueId, string me, CancellationToken ct) =>
        await db.PredictionLeagues.AsNoTracking().SingleOrDefaultAsync(l => l.Id == leagueId, ct) is { } league && await GroupsApi.IsMemberAsync(db, league.GroupId, me, ct)
            ? league
            : null;

    private static async Task<Results<Ok<LeagueDto>, NotFound>> GetLeagueAsync(
        Guid leagueId, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct, bool spoilers = false) =>
        await LeagueOfMineAsync(db, leagueId, SocialApi.UserId(user), ct) is not null && await LeagueAsync(db, leagueId, SocialApi.UserId(user), spoilers, time, ct) is { } league
            ? TypedResults.Ok(league)
            : TypedResults.NotFound();

    private static Task<bool> IsPlayingAsync(SocialContext db, Guid leagueId, string me, CancellationToken ct) =>
        db.PredictionPlayers.AnyAsync(p => p.LeagueId == leagueId && p.UserId == me, ct);

    private static Task<DateTimeOffset?> AirsAsync(SocialContext db, Guid episodeId, CancellationToken ct) =>
        db.Episodes.AsNoTracking().Where(e => e.EpisodeId == episodeId).Select(e => e.AirsAtUtc).SingleOrDefaultAsync(ct);

    /// <summary>
    /// Whether the league is closed to answers and question changes (<see cref="PredictionRules.IsLocked"/>), from
    /// what the database holds now.
    /// </summary>
    private static async Task<bool> IsLockedAsync(SocialContext db, PredictionLeague league, DateTimeOffset now, CancellationToken ct) =>
        PredictionRules.IsLocked(await AirsAsync(db, league.EpisodeId, ct), now,
            answerSaid: await db.PredictionQuestions.AnyAsync(q => q.LeagueId == league.Id && (q.ProposedAtUtc != null || q.SettledAtUtc != null), ct));

    /// <summary>
    /// Takes a member out of leagues: what they said happened, their predictions and their place as a player. The
    /// same done twice changes nothing more.
    /// <para>
    /// A question only they had said an answer to goes back to waiting for a first say, so the next one starts its
    /// own day's wait and isn't final at once on the strength of one that is gone.
    /// </para>
    /// </summary>
    /// <remarks>
    /// All of it or none: in the caller's transaction when there is one, else in one of its own, so a request cut
    /// short can't leave a question proposed with nobody's answer behind it. Every league they are taken out of is
    /// locked before anything is read (<see cref="LockLeagueAsync"/>), bar those whose results are in, so an answer
    /// being said at the same moment, their own included, is either saved before the votes are looked at, or waits
    /// and finds them gone.
    /// </remarks>
    /// <param name="leagues">The leagues to take them out of; null for every league.</param>
    internal static Task RemovePlayerAsync(SocialContext db, string userId, IQueryable<Guid>? leagues, CancellationToken ct) =>
        GroupsApi.InTransactionAsync(db, async () =>
        {
            await RemoveAsync(db, userId, leagues, ct);
            return true;
        }, ct);

    private static async Task RemoveAsync(SocialContext db, string userId, IQueryable<Guid>? leagues, CancellationToken ct)
    {
        var votes = db.AnswerVotes.Where(v => v.UserId == userId);
        var predictions = db.Predictions.Where(p => p.UserId == userId);
        var places = db.PredictionPlayers.Where(p => p.UserId == userId);
        if (leagues is not null)
        {
            (votes, predictions, places) = (votes.Where(v => leagues.Contains(v.LeagueId)), predictions.Where(p => leagues.Contains(p.LeagueId)),
                places.Where(p => leagues.Contains(p.LeagueId)));
        }
        // Every league they have a part in, not only those they have said an answer in: a first answer of theirs may be
        // on its way.
        var theirs = await (leagues ?? places.Select(p => p.LeagueId).Union(votes.Select(v => v.LeagueId)).Union(predictions.Select(p => p.LeagueId)))
            .ToListAsync(ct);
        // A league whose results are in has every answer final: nothing can be said or predicted in it any more, so
        // there is nothing to wait for, and a member of years doesn't take a lock for each.
        var live = await db.PredictionLeagues.Where(l => theirs.Contains(l.Id) && l.ResultsToldAtUtc == null).Select(l => l.Id).ToListAsync(ct);
        await GroupsApi.LockAllAsync(db, live.Select(LeagueLock), ct);
        await votes.ExecuteDeleteAsync(ct);
        await db.PredictionQuestions
            .Where(q => theirs.Contains(q.LeagueId) && q.SettledAtUtc == null && q.ProposedAtUtc != null && !db.AnswerVotes.Any(v => v.QuestionId == q.Id))
            .ExecuteUpdateAsync(q => q.SetProperty(x => x.ProposedAtUtc, (DateTime?)null), ct);
        await predictions.ExecuteDeleteAsync(ct);
        await places.ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// A league's writes one at a time, until the transaction ends.
    /// </summary>
    private static Task LockLeagueAsync(SocialContext db, Guid leagueId, CancellationToken ct) => GroupsApi.LockAsync(db, LeagueLock(leagueId), ct);

    private static string LeagueLock(Guid leagueId) => $"league:{leagueId}";

    /// <summary>
    /// The caller plays the league from now on, and is shown its questions. Joining twice is joining once.
    /// </summary>
    private static async Task<Results<Ok<LeagueDto>, NotFound>> JoinAsync(Guid leagueId, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (await LeagueOfMineAsync(db, leagueId, me, ct) is null)
        {
            return TypedResults.NotFound();
        }
        if (!await IsPlayingAsync(db, leagueId, me, ct))
        {
            db.PredictionPlayers.Add(new PredictionPlayer { LeagueId = leagueId, UserId = me, JoinedAtUtc = time.GetUtcNow().UtcDateTime });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (SocialApi.IsUniqueViolation(ex))
            {
                // Joined in another request meanwhile.
            }
        }
        return TypedResults.Ok((await LeagueAsync(db, leagueId, me, anyway: false, time, ct))!);
    }

    private static bool Same(PredictionQuestion kept, PredictionQuestion asked) =>
        kept.Kind == asked.Kind && kept.Text == asked.Text && kept.Options.SequenceEqual(asked.Options);

    /// <summary>
    /// Makes the league's questions these, in this order. A question that is asked for as it already is keeps its
    /// answers; one somebody has answered can't be changed or left out. Refused once the league has locked, and from
    /// someone who doesn't play.
    /// </summary>
    private static async Task<Results<Ok<LeagueDto>, NotFound, ValidationProblem, Conflict>> SetQuestionsAsync(
        Guid leagueId, NewQuestions request, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (await LeagueOfMineAsync(db, leagueId, me, ct) is not { } league)
        {
            return TypedResults.NotFound();
        }
        if (!await IsPlayingAsync(db, leagueId, me, ct))
        {
            return TypedResults.ValidationProblem(Error("questions", "Join the league to change its questions."));
        }
        if (await IsLockedAsync(db, league, time.GetUtcNow(), ct))
        {
            return TypedResults.Conflict();
        }
        var (asked, problem) = Questions(leagueId, request.Questions);
        if (problem is not null)
        {
            return TypedResults.ValidationProblem(problem);
        }
        // Under the league's lock, so two players saving at once leave one's questions, not a mix, and an answer
        // given meanwhile is seen.
        var answered = await GroupsApi.InTransactionAsync(db, async () =>
        {
            await LockLeagueAsync(db, leagueId, ct);
            var kept = await db.PredictionQuestions.Where(q => q.LeagueId == leagueId).ToListAsync(ct);
            var add = new List<PredictionQuestion>();
            foreach (var question in asked)
            {
                if (kept.FirstOrDefault(k => Same(k, question)) is { } same)
                {
                    kept.Remove(same);
                    same.Position = question.Position;
                }
                else
                {
                    add.Add(question);
                }
            }
            var gone = kept.Select(q => q.Id).ToList();
            if (await db.Predictions.AnyAsync(p => gone.Contains(p.QuestionId), ct))
            {
                db.ChangeTracker.Clear();
                return true;
            }
            db.PredictionQuestions.RemoveRange(kept);
            db.PredictionQuestions.AddRange(add);
            await db.SaveChangesAsync(ct);
            return false;
        }, ct);
        return answered
            ? TypedResults.ValidationProblem(Error("questions", "A question somebody has answered can't be changed or removed."))
            : TypedResults.Ok((await LeagueAsync(db, leagueId, me, anyway: false, time, ct))!);
    }

    /// <summary>
    /// Keeps the caller's answers to these questions: each is theirs to change until the league locks.
    /// </summary>
    private static async Task<Results<Ok<LeagueDto>, NotFound, ValidationProblem, Conflict>> PredictAsync(
        Guid leagueId, NewPredictions request, ClaimsPrincipal user, SocialContext db, TimeProvider time, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (await LeagueOfMineAsync(db, leagueId, me, ct) is not { } league)
        {
            return TypedResults.NotFound();
        }
        if (!await IsPlayingAsync(db, leagueId, me, ct))
        {
            return TypedResults.ValidationProblem(Error("answers", "Join the league to answer its questions."));
        }
        var now = time.GetUtcNow();
        if (await IsLockedAsync(db, league, now, ct))
        {
            return TypedResults.Conflict();
        }
        // Two answers to one question would be told apart by nothing.
        if ((request.Answers ?? []).GroupBy(a => a.QuestionId).Any(g => g.Count() > 1))
        {
            return TypedResults.ValidationProblem(Error("answers", "Each question takes one answer."));
        }
        var problem = await GroupsApi.InTransactionAsync(db, async () =>
        {
            await LockLeagueAsync(db, leagueId, ct);
            var questions = await db.PredictionQuestions.AsNoTracking().Where(q => q.LeagueId == leagueId).ToDictionaryAsync(q => q.Id, ct);
            var mine = await db.Predictions.Where(p => p.LeagueId == leagueId && p.UserId == me).ToDictionaryAsync(p => p.QuestionId, ct);
            foreach (var (answer, index) in (request.Answers ?? []).Select((a, i) => (a, i)))
            {
                if (!questions.TryGetValue(answer.QuestionId, out var question))
                {
                    return Error($"answers[{index}].questionId", "That question isn't in this league any more.");
                }
                mine.TryGetValue(answer.QuestionId, out var kept);
                if (string.IsNullOrWhiteSpace(answer.Value))
                {
                    if (kept is not null)
                    {
                        db.Predictions.Remove(kept);
                        mine.Remove(answer.QuestionId);
                    }
                    continue;
                }
                if (PredictionRules.Answer(question.Kind, question.Options, answer.Value) is not { } value)
                {
                    return Error($"answers[{index}].value", "That isn't an answer to the question.");
                }
                if (kept is null)
                {
                    mine[answer.QuestionId] = kept = new Prediction { QuestionId = question.Id, UserId = me, LeagueId = leagueId, Value = value };
                    db.Predictions.Add(kept);
                }
                else if (kept.Value == value)
                {
                    continue;
                }
                kept.Value = value;
                kept.MadeAtUtc = now.UtcDateTime;
            }
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
        return problem is not null
            ? TypedResults.ValidationProblem(problem)
            : TypedResults.Ok((await LeagueAsync(db, leagueId, me, anyway: false, time, ct))!);
    }

    /// <summary>
    /// The caller, who has watched the episode, says what a question's answer was: the first to say proposes it, the
    /// rest agree or say otherwise, and anyone can change what they said until it is final.
    /// </summary>
    private static async Task<Results<Ok<LeagueDto>, NotFound, ValidationProblem, Conflict>> VoteOnAnswerAsync(
        Guid questionId, NewAnswerVote request, ClaimsPrincipal user, SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var me = SocialApi.UserId(user);
        if (await db.PredictionQuestions.AsNoTracking().SingleOrDefaultAsync(q => q.Id == questionId, ct) is not { } question
            || await LeagueOfMineAsync(db, question.LeagueId, me, ct) is not { } league
            || !await IsPlayingAsync(db, league.Id, me, ct))
        {
            return TypedResults.NotFound();
        }
        var now = time.GetUtcNow();
        if (!await IsLockedAsync(db, league, now, ct) || question.SettledAtUtc is not null)
        {
            return TypedResults.Conflict();
        }
        if (!await db.Watches.AnyAsync(w => w.UserId == me && w.EpisodeId == league.EpisodeId, ct))
        {
            return TypedResults.ValidationProblem(Error("value", "Only someone who has watched the episode says what happened in it."));
        }
        if (PredictionRules.Answer(question.Kind, question.Options, request.Value) is not { } value)
        {
            return TypedResults.ValidationProblem(Error("value", "That isn't an answer to the question."));
        }
        var settled = await GroupsApi.InTransactionAsync(db, async () =>
        {
            await LockLeagueAsync(db, league.Id, ct);
            var mine = await db.PredictionQuestions.SingleAsync(q => q.Id == questionId, ct);
            if (mine.SettledAtUtc is not null)
            {
                return true;
            }
            mine.ProposedAtUtc ??= now.UtcDateTime;
            if (await db.AnswerVotes.SingleOrDefaultAsync(v => v.QuestionId == questionId && v.UserId == me, ct) is { } vote)
            {
                (vote.Value, vote.VotedAtUtc) = (value, now.UtcDateTime);
            }
            else
            {
                db.AnswerVotes.Add(new AnswerVote { QuestionId = questionId, UserId = me, LeagueId = league.Id, Value = value, VotedAtUtc = now.UtcDateTime });
            }
            await db.SaveChangesAsync(ct);
            await SettleAsync(db, league, [mine], now.UtcDateTime, outbox, ct);
            return false;
        }, ct);
        await outbox.PublishAddedAsync(ct);
        return settled ? TypedResults.Conflict() : TypedResults.Ok((await LeagueAsync(db, league.Id, me, anyway: false, time, ct))!);
    }

    /// <summary>
    /// Makes final the answers of these questions that <see cref="PredictionRules.Settle"/> says are, inside the
    /// caller's transaction and under the league's lock. When that leaves every question of the league final, its
    /// players are told the results are in, once; the caller publishes after its transaction.
    /// </summary>
    private static async Task SettleAsync(SocialContext db, PredictionLeague league, IReadOnlyList<PredictionQuestion> questions, DateTime now,
        IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var players = db.PredictionPlayers.Where(p => p.LeagueId == league.Id).Select(p => p.UserId);
        var watched = await db.Watches.CountAsync(w => w.EpisodeId == league.EpisodeId && players.Contains(w.UserId), ct);
        var ids = questions.Select(q => q.Id).ToList();
        var votes = (await db.AnswerVotes.AsNoTracking().Where(v => ids.Contains(v.QuestionId) && players.Contains(v.UserId)).ToListAsync(ct)).ToLookup(v => v.QuestionId, v => v.Value);
        foreach (var question in questions.Where(q => q.SettledAtUtc is null))
        {
            if (PredictionRules.Settle([.. votes[question.Id]], watched, question.ProposedAtUtc, now) is { } settlement)
            {
                (question.Answer, question.SettledAtUtc) = (settlement.Answer, now);
            }
        }
        await db.SaveChangesAsync(ct);

        if (!await db.PredictionQuestions.AnyAsync(q => q.LeagueId == league.Id && q.SettledAtUtc == null, ct)
            && await db.PredictionLeagues.Where(l => l.Id == league.Id && l.ResultsToldAtUtc == null).ExecuteUpdateAsync(l => l.SetProperty(x => x.ResultsToldAtUtc, now), ct) == 1)
        {
            await TellAsync(db, outbox, league, PlotTwistNewsIntegrationEvent.Results, await players.ToListAsync(ct), byName: null, ct);
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Makes final every answer that has waited its day (<see cref="PredictionRules.SettleWait"/>): the background
    /// look of <see cref="Predictions.LeagueSettler"/>.
    /// </summary>
    internal static async Task SettleDueAsync(SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var due = now - PredictionRules.SettleWait;
        var leagueIds = await db.PredictionQuestions.AsNoTracking().Where(q => q.SettledAtUtc == null && q.ProposedAtUtc != null && q.ProposedAtUtc <= due)
            .Select(q => q.LeagueId).Distinct().ToListAsync(ct);
        foreach (var leagueId in leagueIds)
        {
            await GroupsApi.InTransactionAsync(db, async () =>
            {
                await LockLeagueAsync(db, leagueId, ct);
                if (await db.PredictionLeagues.AsNoTracking().SingleOrDefaultAsync(l => l.Id == leagueId, ct) is { } league)
                {
                    var questions = await db.PredictionQuestions.Where(q => q.LeagueId == leagueId && q.SettledAtUtc == null && q.ProposedAtUtc != null && q.ProposedAtUtc <= due).ToListAsync(ct);
                    await SettleAsync(db, league, questions, now, outbox, ct);
                }
                return true;
            }, ct);
            await outbox.PublishAddedAsync(ct);
        }
    }

    /// <summary>
    /// Reminds the members of each league that locks within a day, once a league: those who haven't answered every
    /// question, players or not. A league with no questions, or opened inside that day, reminds nobody. The other
    /// half of the background look.
    /// </summary>
    internal static async Task RemindDueAsync(SocialContext db, TimeProvider time, IIntegrationEventOutbox outbox, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var until = now + PredictionRules.RemindedAhead;
        var due = await (
            from league in db.PredictionLeagues.AsNoTracking().Where(l => l.LocksSoonToldAtUtc == null)
            join episode in db.Episodes.AsNoTracking() on league.EpisodeId equals episode.EpisodeId
            where episode.AirsAtUtc > now && episode.AirsAtUtc <= until
            select new { League = league, episode.AirsAtUtc }).ToListAsync(ct);
        foreach (var item in due.Where(d => PredictionRules.LocksSoon(d.AirsAtUtc, now)))
        {
            var league = item.League;
            await GroupsApi.InTransactionAsync(db, async () =>
            {
                // Whoever marks it tells: of two instances looking at once, one.
                if (await db.PredictionLeagues.Where(l => l.Id == league.Id && l.LocksSoonToldAtUtc == null)
                        .ExecuteUpdateAsync(l => l.SetProperty(x => x.LocksSoonToldAtUtc, now.UtcDateTime), ct) == 0
                    || !PredictionRules.WorthReminding(league.CreatedAtUtc, item.AirsAtUtc!.Value))
                {
                    return false;
                }
                var questions = await db.PredictionQuestions.CountAsync(q => q.LeagueId == league.Id, ct);
                var behind = questions == 0 ? [] : await db.GroupMembers.AsNoTracking()
                    .Where(m => m.GroupId == league.GroupId && db.Predictions.Count(p => p.LeagueId == league.Id && p.UserId == m.UserId) < questions)
                    .Select(m => m.UserId).ToListAsync(ct);
                await TellAsync(db, outbox, league, PlotTwistNewsIntegrationEvent.LocksSoon, behind, byName: null, ct);
                await db.SaveChangesAsync(ct);
                return true;
            }, ct);
            await outbox.PublishAddedAsync(ct);
        }
    }

    /// <param name="anyway">The caller asked to see how the episode went without having watched it.</param>
    private static async Task<LeagueDto?> LeagueAsync(SocialContext db, Guid leagueId, string me, bool anyway, TimeProvider time, CancellationToken ct)
    {
        if (await db.PredictionLeagues.AsNoTracking().SingleOrDefaultAsync(l => l.Id == leagueId, ct) is not { } league
            || await db.Episodes.AsNoTracking().SingleOrDefaultAsync(e => e.EpisodeId == league.EpisodeId, ct) is not { } episode)
        {
            return null;
        }
        var group = await db.Groups.AsNoTracking().Where(g => g.Id == league.GroupId).Select(g => g.Name).SingleOrDefaultAsync(ct) ?? "";
        var show = await db.Shows.AsNoTracking().SingleOrDefaultAsync(s => s.ShowId == league.ShowId, ct);
        var questions = await db.PredictionQuestions.AsNoTracking().Where(q => q.LeagueId == leagueId).OrderBy(q => q.Position).ToListAsync(ct);
        // A player Social has no profile of yet (Identity's event can lag) still plays, under a name that says no more.
        var players = await (
            from player in db.PredictionPlayers.AsNoTracking().Where(p => p.LeagueId == leagueId)
            join profile in db.Profiles.AsNoTracking() on player.UserId equals profile.UserId into profiles
            from profile in profiles.DefaultIfEmpty()
            orderby player.JoinedAtUtc, player.UserId
            select new { player.UserId, DisplayName = (string?)profile.DisplayName ?? "Someone" }).ToListAsync(ct);
        var playerIds = players.Select(p => p.UserId).ToList();
        var predictions = (await db.Predictions.AsNoTracking().Where(p => p.LeagueId == leagueId && playerIds.Contains(p.UserId)).ToListAsync(ct))
            .ToDictionary(p => (p.QuestionId, p.UserId), p => p.Value);

        var locked = PredictionRules.IsLocked(episode.AirsAtUtc, time.GetUtcNow(), answerSaid: questions.Any(q => q.ProposedAtUtc is not null || q.SettledAtUtc is not null));
        var playing = playerIds.Contains(me);
        var watched = await db.Watches.AnyAsync(w => w.UserId == me && w.EpisodeId == league.EpisodeId, ct);
        // How the episode went is for a player who has watched it, or who asks all the same.
        var shown = locked && playing && (watched || anyway);
        var votes = shown
            ? (await db.AnswerVotes.AsNoTracking().Where(v => v.LeagueId == leagueId && playerIds.Contains(v.UserId)).ToListAsync(ct)).ToLookup(v => v.QuestionId)
            : null;

        QuestionResultDto? Result(PredictionQuestion question) => votes is null ? null : new QuestionResultDto(
            question.SettledAtUtc is not null,
            question.Answer,
            question.SettledAtUtc is null && question.ProposedAtUtc is { } proposed ? proposed + PredictionRules.SettleWait : null,
            votes[question.Id].FirstOrDefault(v => v.UserId == me)?.Value,
            [.. votes[question.Id].GroupBy(v => v.Value, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new AnswerTallyDto(g.Key, g.Count()))]);

        int? Points(string userId) => !shown ? null : questions.Where(q => q.SettledAtUtc is not null)
            .Sum(q => PredictionRules.Score(q.Kind, q.Points, q.Answer, predictions.GetValueOrDefault((q.Id, userId))));

        var standings = players.Select(p => new PlayerDto(p.UserId, p.DisplayName, questions.Count(q => predictions.ContainsKey((q.Id, p.UserId))), Points(p.UserId)));
        return new LeagueDto(league.Id, league.GroupId, group, league.ShowId, show?.Title, show?.PosterUrl, episode.SeasonNumber, episode.EpisodeNumber,
            episode.AirsAtUtc?.UtcDateTime, locked,
            // Only for players: a question can give away what came before it.
            !playing ? [] : [.. questions.Select(q => new QuestionDto(q.Id, PredictionRules.Name(q.Kind), q.Text, q.Options, q.Points,
                predictions.GetValueOrDefault((q.Id, me)),
                // Nobody sees anyone else's answer before the lock.
                !locked ? [] : [.. players.Where(p => predictions.ContainsKey((q.Id, p.UserId))).Select(p => new PickDto(p.UserId, p.DisplayName, predictions[(q.Id, p.UserId)]))],
                Result(q)))],
            PredictionRules.State(locked, questions.Count, questions.Count(q => q.ProposedAtUtc is not null), questions.Count(q => q.SettledAtUtc is not null)),
            playing, watched, shown, questions.Count,
            // In the order they joined until there are scores to order them by.
            [.. shown ? standings.OrderByDescending(p => p.Points).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase) : standings]);
    }
}
