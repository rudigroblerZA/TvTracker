using Catalog.Data;
using Catalog.Embeddings;
using Catalog.SyncWorker;
using Catalog.SyncWorker.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Catalog.IntegrationTests;

/// <summary>
/// The sync worker's services, wired as its Program.cs wires them, for one test: its jobs and runners make their own
/// scopes, so they need the container and not only a context. What stands in for the worker's surroundings:
/// <list type="bullet">
/// <item><b>The provider:</b> <see cref="Provider"/>, which has what the test gives it.</item>
/// <item><b>The clock:</b> <see cref="Time"/>, which moves only when the test moves it.</item>
/// <item><b>The event bus:</b> <see cref="Bus"/>, a list of what was published.</item>
/// <item><b>The host:</b> <see cref="Lifetime"/>, which stops when the test says the worker is shutting down.</item>
/// </list>
/// The database is the real one the test names.
/// </summary>
public sealed class WorkerServices : IAsyncDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 3, 10, 9, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The embedding model the worker is set to, tuned as the one the nanogenre cut was tuned with.
    /// </summary>
    public static readonly EmbeddingModel Model = new() { Id = "test-model", MaxDistance = 0.38 };

    private readonly ServiceProvider services;
    private readonly List<BackgroundService> running = [];

    public WorkerServices(CatalogDatabase database)
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<TimeProvider>(Time);
        collection.AddSingleton<ICatalogProvider>(Provider);
        collection.AddSingleton<IEventBus>(Bus);
        collection.AddSingleton<IHostApplicationLifetime>(Lifetime);
        collection.AddSingleton(Model);
        collection.AddHybridCache();
        collection.AddScoped(_ => database.Context());
        collection.AddScoped<IIntegrationEventOutbox>(s => new IntegrationEventOutbox<CatalogContext>(
            s.GetRequiredService<CatalogContext>(), Bus, Time, NullLogger<IntegrationEventOutbox<CatalogContext>>.Instance));
        collection.AddScoped<CatalogSynchronizer>();
        collection.AddScoped<HistoryResolver>();
        collection.AddSingleton<BulkImportRunner>();
        collection.AddSingleton<CatalogReplayRunner>();
        services = collection.BuildServiceProvider();
    }

    public WorkerClock Time { get; } = new(Now);

    public RecordingEventBus Bus { get; } = new();

    public StagedCatalogProvider Provider { get; } = new();

    public WorkerLifetime Lifetime { get; } = new();

    public IServiceScopeFactory Scopes => services.GetRequiredService<IServiceScopeFactory>();

    public T Get<T>() where T : notnull => services.GetRequiredService<T>();

    public ILogger<T> Log<T>() => services.GetRequiredService<ILogger<T>>();

    /// <summary>
    /// One call on something scoped (the synchronizer, the history resolver), in a scope of its own as a request has.
    /// </summary>
    public async Task<TResult> ScopedAsync<T, TResult>(Func<T, Task<TResult>> call) where T : notnull
    {
        await using var scope = services.CreateAsyncScope();
        return await call(scope.ServiceProvider.GetRequiredService<T>());
    }

    /// <summary>
    /// A running show as a provider gives it: one season and an episode still to come, with no cast, and with its
    /// makers not fetched.
    /// </summary>
    public static ProviderShow Show(string id, string title) =>
        new(id, title, $"About {title}.", null, null, new DateOnly(2022, 2, 18), ShowStatus.Airing, "Apple TV+", ["Drama"], [], 50,
            [new ProviderSeason(1, "Season 1", null, null)], [new ProviderEpisode($"{id}-s1e1", 1, 1, "Pilot", null, Now.AddDays(14), 50, null)],
            [], [], [], 8.1);

    /// <summary>
    /// Has the provider offer the show and imports it, as a search or the hourly sync would; gives the catalog's id for it.
    /// </summary>
    public async Task<Guid> ImportAsync(ProviderShow show)
    {
        var ct = TestContext.Current.CancellationToken;
        Provider.Shows[show.ExternalId] = show;
        Assert.Equal(ImportOutcome.Imported, (await ScopedAsync((CatalogSynchronizer s) => s.ImportShowAsync(show.ExternalId, ct))).Outcome);
        return await ScopedAsync((CatalogContext db) => db.Shows.Where(s => s.Source == Provider.Name && s.ExternalId == show.ExternalId).Select(s => s.Id).SingleAsync(ct));
    }

    /// <summary>
    /// Starts one of the worker's jobs and comes back once it is waiting on the clock: after its first round, or, for
    /// a job that waits before its first, before it.
    /// </summary>
    public async Task StartAsync(BackgroundService job)
    {
        var waits = Time.Waits;
        running.Add(job);
        await job.StartAsync(TestContext.Current.CancellationToken);
        await Time.WaitingAsync(waits);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var job in running)
        {
            await job.StopAsync(CancellationToken.None);
            job.Dispose();
        }
        Lifetime.Dispose();
        await services.DisposeAsync();
    }
}

/// <summary>
/// A clock that moves when a test moves it, and counts the waits started on it: a job that has started its next wait
/// has finished its round, which a test can wait for instead of sleeping.
/// </summary>
public sealed class WorkerClock(DateTimeOffset now) : FakeTimeProvider(now)
{
    private int waits;

    public int Waits => Volatile.Read(ref waits);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        Interlocked.Increment(ref waits);
        return timer;
    }

    /// <summary>
    /// Moves the clock on, and comes back once the job it woke has done its round and waits again.
    /// </summary>
    public async Task RoundAsync(TimeSpan after)
    {
        var before = Waits;
        Advance(after);
        await WaitingAsync(before);
    }

    /// <summary>
    /// Comes back once a wait has started since <paramref name="waitsBefore"/> were counted; fails the test when none has in half a minute.
    /// </summary>
    public async Task WaitingAsync(int waitsBefore)
    {
        for (var i = 0; i < 3000 && Waits == waitsBefore; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.True(Waits > waitsBefore, "Timed out waiting for the job to finish its round.");
    }
}

/// <summary>
/// The worker's host, as far as its runners look at it: running until the test stops it.
/// </summary>
public sealed class WorkerLifetime : IHostApplicationLifetime, IDisposable
{
    private readonly CancellationTokenSource stopping = new();

    public CancellationToken ApplicationStarted => CancellationToken.None;

    public CancellationToken ApplicationStopping => stopping.Token;

    public CancellationToken ApplicationStopped => CancellationToken.None;

    public void StopApplication() => stopping.Cancel();

    public void Dispose() => stopping.Dispose();
}

/// <summary>
/// A catalog provider a test stages: the shows, lookups, careers and acting roles it has, what it was asked, and, when
/// the test wants a call held up or failed, what happens before it answers.
/// </summary>
public sealed class StagedCatalogProvider : ICatalogProvider
{
    private readonly List<string> asked = [];

    public string Name => "staged";

    public Dictionary<string, ProviderShow> Shows { get; } = [];

    /// <summary>
    /// The most popular shows' ids, best first; every show's, in no promised order, when the test gives none.
    /// </summary>
    public List<string>? Popular { get; set; }

    /// <summary>
    /// How many pages of its index the provider says it read for the popular shows.
    /// </summary>
    public int IndexPages { get; set; } = 1;

    public Dictionary<string, string> ByTvdb { get; } = [];

    public Dictionary<string, string> ByImdb { get; } = [];

    /// <summary>
    /// What a title search answers, by the text searched for.
    /// </summary>
    public Dictionary<string, List<ProviderShowSummary>> Found { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, ProviderCareer> Careers { get; } = [];

    public Dictionary<string, IReadOnlyList<ProviderActingRole>> Roles { get; } = [];

    /// <summary>
    /// Runs before each answer, with what is asked ("show:x", "search:x", "summaries:x", "popular", "tvdb:x", "imdb:x",
    /// "career:x", "roles:x"): to hold a call up, or throw as the provider failing.
    /// </summary>
    public Func<string, CancellationToken, Task>? Before { get; set; }

    /// <summary>
    /// Everything asked, in order.
    /// </summary>
    public IReadOnlyList<string> Asked
    {
        get
        {
            lock (asked)
            {
                return [.. asked];
            }
        }
    }

    public int Count(string call) => Asked.Count(a => a == call);

    /// <summary>
    /// Forgets what was asked so far: what a test's own setting up asked isn't what it is about.
    /// </summary>
    public void Forget()
    {
        lock (asked)
        {
            asked.Clear();
        }
    }

    private async Task<T> AnswerAsync<T>(string call, Func<T> answer, CancellationToken ct)
    {
        lock (asked)
        {
            asked.Add(call);
        }
        if (Before is { } before)
        {
            await before(call, ct);
        }
        return answer();
    }

    public Task<ProviderShow?> GetShowAsync(string externalId, CancellationToken cancellationToken = default) =>
        AnswerAsync($"show:{externalId}", () => Shows.GetValueOrDefault(externalId), cancellationToken);

    public Task<IReadOnlyList<string>> GetFeaturedShowIdsAsync(CancellationToken cancellationToken = default) =>
        AnswerAsync<IReadOnlyList<string>>("featured", () => [.. Shows.Keys], cancellationToken);

    public Task<IReadOnlyList<string>> GetPopularShowIdsAsync(int count, Action<int>? onPage = null, CancellationToken cancellationToken = default)
    {
        for (var page = 1; page <= IndexPages; page++)
        {
            onPage?.Invoke(page);
        }
        return AnswerAsync<IReadOnlyList<string>>("popular", () => [.. (Popular ?? [.. Shows.Keys]).Take(count)], cancellationToken);
    }

    public Task<IReadOnlyList<string>> SearchShowIdsAsync(string query, int limit, CancellationToken cancellationToken = default) =>
        AnswerAsync<IReadOnlyList<string>>($"search:{query}",
            () => [.. Shows.Where(s => s.Value.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(s => s.Key).Take(limit)], cancellationToken);

    public Task<IReadOnlyList<ProviderShowSummary>> SearchShowsAsync(string query, CancellationToken cancellationToken = default) =>
        AnswerAsync<IReadOnlyList<ProviderShowSummary>>($"summaries:{query}", () => Found.GetValueOrDefault(query) ?? [], cancellationToken);

    public Task<string?> LookUpShowByTvdbAsync(string tvdbId, CancellationToken cancellationToken = default) =>
        AnswerAsync($"tvdb:{tvdbId}", () => ByTvdb.GetValueOrDefault(tvdbId), cancellationToken);

    public Task<string?> LookUpShowByImdbAsync(string imdbId, CancellationToken cancellationToken = default) =>
        AnswerAsync($"imdb:{imdbId}", () => ByImdb.GetValueOrDefault(imdbId), cancellationToken);

    public Task<IReadOnlyDictionary<string, DateTimeOffset>?> GetChangedShowsAsync(TimeSpan within, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>?>(null);

    public Task<IReadOnlyDictionary<string, DateTimeOffset>?> GetChangedPeopleAsync(TimeSpan within, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>?>(null);

    public Task<ProviderCareer?> GetCareerAsync(string personExternalId, CancellationToken cancellationToken = default) =>
        AnswerAsync($"career:{personExternalId}", () => Careers.GetValueOrDefault(personExternalId), cancellationToken);

    public Task<IReadOnlyList<ProviderActingRole>?> GetCastCreditsAsync(string personExternalId, CancellationToken cancellationToken = default) =>
        AnswerAsync($"roles:{personExternalId}", () => Roles.GetValueOrDefault(personExternalId), cancellationToken);
}
