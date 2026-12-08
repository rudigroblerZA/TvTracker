using Catalog.Data;
using Catalog.SyncWorker.Nanogenres;
using Microsoft.EntityFrameworkCore;
using Pgvector;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Catalog.IntegrationTests;

/// <summary>
/// The nanogenre job over a catalog of its own: what it stores (the nanogenres, and each show's list of them), which
/// shows it tells the other services about, and when it holds off. The job reads every show, so each test has a
/// database to itself; the clock is the test's, and a round runs when the test moves it.
/// </summary>
public sealed class NanogenreServiceTests(PostgresServer server) : IAsyncLifetime
{
    private static readonly TimeSpan Startup = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    private readonly CatalogDatabase database = new(server);
    private WorkerServices worker = null!;
    private int axes;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.InitializeAsync();
        worker = new WorkerServices(database);
    }

    public ValueTask DisposeAsync() => worker.DisposeAsync();

    [Fact]
    public async Task The_first_run_stores_the_nanogenres_and_each_shows_list_and_tells_of_every_show()
    {
        var same = NewDirection();
        var medical = new[] { await AddShowAsync("Drama|Medical", same), await AddShowAsync("Drama|Medical", same), await AddShowAsync("Drama|Medical", same) };
        var both = await AddShowAsync("Comedy|Sports|Western");
        var sports = await AddShowAsync("Comedy|Sports");
        var westerns = new[] { await AddShowAsync("Comedy|Western"), await AddShowAsync("Comedy|Western") };
        var plain = await AddShowAsync("Drama");

        await RunFirstRoundAsync();

        await using var db = database.Context();
        var stored = await db.Nanogenres.AsNoTracking().OrderBy(n => n.Slug).ToListAsync(Ct);
        Assert.Equal(
            [("medical-drama", "Medical drama", "cluster", 3), ("sports-comedy", "Sports comedy", "genres", 2), ("western-comedy", "Western comedy", "genres", 3)],
            stored.Select(n => (n.Slug, n.Name, n.Source, n.ShowCount)));
        Assert.All(stored, n => Assert.Equal(worker.Time.GetUtcNow().UtcDateTime, n.ComputedAtUtc));

        var lists = await db.Shows.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Nanogenres, Ct);
        Assert.All(medical, id => Assert.Equal(["medical-drama"], lists[id]));
        // The most specific (the smaller) first.
        Assert.Equal(["sports-comedy", "western-comedy"], lists[both]);
        Assert.Equal(["sports-comedy"], lists[sports]);
        Assert.All(westerns, id => Assert.Equal(["western-comedy"], lists[id]));
        Assert.Empty(lists[plain]);

        // Every show, by name, so a service that lost an event is put right: one in none says so with an empty list.
        var told = Assert.Single(worker.Bus.Of<ShowNanogenresChangedIntegrationEvent>()).Shows.ToDictionary(s => s.ShowId, s => s.Nanogenres);
        Assert.Equal(8, told.Count);
        Assert.Equal(["Sports comedy", "Western comedy"], told[both]);
        Assert.Equal(["Medical drama"], told[medical[0]]);
        Assert.Empty(told[plain]);
    }

    [Fact]
    public async Task With_too_few_shows_embedded_what_is_stored_stays_and_it_looks_again_in_a_quarter_of_an_hour()
    {
        // Three of five have a vector from the current model: under four fifths.
        var legal = new[] { await AddShowAsync("Drama|Legal"), await AddShowAsync("Drama|Legal") };
        await AddShowAsync("Drama");
        var late = new[] { await AddShowAsync("Drama", embedded: false), await AddShowAsync("Drama", embedded: false) };
        await using (var db = database.Context())
        {
            db.Nanogenres.Add(new Nanogenre { Slug = "from-before", Name = "From before", Source = "cluster", ShowCount = 1, ComputedAtUtc = WorkerServices.Now.UtcDateTime.AddDays(-1) });
            await db.SaveChangesAsync(Ct);
            await db.Shows.Where(s => s.Id == legal[0]).ExecuteUpdateAsync(u => u.SetProperty(s => s.Nanogenres, new List<string> { "from-before" }), Ct);
        }

        await RunFirstRoundAsync();

        await using (var db = database.Context())
        {
            Assert.Equal("from-before", (await db.Nanogenres.AsNoTracking().SingleAsync(Ct)).Slug);
            Assert.Equal(["from-before"], (await db.Shows.AsNoTracking().SingleAsync(s => s.Id == legal[0], Ct)).Nanogenres);
        }
        Assert.Empty(worker.Bus.Published);

        // One more is embedded: four of five is enough, and the next look is fifteen minutes on, not six hours.
        await EmbedAsync(late[0]);
        await worker.Time.RoundAsync(TimeSpan.FromMinutes(15));

        await using (var db = database.Context())
        {
            Assert.Equal("legal-drama", (await db.Nanogenres.AsNoTracking().SingleAsync(Ct)).Slug);
            Assert.Equal(["legal-drama"], (await db.Shows.AsNoTracking().SingleAsync(s => s.Id == legal[0], Ct)).Nanogenres);
        }
        Assert.Equal(5, Assert.Single(worker.Bus.Of<ShowNanogenresChangedIntegrationEvent>()).Shows.Count);
    }

    [Fact]
    public async Task Vectors_from_another_model_dont_count_as_embedded()
    {
        await AddShowAsync("Drama|Legal", model: "the-model-before");
        await AddShowAsync("Drama|Legal", model: "the-model-before");

        await RunFirstRoundAsync();

        await using var db = database.Context();
        Assert.Empty(await db.Nanogenres.AsNoTracking().ToListAsync(Ct));
        Assert.Empty(worker.Bus.Published);
    }

    [Fact]
    public async Task Later_runs_tell_only_of_shows_whose_list_changed_and_of_all_again_a_day_on()
    {
        var same = NewDirection();
        var medical = new[] { await AddShowAsync("Drama|Medical", same), await AddShowAsync("Drama|Medical", same), await AddShowAsync("Drama|Medical", same) };
        await AddShowAsync("Drama");
        await RunFirstRoundAsync();
        var firstRun = worker.Time.GetUtcNow().UtcDateTime;
        worker.Bus.Clear();

        // Six hours on nothing has changed: the table is written again, and nobody is told anything.
        await worker.Time.RoundAsync(Interval);
        Assert.Empty(worker.Bus.Published);
        await using (var db = database.Context())
        {
            Assert.Equal(firstRun.AddHours(6), (await db.Nanogenres.AsNoTracking().SingleAsync(Ct)).ComputedAtUtc);
        }

        // One turns out to be a comedy: the two left are a pairing still, and only the one that left is told of.
        await using (var db = database.Context())
        {
            await db.Shows.Where(s => s.Id == medical[2]).ExecuteUpdateAsync(u => u.SetProperty(s => s.Genres, new List<string> { "Comedy" }), Ct);
        }
        await worker.Time.RoundAsync(Interval);
        var changed = Assert.Single(Assert.Single(worker.Bus.Of<ShowNanogenresChangedIntegrationEvent>()).Shows);
        Assert.Equal(medical[2], changed.ShowId);
        Assert.Empty(changed.Nanogenres);
        await using (var db = database.Context())
        {
            var left = await db.Nanogenres.AsNoTracking().SingleAsync(Ct);
            Assert.Equal(("medical-drama", "genres", 2), (left.Slug, left.Source, left.ShowCount));
            Assert.Empty((await db.Shows.AsNoTracking().SingleAsync(s => s.Id == medical[2], Ct)).Nanogenres);
        }
        worker.Bus.Clear();

        await worker.Time.RoundAsync(Interval);
        Assert.Empty(worker.Bus.Published);

        // A day after everything was last sent, everything is sent again.
        await worker.Time.RoundAsync(Interval);
        Assert.Equal(4, Assert.Single(worker.Bus.Of<ShowNanogenresChangedIntegrationEvent>()).Shows.Count);
    }

    [Fact]
    public async Task A_catalog_of_over_five_hundred_shows_is_told_of_in_events_of_five_hundred()
    {
        await using (var db = database.Context())
        {
            for (var i = 0; i < ShowNanogenresChangedIntegrationEvent.MaxShows + 1; i++)
            {
                var id = Guid.NewGuid();
                db.Shows.Add(new Show { Id = id, Source = "staged", ExternalId = id.ToString("N"), Title = $"Show {i}" });
                db.ShowEmbeddings.Add(new ShowEmbedding
                {
                    ShowId = id,
                    Model = WorkerServices.Model.Id,
                    Embedding = new Vector(Direction(i % ShowEmbedding.Dimensions, (i * 7 + 1) % ShowEmbedding.Dimensions)),
                    SourceHash = "test",
                    EmbeddedAtUtc = WorkerServices.Now.UtcDateTime
                });
            }
            await db.SaveChangesAsync(Ct);
        }

        await RunFirstRoundAsync();

        Assert.Equal([500, 1], worker.Bus.Of<ShowNanogenresChangedIntegrationEvent>().Select(e => e.Shows.Count));
    }

    // --- Helpers --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Starts the job and lets its first run happen: three minutes after it starts.
    /// </summary>
    private async Task RunFirstRoundAsync()
    {
        await worker.StartAsync(new NanogenreService(worker.Scopes, WorkerServices.Model, worker.Time, worker.Log<NanogenreService>()));
        await worker.Time.RoundAsync(Startup);
    }

    private static float[] Direction(params int[] axes)
    {
        var vector = new float[ShowEmbedding.Dimensions];
        foreach (var axis in axes)
        {
            vector[axis] += 1 / MathF.Sqrt(axes.Length);
        }
        return vector;
    }

    /// <summary>
    /// An embedding unlike every other this test has made.
    /// </summary>
    private float[] NewDirection() => Direction(axes++);

    /// <summary>
    /// A scripted show with these genres; embedded by the current model, unlike every other show, unless told otherwise.
    /// </summary>
    private async Task<Guid> AddShowAsync(string genres, float[]? direction = null, bool embedded = true, string? model = null)
    {
        var id = Guid.NewGuid();
        await using var db = database.Context();
        db.Shows.Add(new Show { Id = id, Source = "staged", ExternalId = id.ToString("N"), Title = $"Show {id:N}", Genres = [.. genres.Split('|')], Keywords = ["scripted", "english"] });
        await db.SaveChangesAsync(Ct);
        if (embedded)
        {
            await EmbedAsync(id, direction, model);
        }
        return id;
    }

    private async Task EmbedAsync(Guid showId, float[]? direction = null, string? model = null)
    {
        await using var db = database.Context();
        db.ShowEmbeddings.Add(new ShowEmbedding
        {
            ShowId = showId,
            Model = model ?? WorkerServices.Model.Id,
            Embedding = new Vector(direction ?? NewDirection()),
            SourceHash = "test",
            EmbeddedAtUtc = WorkerServices.Now.UtcDateTime
        });
        await db.SaveChangesAsync(Ct);
    }
}
