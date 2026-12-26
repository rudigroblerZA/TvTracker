using Analytics.Data;
using Analytics.Worker;
using Analytics.Worker.Insights;
using Analytics.Worker.IntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Analytics.IntegrationTests;

/// <summary>
/// The worker's side of recommendations: what a show's events keep for matching, which events make a member's list
/// due, and the round that works the due lists out again.
/// </summary>
public sealed class RecommendationsWorkerTests(PostgresServer server) : RecommendationsDatabaseTests(server)
{
    private const string Me = "me";
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider time = new(Start);

    private async Task ApplyAsync(params IntegrationEvent[] events)
    {
        foreach (var e in events)
        {
            await using var db = Context();
            await (e switch
            {
                ShowAddedIntegrationEvent x => new CatalogEventHandlers(db, time).HandleAsync(x, Ct),
                ShowNanogenresChangedIntegrationEvent x => new CatalogEventHandlers(db, time).HandleAsync(x, Ct),
                ShowFollowedIntegrationEvent x => new TrackingEventHandlers(db).HandleAsync(x, Ct),
                EpisodeWatchedIntegrationEvent x => new TrackingEventHandlers(db).HandleAsync(x, Ct),
                ShowRatedIntegrationEvent x => new RatingEventHandlers(db).HandleAsync(x, Ct),
                EpisodeRatedIntegrationEvent x => new RatingEventHandlers(db).HandleAsync(x, Ct),
                TrackingSnapshotIntegrationEvent x => new SnapshotHandlers(db, NullLogger<SnapshotHandlers>.Instance).HandleAsync(x, Ct),
                UserDeletedIntegrationEvent x => new UserDeletedHandler(db).HandleAsync(x, Ct),
                _ => throw new NotSupportedException(e.GetType().Name)
            });
        }
    }

    private async Task<List<string>> DueAsync()
    {
        await using var db = Context();
        return await db.RecommendationsDue.AsNoTracking().OrderBy(d => d.MarkedAtUtc).Select(d => d.UserId).ToListAsync(Ct);
    }

    private async Task ClearDueAsync()
    {
        await using var db = Context();
        await db.RecommendationsDue.ExecuteDeleteAsync(Ct);
    }

    /// <summary>
    /// One round of the worker's refresher, with the services it takes from its scope.
    /// </summary>
    private Task<int> RefreshAsync() => RoundAsync(Ct);

    private Task<int> RoundAsync(CancellationToken ct) => WithRefresherAsync(refresher => refresher.RefreshAsync(ct));

    private async Task<int> WithRefresherAsync(Func<RecommendationRefresher, Task<int>> run)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => Context());
        services.AddScoped<Recommender>();
        services.AddScoped<RecommendationStore>();
        services.AddSingleton<TimeProvider>(time);
        await using var provider = services.BuildServiceProvider();
        using var refresher = new RecommendationRefresher(provider.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<RecommendationRefresher>.Instance);
        return await run(refresher);
    }

    /// <summary>
    /// Returns once something in this test's database is waiting for a lock; fails if the round ends, or ten
    /// seconds pass, without that.
    /// </summary>
    private async Task WaitingAsync(Task round)
    {
        await using var db = Context();
        var patience = System.Diagnostics.Stopwatch.StartNew();
        while (await db.Database.SqlQuery<int>($"select count(*)::int as \"Value\" from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'").SingleAsync(Ct) == 0)
        {
            if (round.IsCompleted)
            {
                // Its own failure first, if it had one.
                await round;
                Assert.Fail("The round ended without waiting for the lock.");
            }

            Assert.True(patience.Elapsed < TimeSpan.FromSeconds(10), "Nothing waited for the lock.");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task A_shows_event_keeps_what_shows_are_matched_by()
    {
        var (show, similar) = (Guid.NewGuid(), Guid.NewGuid());

        await ApplyAsync(new ShowAddedIntegrationEvent(show, "Dark", null, ShowStatus.Ended, ["Drama"], ["scripted", "german"], ["Louis Hofmann"], [similar], 80));

        await using var db = Context();
        var stored = await db.Shows.AsNoTracking().SingleAsync(s => s.ShowId == show, Ct);
        Assert.Equal(["scripted", "german"], stored.Keywords);
        Assert.Equal(["Louis Hofmann"], stored.CastNames);
        Assert.Equal([similar], stored.SimilarShowIds);
        Assert.True(stored.FeaturesKnown);
    }

    [Fact]
    public async Task Following_watching_and_rating_a_show_each_make_the_members_list_due_once()
    {
        var show = Guid.NewGuid();
        IntegrationEvent[] events =
        [
            new ShowFollowedIntegrationEvent(Me, show),
            new EpisodeWatchedIntegrationEvent(Me, show, [Guid.NewGuid()]),
            new ShowRatedIntegrationEvent(Me, show, 5)
        ];
        foreach (var e in events)
        {
            await ApplyAsync(e);
            Assert.Equal([Me], await DueAsync());
            await ClearDueAsync();

            // Delivered again: already applied, so nothing is due for it.
            await ApplyAsync(e);
            Assert.Empty(await DueAsync());
        }

        // An episode's stars don't weigh in the picks.
        await ApplyAsync(new EpisodeRatedIntegrationEvent(Me, show, Guid.NewGuid(), 4));
        Assert.Empty(await DueAsync());
    }

    [Fact]
    public async Task A_snapshot_makes_the_list_due_only_when_it_repaired_something()
    {
        var show = Guid.NewGuid();
        await ApplyAsync(new ShowFollowedIntegrationEvent(Me, show) { CreatedAt = Start });
        await ClearDueAsync();

        await ApplyAsync(new TrackingSnapshotIntegrationEvent(Me, Start.AddMinutes(5), [new SnapshotFollow(show, Start)], []));
        Assert.Empty(await DueAsync());

        await ApplyAsync(new TrackingSnapshotIntegrationEvent(Me, Start.AddMinutes(10), [new SnapshotFollow(show, Start), new SnapshotFollow(Guid.NewGuid(), Start.AddMinutes(6))], []));
        Assert.Equal([Me], await DueAsync());
    }

    [Fact]
    public async Task Nanogenres_that_changed_are_kept_and_make_every_stored_list_due()
    {
        var show = Show("Ted Lasso", ["Comedy"]);
        await SaveAsync(show);
        await using (var db = Context())
        {
            await Store(db, time).RebuildAsync("someone-else", Ct);
        }
        var changed = new ShowNanogenresChangedIntegrationEvent([new ShowNanogenreNames(show.ShowId, ["Sports comedy"])]);

        await ApplyAsync(changed);

        await using (var db = Context())
        {
            Assert.Equal(["Sports comedy"], (await db.Nanogenres.AsNoTracking().SingleAsync(Ct)).Names);
        }
        Assert.Equal(["someone-else"], await DueAsync());

        // The same names sent again (the catalog sends them all daily) change nothing.
        await ClearDueAsync();
        await ApplyAsync(new ShowNanogenresChangedIntegrationEvent([new ShowNanogenreNames(show.ShowId, ["Sports comedy"])]));
        Assert.Empty(await DueAsync());
    }

    [Fact]
    public async Task A_round_works_out_the_due_lists_and_clears_them()
    {
        var friends = Show("Friends", ["Comedy", "Romance"]);
        var alike = Show("Frasier", ["Comedy", "Romance"]);
        await SaveAsync(friends, alike);
        await ApplyAsync(new ShowFollowedIntegrationEvent(Me, friends.ShowId));

        Assert.Equal(1, await RefreshAsync());

        Assert.Empty(await DueAsync());
        await using var db = Context();
        var pick = await db.UserRecommendations.AsNoTracking().SingleAsync(r => r.UserId == Me, Ct);
        Assert.Equal((alike.ShowId, "Because you watch Friends", Start.UtcDateTime), (pick.ShowId, pick.Reason, pick.ComputedAtUtc));
        Assert.Equal(0, await RefreshAsync());
    }

    [Fact]
    public async Task A_list_older_rules_made_is_worked_out_again_once()
    {
        var hit = Show("Friends", ["Comedy"], popularity: 90);
        // As the build before the version was kept stored it: two rows, one member.
        await SaveAsync(hit,
            new UserRecommendation { UserId = Me, ShowId = hit.ShowId, Reason = "Old" },
            new UserRecommendation { UserId = Me, ShowId = Guid.NewGuid(), Rank = 1, Reason = "Old" });
        await using (var db = Context())
        {
            await Store(db, time).RebuildAsync("up-to-date", Ct);
        }

        Assert.Equal(1, await WithRefresherAsync(r => r.MarkOutdatedAsync(Ct)));
        Assert.Equal([Me], await DueAsync());
        Assert.Equal(1, await RefreshAsync());

        await using (var db = Context())
        {
            var pick = await db.UserRecommendations.AsNoTracking().SingleAsync(r => r.UserId == Me, Ct);
            Assert.Equal((hit.ShowId, "Popular right now", ForYou.RulesVersion), (pick.ShowId, pick.Reason, pick.RulesVersion));
        }
        // The next start finds nothing to do.
        Assert.Equal(0, await WithRefresherAsync(r => r.MarkOutdatedAsync(Ct)));
        Assert.Empty(await DueAsync());
    }

    [Fact]
    public async Task A_member_marked_again_while_their_list_is_worked_out_stays_due()
    {
        var friends = Show("Friends", ["Comedy", "Romance"]);
        await SaveAsync(friends, Show("Frasier", ["Comedy", "Romance"]));
        await ApplyAsync(new ShowFollowedIntegrationEvent(Me, friends.ShowId));

        // A handler in the middle of its change: the member is marked again, and what changed isn't there to read yet.
        await using var handler = Context();
        await using (var change = await handler.Database.BeginTransactionAsync(Ct))
        {
            await handler.MarkRecommendationsDueAsync(Me, Start.AddMinutes(1), Ct);

            var round = Task.Run(RefreshAsync, Ct);

            // The round works the list out, then waits for the handler before it takes the mark away.
            await WaitingAsync(round);
            Assert.False(round.IsCompleted);
            await change.CommitAsync(Ct);
            await round;
        }

        // The mark it finds isn't the one it worked from, so the next round works the list out again.
        Assert.Equal([Me], await DueAsync());
        Assert.Equal(1, await RefreshAsync());
        Assert.Empty(await DueAsync());
    }

    [Fact]
    public async Task A_show_dismissed_while_the_list_is_worked_out_is_not_on_it()
    {
        var hit = Show("Friends", ["Comedy"], popularity: 90);
        await SaveAsync(hit, Show("Frasier", ["Comedy"], popularity: 50));

        // The member's dismissal is in the middle of being stored when their list is worked out.
        Task<List<UserRecommendation>> round;
        await using var dismissing = Context();
        await using (var change = await dismissing.Database.BeginTransactionAsync(Ct))
        {
            await dismissing.IsErasedAsync(Me, Ct);
            dismissing.Dismissals.Add(new RecommendationDismissal { UserId = Me, ShowId = hit.ShowId, DismissedAtUtc = Start.UtcDateTime });
            await dismissing.SaveChangesAsync(Ct);

            round = Task.Run(async () =>
            {
                await using var db = Context();
                return await Store(db, time).RebuildAsync(Me, Ct);
            }, Ct);
            await WaitingAsync(round);
            await change.CommitAsync(Ct);
        }

        Assert.DoesNotContain(hit.ShowId, (await round).Select(r => r.ShowId));
    }

    [Fact]
    public async Task A_dismissal_waits_for_whatever_holds_the_members_lock()
    {
        // What the test above stands on: a dismissal takes the member's lock, as working their list out does.
        var show = Show("Friends", ["Comedy"]);
        await SaveAsync(show);

        await using var holder = Context();
        Task dismissal;
        await using (var held = await holder.Database.BeginTransactionAsync(Ct))
        {
            await holder.IsErasedAsync(Me, Ct);
            dismissal = Task.Run(async () =>
            {
                await using var db = Context();
                await Store(db, time).DismissAsync(Me, show.ShowId, Ct);
            }, Ct);
            await WaitingAsync(dismissal);
            await held.CommitAsync(Ct);
        }

        await dismissal;
        await using var check = Context();
        Assert.True(await check.Dismissals.AnyAsync(d => d.UserId == Me && d.ShowId == show.ShowId, Ct));
    }

    [Fact]
    public async Task A_round_stopped_halfway_leaves_the_member_due()
    {
        var friends = Show("Friends", ["Comedy", "Romance"]);
        await SaveAsync(friends, Show("Frasier", ["Comedy", "Romance"]));
        await ApplyAsync(new ShowFollowedIntegrationEvent(Me, friends.ShowId));

        // The member's lock is held (their deletion is being recorded, say), so the round can't store the list;
        // the worker is then stopped.
        await using var holder = Context();
        await using (await holder.Database.BeginTransactionAsync(Ct))
        {
            await holder.IsErasedAsync(Me, Ct);
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var round = Task.Run(() => RoundAsync(stopping.Token), Ct);
            await WaitingAsync(round);
            await stopping.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => round);
        }

        Assert.Equal([Me], await DueAsync());
    }

    [Fact]
    public async Task A_show_dismissed_twice_at_once_is_dismissed_once_and_not_at_all_by_a_deleted_member()
    {
        var show = Show("Friends", ["Comedy"]);
        await SaveAsync(show);

        async Task DismissAsync(string member)
        {
            await using var db = Context();
            await Store(db, time).DismissAsync(member, show.ShowId, Ct);
        }

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => DismissAsync(Me), Ct)));

        await using (var db = Context())
        {
            Assert.Equal(1, await db.Dismissals.CountAsync(d => d.UserId == Me, Ct));
        }
        Assert.Equal([Me], await DueAsync());

        // A request that was on its way when the member was deleted writes nothing, and neither does taking one back.
        await ApplyAsync(new UserDeletedIntegrationEvent(Me));
        await DismissAsync(Me);
        await using (var db = Context())
        {
            await Store(db, time).UndismissAsync(Me, show.ShowId, Ct);
            Assert.False(await db.Dismissals.AnyAsync(Ct) || await db.RecommendationsDue.AnyAsync(Ct));
        }
    }

    [Fact]
    public async Task A_deleted_member_leaves_no_picks_dismissals_or_place_in_the_queue()
    {
        var show = Show("Friends", ["Comedy"]);
        await SaveAsync(show, new RecommendationDismissal { UserId = Me, ShowId = show.ShowId },
            new UserRecommendation { UserId = Me, ShowId = Guid.NewGuid(), Reason = "Popular right now" },
            new RecommendationsDue { UserId = Me });

        await ApplyAsync(new UserDeletedIntegrationEvent(Me));

        await using var db = Context();
        Assert.False(await db.Dismissals.AnyAsync(Ct) || await db.UserRecommendations.AnyAsync(Ct) || await db.RecommendationsDue.AnyAsync(Ct));
    }

    [Fact]
    public async Task A_list_worked_out_after_the_member_was_deleted_stores_nothing()
    {
        // The round had read the member as due, or their request had found no list, just before their deletion.
        await SaveAsync(Show("Friends", ["Comedy"], popularity: 90));
        await ApplyAsync(new UserDeletedIntegrationEvent(Me));

        await using var db = Context();
        Assert.Empty(await Store(db, time).RebuildAsync(Me, Ct));
        Assert.False(await db.UserRecommendations.AnyAsync(Ct));

        // Someone else still gets the cold-start pick.
        Assert.Single(await Store(db, time).RebuildAsync("someone-else", Ct));
    }

    [Fact]
    public async Task A_first_list_is_due_again_when_the_shows_changed_while_it_was_worked_out()
    {
        await SaveAsync(Show("Friends", ["Comedy"], popularity: 90));

        // Nothing changed meanwhile: the list is stored and nothing is left due. Nor for a deleted member.
        await using var db = Context();
        Assert.Single(await Store(db, time).BuildFirstAsync(Me, Ct));
        await ApplyAsync(new UserDeletedIntegrationEvent("gone"));
        Assert.Empty(await Store(db, time).BuildFirstAsync("gone", Ct));
        Assert.Empty(await DueAsync());

        // A member whose first list is on its way is marked and has no list yet: a change to the shows marks them
        // again, so the mark isn't the one their first list takes away.
        await db.MarkRecommendationsDueAsync("new", Start, Ct);
        await db.MarkAllRecommendationsDueAsync(Start, Ct);
        Assert.Equal(1, await db.RecommendationsDue.Where(d => d.UserId == "new").Select(d => d.Version).SingleAsync(Ct));
    }

    [Fact]
    public async Task A_members_list_worked_out_several_times_at_once_is_stored_once()
    {
        await SaveAsync([.. Enumerable.Range(0, 10).Select(i => Show($"Show {i}", ["Comedy"], popularity: 50 + i))]);

        async Task<int> RebuildAsync()
        {
            await using var db = Context();
            return (await Store(db, time).RebuildAsync(Me, Ct)).Count;
        }

        var counts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(RebuildAsync, Ct)));

        Assert.All(counts, c => Assert.Equal(10, c));
        await using var check = Context();
        Assert.Equal(10, await check.UserRecommendations.CountAsync(r => r.UserId == Me, Ct));
    }

    [Fact]
    public async Task The_insights_run_keeps_each_shows_DNA_and_makes_stored_lists_due_when_one_changed()
    {
        var show = Show("Dark", ["Drama"]);
        var without = Show("Columbo", ["Crime"]);
        await SaveAsync(show, without);
        await using (var db = Context())
        {
            await Store(db, time).RebuildAsync(Me, Ct);
        }

        async Task RunAsync(double release)
        {
            var sources = Sources(show, without);
            var builder = new DnaList().Begin(sources);
            builder.Add(new ShowInsightContext(sources, show, [], []), Document(show) with
            {
                Dna = new ShowDna([new DnaTrait(DnaTraits.SeasonSize, 0.5, null, ""), new DnaTrait(DnaTraits.Release, release, null, "")])
            });
            builder.Add(new ShowInsightContext(sources, without, [], []), Document(without));
            await using var db = Context();
            await builder.ReplaceAsync(db, Ct);
            await db.SaveChangesAsync(Ct);
        }

        await RunAsync(release: 1);

        await using (var db = Context())
        {
            var dna = await db.Dna.AsNoTracking().SingleAsync(Ct);
            Assert.Equal((show.ShowId, 1, 0.5), (dna.ShowId, dna.Traits[DnaTraits.Release], dna.Traits[DnaTraits.SeasonSize]));
        }
        Assert.Equal([Me], await DueAsync());

        // The next run finds the same DNA: nobody's list is due for it.
        await ClearDueAsync();
        await RunAsync(release: 1);
        Assert.Empty(await DueAsync());

        await RunAsync(release: 0);
        Assert.Equal([Me], await DueAsync());
    }

    private static ShowInsights Document(ShowCopy show) =>
        new(show.ShowId, show.Title, Start.UtcDateTime, new RatingPair(null, null, 0), [], null, null, null, [], new RunFacts(0, 0, 0, null, null, null), null, []);

    private static InsightSources Sources(params ShowCopy[] shows) => new()
    {
        Now = Start,
        Shows = shows.ToDictionary(s => s.ShowId),
        Cast = [],
        CastByShow = Empty<Guid, CastCopy>(),
        CastByPerson = Empty<string, CastCopy>(),
        CastByCharacter = Empty<string, CastCopy>(),
        ProlificMakerByShow = [],
        Creatives = [],
        EpisodeRatings = [],
        ShowRatings = [],
        ShowStarCounts = Empty<Guid, (int Stars, int Count)>(),
        AnnouncedSeasons = Empty<Guid, AnnouncedSeason>(),
        SeasonHistory = Empty<Guid, SeasonRecord>(),
        FollowDates = Empty<Guid, DateTime>(),
        FollowersByShow = Empty<Guid, string>()
    };

    private static ILookup<TKey, TValue> Empty<TKey, TValue>() => Array.Empty<TValue>().ToLookup(_ => default(TKey)!);
}
