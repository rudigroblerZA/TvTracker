using System.Collections.Concurrent;
using System.Security.Claims;
using OpenFeature;
using OpenFeature.Constant;
using OpenFeature.Model;

namespace TvTracker;

/// <summary>
/// The feature flags, by their keys in flagd (src/TvTracker.AppHost/Flags/flagd.json). Shared by the services and the
/// UI (TvTracker.UI links this file), so both sides gate a feature by the same key. Every flag is a boolean whose
/// fallback is <see cref="DefaultFor"/>.
/// </summary>
public static class FeatureFlags
{
    public const string Blend = "blend";
    public const string Universes = "universes";
    public const string EssentialCut = "essential-cut";
    public const string TonightPlan = "tonight-plan";
    public const string ReunionRadar = "reunion-radar";
    public const string ShowDna = "show-dna";
    public const string Forecasts = "forecasts";
    public const string Nanogenres = "nanogenres";
    public const string DnaTwins = "dna-twins";
    public const string GetsGood = "gets-good";
    public const string CreatorFingerprint = "creator-fingerprint";
    public const string TimeMachine = "time-machine";
    public const string Endings = "endings";
    public const string Refresher = "refresher";
    public const string CatchUp = "catch-up";
    public const string WorthGoingBack = "worth-going-back";
    public const string BacklogTriage = "backlog-triage";
    public const string TimeOff = "time-off";
    public const string SpoilerShield = "spoiler-shield";
    public const string Social = "social";
    /// <summary>
    /// Taste Match: compare TV taste with a friend through a link; the friend needs no account. Free, and off until launch.
    /// </summary>
    public const string TasteMatch = "taste-match";
    public const string TonightTogether = "tonight-together";
    /// <summary>
    /// Groups: a few people who pick the next show to start together, joined by invite link.
    /// </summary>
    public const string WatchGroups = "watch-groups";
    /// <summary>
    /// Plot twist: a group's prediction league on one episode, usually a finale. Needs Social and Groups.
    /// </summary>
    public const string PlotTwist = "plot-twist";
    public const string CommunityInsights = "community-insights";
    public const string Corrections = "corrections";
    public const string KnownFaces = "known-faces";
    public const string HolidayEpisodes = "holiday-episodes";
    public const string CallIt = "call-it";
    public const string SixDegrees = "six-degrees";
    public const string TvLife = "tv-life";
    public const string CastAfterwards = "cast-afterwards";
    public const string SpoilerWatch = "spoiler-watch";
    public const string MemorableLines = "memorable-lines";
    public const string WhoSaidIt = "who-said-it";
    public const string TvClock = "tv-clock";
    public const string ItsComplicated = "its-complicated";
    public const string TvAtlas = "tv-atlas";
    public const string EpisodeLengths = "episode-lengths";
    public const string SeasonGaps = "season-gaps";
    public const string CastAges = "cast-ages";
    public const string CharacterNames = "character-names";
    public const string TitleFormulas = "title-formulas";
    public const string EpisodeGrid = "episode-grid";
    public const string Birthdays = "birthdays";
    public const string Milestones = "milestones";
    public const string Namesakes = "namesakes";
    public const string FarFromHome = "far-from-home";
    public const string Streaks = "streaks";
    public const string HistoryImport = "history-import";
    public const string Affiliates = "affiliates";
    public const string Makers = "makers";
    public const string MakersForYou = "makers-for-you";
    public const string SeasonVerdict = "season-verdict";
    public const string CharacterTrail = "character-trail";
    public const string WatchNow = "watch-now";
    public const string CrossoverAlerts = "crossover-alerts";
    public const string WeeklyDigest = "weekly-digest";
    public const string TasteTwins = "taste-twins";
    public const string NetworkReports = "network-reports";
    public const string YearInTv = "year-in-tv";
    public const string EpisodeDuels = "episode-duels";
    public const string CharacterVoting = "character-voting";
    public const string WaitingRoom = "waiting-room";

    /// <summary>
    /// While you wait: a finished show to watch start to end before each show you're caught up on is back.
    /// </summary>
    public const string WhileYouWait = "while-you-wait";
    public const string Mixtape = "mixtape";
    public const string WorthIt = "worth-it";
    public const string Plans = "plans";
    public const string ListLinks = "list-links";
    public const string YourServices = "your-services";
    public const string FamilyPlan = "family-plan";
    public const string Payments = "payments";

    /// <summary>
    /// The insights Pro and Family add: on in flagd.json, each with the plan rule (<see cref="PlanRule"/>) for
    /// <see cref="PaidPlans"/>. A test keeps this in step with the file.
    /// </summary>
    public static readonly IReadOnlySet<string> PaidInsights = new HashSet<string>
    {
        CatchUp, DnaTwins, EssentialCut, Forecasts, MakersForYou, Milestones, Mixtape, NetworkReports, Refresher, ReunionRadar, SpoilerWatch,
        TasteTwins, TimeMachine, TonightPlan, TonightTogether, TvAtlas, TvClock, TvLife, WhileYouWait, YearInTv, YourServices,
    };

    /// <summary>
    /// The plans the paid insights are part of, as flagd.json's <c>plans</c> metadata names them.
    /// </summary>
    public static readonly IReadOnlySet<string> PaidPlans = new HashSet<string> { "plus", "family" };

    /// <summary>
    /// The flags flagd.json turns on (its <c>defaultVariant</c>); every other flag is off there. A test keeps the two
    /// in step.
    /// </summary>
    public static readonly IReadOnlySet<string> OnByDefault = new HashSet<string>(
    [
        HistoryImport, SpoilerShield, WatchNow, WaitingRoom, Universes, Social, WatchGroups, PlotTwist, ListLinks, TasteMatch,
        Plans, Payments, FamilyPlan, Affiliates,
        BacklogTriage, Blend, CallIt, Endings, EpisodeGrid, GetsGood, HolidayEpisodes, Nanogenres, ShowDna, Streaks, WeeklyDigest, WorthIt,
        CharacterVoting, ItsComplicated,
        .. PaidInsights,
    ]);

    /// <summary>
    /// Every flag's key: this class's string constants, less the four that name something else (a context attribute, a
    /// plan, two metadata keys). <see cref="Plans"/> is a flag though <see cref="PlansMetadata"/> has the same text, so
    /// they are left out by name, not by value.
    /// </summary>
    public static readonly IReadOnlyList<string> All =
    [
        .. typeof(FeatureFlags).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)
                && f.Name is not (nameof(PlanAttribute) or nameof(FreePlan) or nameof(PlansMetadata) or nameof(NameMetadata)))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Distinct()
    ];

    /// <summary>
    /// The plans each flag was last seen limited to (null: every plan), from the metadata flagd sent with an answer.
    /// The flags page can put any flag into the paid plans or take one out, which only flagd knows; this is what
    /// <see cref="DefaultFor"/> goes by when flagd stops answering. Per process, so a flag never evaluated in a
    /// process falls back to <see cref="PaidInsights"/> there.
    /// </summary>
    private static readonly ConcurrentDictionary<string, (string? Said, IReadOnlySet<string>? Plans)> SeenPlans = new();

    /// <summary>
    /// The plans a flag's <see cref="PlansMetadata"/> names ("plus,family"), in order; empty for none, which means every plan.
    /// </summary>
    public static string[] ParsePlans(string? plans) =>
        plans?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>
    /// Records the plans <paramref name="flag"/> is limited to, as its <see cref="PlansMetadata"/> says
    /// ("plus,family"; null or empty for every plan). Asked on every evaluation, so the same answer again costs a lookup.
    /// </summary>
    public static void RememberPlans(string flag, string? plans)
    {
        if (SeenPlans.TryGetValue(flag, out var seen) && seen.Said == plans)
        {
            return;
        }
        SeenPlans[flag] = (plans, ParsePlans(plans) is { Length: > 0 } limited ? limited.ToHashSet() : null);
    }

    /// <summary>
    /// Records the plans a flag is limited to from an answer flagd gave; an answer that failed carries nothing to record.
    /// </summary>
    public static void Remember(FlagEvaluationDetails<bool> details)
    {
        if (details.ErrorType == ErrorType.None && details.FlagMetadata is { } metadata)
        {
            RememberPlans(details.FlagKey, metadata.GetString(PlansMetadata));
        }
    }

    /// <summary>
    /// The plans <paramref name="flag"/> is limited to, or null for every plan: as flagd last said, else as flagd.json has it.
    /// </summary>
    private static IReadOnlySet<string>? PlansOf(string flag) =>
        SeenPlans.TryGetValue(flag, out var seen) ? seen.Plans : PaidInsights.Contains(flag) ? PaidPlans : null;

    /// <summary>
    /// What <paramref name="flag"/> evaluates to when flagd is down, unreachable or doesn't know it: what flagd.json
    /// says by default, with the flag's plan rule (<see cref="PlansOf"/>). A flag server outage neither takes features
    /// away nor brings back the ones turned off, and it doesn't hand a paid feature to a caller known to be on
    /// another plan. No plan in <paramref name="context"/>, or an empty one, means "not known", and the flag isn't
    /// limited, as with flagd. A flag the flags page turned off is still on here: only the plans are remembered.
    /// </summary>
    public static bool DefaultFor(string flag, EvaluationContext? context = null) =>
        OnByDefault.Contains(flag)
        && (PlansOf(flag) is not { } plans
            || context?.ContainsKey(PlanAttribute) != true
            || context.GetValue(PlanAttribute).AsString is not { Length: > 0 } plan
            || plans.Contains(plan));

    /// <summary>
    /// Whether <paramref name="flag"/> is on, falling back to <see cref="DefaultFor"/> when flagd can't answer. Read
    /// flags through this, so no caller goes back to a fixed default.
    /// </summary>
    public static async Task<bool> IsOnAsync(this IFeatureClient client, string flag, EvaluationContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var details = await client.GetBooleanDetailsAsync(flag, DefaultFor(flag, context), context, cancellationToken: cancellationToken);
        Remember(details);
        return details.Value;
    }

    /// <summary>
    /// The context attribute that carries the caller's plan ("free", "plus", "family"; see <c>Plans</c>). A flag in a plan
    /// has a targeting rule that turns it off when <c>plan</c> is set and isn't one of the flag's plans (<see cref="PlanRule"/>).
    /// No <c>plan</c> means "not known" (the plan service is down, or the <see cref="Plans"/> flag is off), and the flag
    /// isn't limited by plan: its default variant decides.
    /// </summary>
    public const string PlanAttribute = "plan";

    /// <summary>
    /// The free plan's key, which signed-out callers are on.
    /// </summary>
    public const string FreePlan = "free";

    /// <summary>
    /// The flag metadata key listing a flag's plans, comma-separated ("plus,family"); absent = every plan.
    /// </summary>
    public const string PlansMetadata = "plans";

    /// <summary>
    /// The flag metadata key with a feature's short name, for the plan page ("Essential cut").
    /// </summary>
    public const string NameMetadata = "name";

    /// <summary>
    /// The flagd targeting rule (JSON Logic) that limits a flag to <paramref name="plans"/>: off when the context's plan is
    /// set and isn't one of them; otherwise null, so the flag's default variant decides.
    /// </summary>
    public static string PlanRule(IEnumerable<string> plans) =>
        "{\"if\":[{\"and\":[{\"var\":\"plan\"},{\"!\":{\"in\":[{\"var\":\"plan\"},["
        + string.Join(",", plans.Select(p => $"\"{p}\"")) + "]]}}]},\"off\",null]}";

    /// <summary>
    /// The evaluation context for a user, so flags can target them: <c>targetingKey</c> is the Keycloak user id
    /// (also what fractional rollouts hash), and <c>email</c> is included when known. <paramref name="plan"/>, when
    /// known, goes in as <see cref="PlanAttribute"/>, so a flag can be part of some plans only (the caller works it out:
    /// <see cref="FreePlan"/> when signed out, and nothing while the <see cref="Plans"/> flag is off).
    /// </summary>
    public static EvaluationContext ContextFor(ClaimsPrincipal? user, string? plan = null) =>
        user?.Identity?.IsAuthenticated == true
            ? Context((user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value,
                (user.FindFirst("email") ?? user.FindFirst(ClaimTypes.Email))?.Value, plan)
            : Context(null, null, plan);

    /// <summary>
    /// The same context for a user known by id rather than by a request's claims: a background job acting for them
    /// (Notifications deciding, per follower, whether a flagged alert goes out).
    /// It carries no plan, so a plan rule never applies: use it only for flags that aren't part of a plan (a test
    /// checks the notification flags have none), or the alert reaches people whose plan doesn't have the feature.
    /// </summary>
    public static EvaluationContext ContextForUser(string userId, string? email) => Context(userId, email, plan: null);

    private static EvaluationContext Context(string? userId, string? email, string? plan)
    {
        var context = EvaluationContext.Builder();
        if (userId is not null)
        {
            context.SetTargetingKey(userId);
        }
        if (email is not null)
        {
            context.Set("email", email);
        }
        if (plan is not null)
        {
            context.Set(PlanAttribute, plan);
        }
        return context.Build();
    }
}
