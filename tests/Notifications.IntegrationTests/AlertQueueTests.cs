using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Social.API.Notifications;
using Social.Data;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Notifications.IntegrationTests;

/// <summary>
/// An alert for a show's every follower is set down as its event is heard and made afterwards by a worker
/// (<see cref="AlertQueueHandler{TEvent}"/>, <see cref="AlertFanOutWorker"/>), against a real database.
/// </summary>
public sealed class AlertQueueTests(PostgresServer server) : NotificationsDatabaseTests(server)
{
    private readonly Guid show = Guid.NewGuid();

    private EpisodeAiredIntegrationEvent Aired(string title = "The One") => new(show, "Friends", Guid.NewGuid(), 1, 2, title);

    private UserShow Follows(string user) => new() { UserId = user, ShowId = show, Followed = true, FollowedAtUtc = Now.UtcDateTime };

    /// <summary>
    /// The service's own registrations for the alerts, on this test's database and clock; the worker isn't started,
    /// so each look is the test's to ask for.
    /// </summary>
    private async Task<ServiceProvider> ServicesAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Time);
        services.AddDbContext<SocialContext>(options => options.UseNpgsql(ConnectionString));
        services.AddSingleton(await FlagsAsync());
        services.AddScoped<NotificationFanOut>();
        new EventBusBuilder(services).AddShowAlerts();
        return services.BuildServiceProvider();
    }

    /// <summary>
    /// The dead letters, which can be out of reach.
    /// </summary>
    private sealed class DeadLetters : IDeadLetters
    {
        public bool Unreachable { get; set; }

        public List<(string EventName, Guid EventId, string Content, int Attempts, string Reason)> Kept { get; } = [];

        public Task AddAsync(string eventName, Guid eventId, string content, int attempts, string reason, CancellationToken ct = default)
        {
            if (Unreachable)
            {
                throw new InvalidOperationException("The broker is down.");
            }
            Kept.Add((eventName, eventId, content, attempts, reason));
            return Task.CompletedTask;
        }
    }

    private readonly DeadLetters deadLetters = new();

    private AlertFanOutWorker Worker(ServiceProvider services) =>
        new(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<AlertSignal>(), deadLetters, services.GetRequiredService<TimeProvider>(),
            NullLogger<AlertFanOutWorker>.Instance);

    private static async Task HearAsync(ServiceProvider services, EpisodeAiredIntegrationEvent e)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AlertQueueHandler<EpisodeAiredIntegrationEvent>>().HandleAsync(e, Ct);
    }

    private async Task<List<PendingAlert>> PendingAsync()
    {
        await using var db = Context();
        return await db.PendingAlerts.AsNoTracking().OrderBy(a => a.ReceivedAtUtc).ToListAsync(Ct);
    }

    private async Task<List<string>> ToldAsync()
    {
        await using var db = Context();
        return await db.Inbox.AsNoTracking().OrderBy(i => i.UserId).Select(i => $"{i.UserId}: {i.Body}").ToListAsync(Ct);
    }

    [Fact]
    public async Task Hearing_an_episode_only_sets_it_down_and_the_worker_then_tells_the_followers_once()
    {
        await SaveAsync(Follows("ann"), Follows("ben"));
        await using var services = await ServicesAsync();
        var aired = Aired();

        await HearAsync(services, aired);
        // Heard again, as the broker may deliver it: still one row.
        await HearAsync(services, aired);

        var pending = Assert.Single(await PendingAsync());
        Assert.Equal((aired.Id, nameof(EpisodeAiredIntegrationEvent), 0, Now.UtcDateTime), (pending.EventId, pending.EventType, pending.Attempts, pending.DueAtUtc));
        // Nobody is told while the event is being heard: that is the worker's.
        Assert.Empty(await ToldAsync());

        var worker = Worker(services);
        Assert.True(await worker.MakeNextAsync(Ct));
        Assert.False(await worker.MakeNextAsync(Ct));

        Assert.Equal(["ann: S01E02 \"The One\" is out now.", "ben: S01E02 \"The One\" is out now."], await ToldAsync());
        Assert.Empty(await PendingAsync());

        // Delivered once more after its alert was made: set down and made again, and nobody is told twice.
        await HearAsync(services, aired);
        Assert.True(await worker.MakeNextAsync(Ct));
        Assert.Equal(2, (await ToldAsync()).Count);
        Assert.Empty(await PendingAsync());
    }

    [Fact]
    public async Task An_episode_of_a_show_nobody_follows_isnt_set_down()
    {
        await SaveAsync(new UserShow { UserId = "ann", ShowId = show, Followed = false }, new UserShow { UserId = "ben", ShowId = Guid.NewGuid(), Followed = true });
        await using var services = await ServicesAsync();

        await HearAsync(services, Aired());

        Assert.Empty(await PendingAsync());
    }

    [Fact]
    public async Task Alerts_are_made_oldest_first_and_one_that_another_worker_has_is_left_to_it()
    {
        await SaveAsync(Follows("ann"));
        await using var services = await ServicesAsync();
        await HearAsync(services, Aired("First"));
        Time.Advance(TimeSpan.FromSeconds(1));
        await HearAsync(services, Aired("Second"));
        // Another instance of the service has claimed the first: its due time is moved on while it works.
        await using (var db = Context())
        {
            var claimed = Now.UtcDateTime + AlertFanOutWorker.ClaimedFor;
            await db.PendingAlerts.Where(a => a.Content.Contains("First")).ExecuteUpdateAsync(a => a.SetProperty(x => x.DueAtUtc, claimed), Ct);
        }

        var worker = Worker(services);
        Assert.True(await worker.MakeNextAsync(Ct));
        Assert.False(await worker.MakeNextAsync(Ct));

        Assert.Equal(["ann: S01E02 \"Second\" is out now."], await ToldAsync());
        Assert.Contains("First", Assert.Single(await PendingAsync()).Content);

        // The other instance stopped half way: its claim runs out, and the alert is taken up here.
        Time.Advance(AlertFanOutWorker.ClaimedFor);
        Assert.True(await worker.MakeNextAsync(Ct));
        Assert.Equal(2, (await ToldAsync()).Count);
        Assert.Empty(await PendingAsync());
    }

    [Fact]
    public async Task A_crossover_whose_alert_is_only_made_once_it_has_started_is_told_to_nobody()
    {
        await SaveAsync(Follows("ann"));
        await using var services = await ServicesAsync();
        CrossoverScheduledIntegrationEvent Starting(string name, TimeSpan ahead) =>
            new(Guid.NewGuid(), name, Guid.NewGuid(), "One Chicago", [new CrossoverPartItem(show, "Friends", Guid.NewGuid(), 1, 2, Now + ahead)]);

        // As a replay of the dead letters brings one back days later.
        foreach (var crossover in new[] { Starting("Over", TimeSpan.FromDays(-2)), Starting("Ahead", TimeSpan.FromDays(2)) })
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AlertQueueHandler<CrossoverScheduledIntegrationEvent>>().HandleAsync(crossover, Ct);
            Assert.True(await Worker(services).MakeNextAsync(Ct));
        }

        await using var db = Context();
        Assert.Equal(["Crossover ahead: Ahead"], await db.Inbox.Select(i => i.Title).ToListAsync(Ct));
        Assert.Empty(await PendingAsync());
    }

    [Fact]
    public async Task An_alert_that_cant_be_made_is_tried_again_after_a_growing_wait_and_then_goes_to_the_dead_letters()
    {
        await using var services = await ServicesAsync();
        var id = Guid.NewGuid();
        // From a newer Social than this one, say: a kind of event nothing here makes an alert from.
        await SaveAsync(new PendingAlert { EventId = id, EventType = "SomethingNewIntegrationEvent", Content = "{}", ReceivedAtUtc = Now.UtcDateTime, DueAtUtc = Now.UtcDateTime });
        var worker = Worker(services);

        Assert.True(await worker.MakeNextAsync(Ct));

        var failed = Assert.Single(await PendingAsync());
        Assert.Equal((1, Now.UtcDateTime.AddSeconds(10)), (failed.Attempts, failed.DueAtUtc));
        // Not due yet: left alone.
        Assert.False(await worker.MakeNextAsync(Ct));

        for (var attempt = 2; attempt < AlertFanOutWorker.MaxAttempts; attempt++)
        {
            Time.Advance(AlertFanOutWorker.RetryAfter(attempt - 1));
            Assert.True(await worker.MakeNextAsync(Ct));
            Assert.Equal(attempt, Assert.Single(await PendingAsync()).Attempts);
        }
        Assert.Equal(TimeSpan.FromSeconds(640), AlertFanOutWorker.RetryAfter(AlertFanOutWorker.MaxAttempts - 1));
        Assert.Equal(TimeSpan.FromHours(1), AlertFanOutWorker.RetryAfter(20));

        // The dead letters can't be reached: it stays, or it would be lost.
        deadLetters.Unreachable = true;
        Time.Advance(AlertFanOutWorker.RetryAfter(AlertFanOutWorker.MaxAttempts - 1));
        Assert.True(await worker.MakeNextAsync(Ct));
        Assert.Equal(AlertFanOutWorker.MaxAttempts, Assert.Single(await PendingAsync()).Attempts);

        deadLetters.Unreachable = false;
        Time.Advance(AlertFanOutWorker.RetryAfter(AlertFanOutWorker.MaxAttempts));
        Assert.True(await worker.MakeNextAsync(Ct));

        Assert.Empty(await PendingAsync());
        var letter = Assert.Single(deadLetters.Kept);
        Assert.Equal(("SomethingNewIntegrationEvent", id, "{}", AlertFanOutWorker.MaxAttempts + 1), (letter.EventName, letter.EventId, letter.Content, letter.Attempts));
    }
}
