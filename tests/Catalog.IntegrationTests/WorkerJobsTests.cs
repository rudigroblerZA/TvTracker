using System.Net;
using System.Text;
using Catalog.Data;
using Catalog.Embeddings;
using Catalog.SyncWorker;
using Catalog.SyncWorker.JustWatch;
using Catalog.SyncWorker.Namesakes;
using Catalog.SyncWorker.Providers;
using Catalog.SyncWorker.Quotes;
using Catalog.SyncWorker.Tmdb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Catalog.IntegrationTests;

/// <summary>
/// The worker's timed jobs, each run as the host runs it: started, then given its rounds by moving the clock. What's
/// asserted is what the catalog holds after a round, what the provider was asked, and what the other services are told.
/// Each job reads the whole catalog, so each test has a database to itself.
/// </summary>
public abstract class WorkerJobTests(PostgresServer server) : IAsyncLifetime
{
    protected static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private WorkerServices? services;

    protected CatalogDatabase Database { get; } = new(server);

    protected WorkerServices Worker => services!;

    protected StagedCatalogProvider Provider => Worker.Provider;

    public async ValueTask InitializeAsync()
    {
        await Database.InitializeAsync();
        services = new WorkerServices(Database);
    }

    public async ValueTask DisposeAsync()
    {
        await Worker.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// What HttpClient throws when its own timeout passes: a cancellation nobody asked for.
    /// </summary>
    protected static TaskCanceledException TimedOut() =>
        new("The request was canceled due to the configured HttpClient.Timeout of 70 seconds elapsing.", new TimeoutException());

    protected static ProviderPerson Person(string id) => new(id, null, null, null, null);

    protected async Task<Person> PersonAsync(string externalId)
    {
        await using var db = Database.Context();
        return await db.People.AsNoTracking().SingleAsync(p => p.ExternalId == externalId, Ct);
    }
}

/// <summary>
/// Vectors for semantic search: which shows are embedded, from what text, and which are left as they are.
/// </summary>
public sealed class ShowEmbeddingIndexerTests(PostgresServer server) : WorkerJobTests(server)
{
    private static readonly TimeSpan Round = TimeSpan.FromSeconds(30);
    private readonly Embedder embedder = new();

    [Fact]
    public async Task New_shows_get_a_vector_of_their_text_the_most_popular_first()
    {
        var quiet = await AddShowAsync("Quiet Show", popularity: 10, overview: null, network: null, genres: []);
        var loud = await AddShowAsync("Harbour Lights", popularity: 90, overview: "A lighthouse keeper and her town.", network: "BBC One", genres: ["Drama", "Mystery"]);

        await StartAsync();

        Assert.Equal(["Harbour Lights. Drama, Mystery. On BBC One. A lighthouse keeper and her town.", "Quiet Show."], Assert.Single(embedder.Batches));
        await using var db = Database.Context();
        var stored = await db.ShowEmbeddings.AsNoTracking().ToDictionaryAsync(e => e.ShowId, Ct);
        Assert.Equal(2, stored.Count);
        Assert.All(stored.Values, e => Assert.Equal((WorkerServices.Model.Id, WorkerServices.Now.UtcDateTime), (e.Model, e.EmbeddedAtUtc)));
        Assert.Equal(Embedder.VectorOf("Quiet Show."), stored[quiet].Embedding.ToArray());
        Assert.NotEqual(stored[quiet].SourceHash, stored[loud].SourceHash);

        // Half a minute on there is nothing to embed.
        await Worker.Time.RoundAsync(Round);
        Assert.Single(embedder.Batches);
    }

    [Fact]
    public async Task A_show_synced_again_with_the_same_text_keeps_its_vector_and_one_whose_text_changed_gets_a_new_one()
    {
        var same = await AddShowAsync("Same As Ever");
        var changed = await AddShowAsync("Rewritten");
        await StartAsync();
        var before = await EmbeddingsAsync();

        // Both are synced an hour on; only one's overview is different.
        Worker.Time.Advance(TimeSpan.FromHours(1));
        var synced = Worker.Time.GetUtcNow().UtcDateTime;
        await using (var db = Database.Context())
        {
            await db.Shows.ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSyncedAtUtc, synced), Ct);
            await db.Shows.Where(s => s.Id == changed).ExecuteUpdateAsync(u => u.SetProperty(s => s.Overview, "A new overview entirely."), Ct);
        }
        await Worker.Time.RoundAsync(Round);

        Assert.Equal(["Rewritten. Drama. On Apple TV+. A new overview entirely."], embedder.Batches[1]);
        var after = await EmbeddingsAsync();
        Assert.Equal(before[same].SourceHash, after[same].SourceHash);
        Assert.Equal(before[same].Embedding.ToArray(), after[same].Embedding.ToArray());
        Assert.NotEqual(before[changed].SourceHash, after[changed].SourceHash);
        // Both count as embedded since the sync, so neither is looked at again.
        Assert.All(after.Values, e => Assert.True(e.EmbeddedAtUtc >= synced));
        await Worker.Time.RoundAsync(Round);
        Assert.Equal(2, embedder.Batches.Count);
    }

    [Fact]
    public async Task A_vector_from_another_model_is_replaced()
    {
        var show = await AddShowAsync("Carried Over");
        await using (var db = Database.Context())
        {
            db.ShowEmbeddings.Add(new ShowEmbedding
            {
                ShowId = show,
                Model = "the-model-before",
                Embedding = new Pgvector.Vector(new float[ShowEmbedding.Dimensions]),
                SourceHash = "from-before",
                EmbeddedAtUtc = WorkerServices.Now.UtcDateTime.AddDays(1)
            });
            await db.SaveChangesAsync(Ct);
        }

        await StartAsync();

        var stored = (await EmbeddingsAsync())[show];
        Assert.Equal(WorkerServices.Model.Id, stored.Model);
        Assert.Equal(Embedder.VectorOf("Carried Over. Drama. On Apple TV+. About Carried Over."), stored.Embedding.ToArray());
    }

    [Fact]
    public async Task A_whole_catalog_is_embedded_in_one_round_thirty_two_shows_at_a_time()
    {
        for (var i = 0; i < 40; i++)
        {
            await AddShowAsync($"Show {i:00}", popularity: 100 - i);
        }

        await StartAsync();

        Assert.Equal([32, 8], embedder.Batches.Select(b => b.Count));
        Assert.StartsWith("Show 00.", embedder.Batches[0][0]);
        Assert.Equal(40, (await EmbeddingsAsync()).Count);
    }

    [Fact]
    public async Task While_the_model_isnt_ready_nothing_is_stored_and_the_next_round_tries_again()
    {
        var show = await AddShowAsync("Waiting");
        embedder.Fails = () => new EmbeddingsUnavailableException("The model is still downloading.");

        await StartAsync();
        Assert.Empty(await EmbeddingsAsync());

        embedder.Fails = null;
        await Worker.Time.RoundAsync(Round);
        Assert.Equal(show, Assert.Single(await EmbeddingsAsync()).Key);
    }

    [Fact]
    public async Task A_request_to_the_model_that_times_out_doesnt_end_the_job()
    {
        var show = await AddShowAsync("Slow To Embed");
        embedder.Fails = TimedOut;

        // Coming back at all is the job waiting for its next round, not ended.
        await StartAsync();

        embedder.Fails = null;
        await Worker.Time.RoundAsync(Round);
        Assert.Equal(show, Assert.Single(await EmbeddingsAsync()).Key);
    }

    [Theory]
    [InlineData("Severance", "Drama|Thriller", "Apple TV+", "Mark leads a team.", "Severance. Drama, Thriller. On Apple TV+. Mark leads a team.")]
    [InlineData("Severance", "", null, null, "Severance.")]
    [InlineData("Severance", "Drama", " ", "  ", "Severance. Drama.")]
    [InlineData("Severance", "", "Apple TV+", null, "Severance. On Apple TV+.")]
    public void A_shows_text_is_what_someone_would_describe_it_by(string title, string genres, string? network, string? overview, string text) =>
        Assert.Equal(text, ShowEmbeddingIndexer.EmbeddingText(title, genres.Split('|', StringSplitOptions.RemoveEmptyEntries), network, overview));

    private Task StartAsync() =>
        Worker.StartAsync(new ShowEmbeddingIndexer(Worker.Scopes, embedder, WorkerServices.Model, Worker.Time, Worker.Log<ShowEmbeddingIndexer>()));

    private async Task<Guid> AddShowAsync(string title, double popularity = 50, string? overview = "", string? network = "Apple TV+", List<string>? genres = null)
    {
        var id = Guid.NewGuid();
        await using var db = Database.Context();
        db.Shows.Add(new Show
        {
            Id = id,
            Source = "staged",
            ExternalId = id.ToString("N"),
            Title = title,
            Overview = overview == "" ? $"About {title}." : overview,
            Network = network,
            Genres = genres ?? ["Drama"],
            Popularity = popularity,
            LastSyncedAtUtc = WorkerServices.Now.UtcDateTime
        });
        await db.SaveChangesAsync(Ct);
        return id;
    }

    private async Task<Dictionary<Guid, ShowEmbedding>> EmbeddingsAsync()
    {
        await using var db = Database.Context();
        return await db.ShowEmbeddings.AsNoTracking().ToDictionaryAsync(e => e.ShowId, Ct);
    }

    /// <summary>
    /// The embedding model, as far as the indexer goes: a vector that depends only on the text, and what it was asked
    /// to embed, a list per call.
    /// </summary>
    private sealed class Embedder : IEmbeddingGenerator<string, Embedding<float>>
    {
        public List<List<string>> Batches { get; } = [];

        public Func<Exception>? Fails { get; set; }

        public static float[] VectorOf(string text)
        {
            var vector = new float[ShowEmbedding.Dimensions];
            vector[text.Sum(c => c) % ShowEmbedding.Dimensions] = 1;
            return vector;
        }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (Fails is { } fails)
            {
                throw fails();
            }
            var texts = values.ToList();
            Batches.Add(texts);
            return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(texts.Select(t => new Embedding<float>(VectorOf(t)))));
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// Who made it: shows imported before their makers were fetched are fetched again, and the careers of the people who
/// matter are looked up, each a little at a time.
/// </summary>
public sealed class CreativesServiceTests(PostgresServer server) : WorkerJobTests(server)
{
    private static ProviderCreative Maker(string name, string id, params string[] roles) => new(name, null, roles, Person(id));

    private Task StartAsync() => Worker.StartAsync(new CreativesService(Worker.Scopes, Worker.Time, Worker.Log<CreativesService>()));

    /// <summary>
    /// A show in the catalog whose makers weren't fetched when it was synced, some hours ago.
    /// </summary>
    private async Task<ProviderShow> ImportedWithoutMakersAsync(string id, double popularity = 50)
    {
        var show = WorkerServices.Show(id, id) with { Popularity = popularity };
        await Worker.ImportAsync(show);
        return show;
    }

    private async Task<Show> StoredAsync(string externalId)
    {
        await using var db = Database.Context();
        return await db.Shows.Include(s => s.Creatives).ThenInclude(c => c.Person).AsNoTracking().SingleAsync(s => s.ExternalId == externalId, Ct);
    }

    [Fact]
    public async Task A_show_synced_without_its_makers_is_fetched_again_and_gets_them()
    {
        var show = await ImportedWithoutMakersAsync("harbour-lights");
        Worker.Time.Advance(TimeSpan.FromHours(2));
        Provider.Shows[show.ExternalId] = show with { Creatives = [Maker("Nell Ward", "c1", "Creator", "Executive Producer")] };
        Provider.Forget();

        await StartAsync();

        var stored = await StoredAsync(show.ExternalId);
        Assert.True(stored.CreativesImported);
        var maker = Assert.Single(stored.Creatives);
        Assert.Equal(("Nell Ward", "c1"), (maker.Person.Name, maker.Person.ExternalId));
        Assert.Equal(["Creator", "Executive Producer"], maker.Roles);

        // It has them now, so the next round leaves it alone.
        await Worker.Time.RoundAsync(Minute);
        Assert.Equal(1, Provider.Count($"show:{show.ExternalId}"));
    }

    [Fact]
    public async Task A_show_synced_within_the_hour_is_left_for_later()
    {
        var show = await ImportedWithoutMakersAsync("just-synced");
        Worker.Time.Advance(TimeSpan.FromMinutes(59));
        Provider.Forget();

        await StartAsync();
        Assert.Equal(0, Provider.Count($"show:{show.ExternalId}"));

        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(2));
        Assert.Equal(1, Provider.Count($"show:{show.ExternalId}"));
    }

    [Fact]
    public async Task A_show_the_provider_fails_is_tried_again_in_an_hour_and_the_others_go_on()
    {
        var failing = await ImportedWithoutMakersAsync("failing", popularity: 90);
        var fine = await ImportedWithoutMakersAsync("fine", popularity: 10);
        Worker.Time.Advance(TimeSpan.FromHours(2));
        Provider.Shows[fine.ExternalId] = fine with { Creatives = [] };
        Provider.Before = (call, _) => call == $"show:{failing.ExternalId}" ? throw new HttpRequestException("TVmaze answered 500.") : Task.CompletedTask;
        Provider.Forget();

        await StartAsync();

        Assert.Equal(["show:failing", "show:fine"], Provider.Asked.Where(a => a.StartsWith("show:", StringComparison.Ordinal)));
        Assert.True((await StoredAsync(fine.ExternalId)).CreativesImported);
        Assert.False((await StoredAsync(failing.ExternalId)).CreativesImported);

        // Not every minute: the provider's limit is shared with everything else.
        await Worker.Time.RoundAsync(Minute);
        Assert.Equal(1, Provider.Count("show:failing"));
        await Worker.Time.RoundAsync(TimeSpan.FromHours(1));
        Assert.Equal(2, Provider.Count("show:failing"));
    }

    [Fact]
    public async Task A_show_the_provider_no_longer_has_isnt_asked_about_every_minute()
    {
        var gone = await ImportedWithoutMakersAsync("gone");
        Worker.Time.Advance(TimeSpan.FromHours(2));
        Provider.Shows.Remove(gone.ExternalId);
        Provider.Forget();

        await StartAsync();
        await Worker.Time.RoundAsync(Minute);
        await Worker.Time.RoundAsync(Minute);

        Assert.Equal(1, Provider.Count("show:gone"));
        await Worker.Time.RoundAsync(TimeSpan.FromHours(1));
        Assert.Equal(2, Provider.Count("show:gone"));
    }

    [Fact]
    public async Task Careers_are_looked_up_for_creators_and_for_anyone_credited_on_two_shows()
    {
        await Worker.ImportAsync(WorkerServices.Show("one", "One") with
        {
            Creatives = [Maker("Nell Ward", "creator", "Creator"), Maker("Exec Once", "once", "Executive Producer"), Maker("Exec Twice", "twice", "Executive Producer"),
                new ProviderCreative("No Id", null, ["Creator"], null)]
        });
        await Worker.ImportAsync(WorkerServices.Show("two", "Two") with { Creatives = [Maker("Exec Twice", "twice", "Executive Producer"), Maker("Dev", "developer", "Developer")] });
        Provider.Careers["creator"] = new ProviderCareer(5, 2, 4, ["One", "An Earlier Hit"],
            [new ProviderMadeShow("an-earlier-hit", "An Earlier Hit", "https://img.test/hit.jpg", new DateOnly(2015, 1, 1), new DateOnly(2018, 6, 1), ShowStatus.Ended, 8.4, 70, "scripted", ["Creator"])]);
        Provider.Careers["twice"] = new ProviderCareer(2, 0, 2, ["One", "Two"]);
        Provider.Forget();
        Worker.Bus.Clear();

        await StartAsync();

        Assert.Equal(["career:creator", "career:developer", "career:twice"], Provider.Asked.Order(StringComparer.Ordinal));
        var creator = await PersonAsync("creator");
        Assert.Equal((5, 2, 4, Worker.Time.GetUtcNow().UtcDateTime), (creator.CareerShows, creator.CareerCreated, creator.CareerExecutiveProduced, creator.CareerRefreshedAtUtc));
        Assert.Equal(["One", "An Earlier Hit"], creator.CareerNotableShows);
        await using (var db = Database.Context())
        {
            var made = await db.MadeShows.AsNoTracking().SingleAsync(Ct);
            Assert.Equal((creator.Id, "an-earlier-hit", "An Earlier Hit", ShowStatus.Ended, 8.4), (made.PersonId, made.ShowExternalId, made.Title, made.Status, made.Rating));
            Assert.Equal(["Creator"], made.Roles);
        }
        // Analytics is told of the careers there are; the developer's lookup found none.
        var told = Assert.Single(Worker.Bus.Of<PeopleCareersUpdatedIntegrationEvent>()).People.OrderBy(p => p.Name).ToList();
        Assert.Equal([new PersonCareer((await PersonAsync("twice")).Id, "Exec Twice", 2, 0, 2), new PersonCareer(creator.Id, "Nell Ward", 5, 2, 4)], told);
        Assert.NotNull((await PersonAsync("developer")).CareerRefreshedAtUtc);
        Assert.Null((await PersonAsync("once")).CareerRefreshedAtUtc);

        // Not again the next minute, nor for four months.
        await Worker.Time.RoundAsync(Minute);
        await Worker.Time.RoundAsync(TimeSpan.FromDays(119));
        Assert.Equal(3, Provider.Asked.Count);
    }

    [Fact]
    public async Task Four_months_on_a_career_is_read_again_and_the_shows_made_are_replaced()
    {
        await Worker.ImportAsync(WorkerServices.Show("one", "One") with { Creatives = [Maker("Nell Ward", "creator", "Creator")] });
        ProviderMadeShow Made(string id) => new(id, id, null, null, null, ShowStatus.Airing, null, 10, "scripted", ["Creator"]);
        Provider.Careers["creator"] = new ProviderCareer(1, 1, 0, ["One"], [Made("first"), Made("dropped")]);
        await StartAsync();

        Provider.Careers["creator"] = new ProviderCareer(2, 2, 0, ["One", "Second"], [Made("first"), Made("second")]);
        await Worker.Time.RoundAsync(TimeSpan.FromDays(121));

        await using var db = Database.Context();
        Assert.Equal(["first", "second"], await db.MadeShows.AsNoTracking().Select(m => m.ShowExternalId).OrderBy(m => m).ToListAsync(Ct));
        Assert.Equal(2, (await PersonAsync("creator")).CareerShows);
        Assert.Equal(2, Worker.Bus.Of<PeopleCareersUpdatedIntegrationEvent>().Count());
    }

    [Fact]
    public async Task When_the_provider_has_no_career_for_someone_the_shows_they_made_are_kept()
    {
        await Worker.ImportAsync(WorkerServices.Show("one", "One") with { Creatives = [Maker("Nell Ward", "creator", "Creator")] });
        Provider.Careers["creator"] = new ProviderCareer(1, 1, 0, ["One"], [new ProviderMadeShow("first", "First", null, null, null, ShowStatus.Airing, null, 10, "scripted", ["Creator"])]);
        await StartAsync();
        Worker.Bus.Clear();

        Provider.Careers.Remove("creator");
        await Worker.Time.RoundAsync(TimeSpan.FromDays(121));

        await using var db = Database.Context();
        Assert.Equal("first", (await db.MadeShows.AsNoTracking().SingleAsync(Ct)).ShowExternalId);
        // Looked at today, so not again tomorrow.
        Assert.Equal(Worker.Time.GetUtcNow().UtcDateTime, (await PersonAsync("creator")).CareerRefreshedAtUtc);
        Assert.Empty(Worker.Bus.Of<PeopleCareersUpdatedIntegrationEvent>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Someone_whose_career_the_provider_fails_is_tried_again_in_an_hour_and_the_others_are_read(bool timesOut)
    {
        await Worker.ImportAsync(WorkerServices.Show("one", "One") with { Creatives = [Maker("Failing", "failing", "Creator"), Maker("Fine", "fine", "Creator")] });
        Provider.Careers["fine"] = new ProviderCareer(1, 1, 0, ["One"]);
        Provider.Before = (call, _) => call == "career:failing" ? throw (timesOut ? TimedOut() : new HttpRequestException("TVmaze answered 500.")) : Task.CompletedTask;
        Provider.Forget();

        await StartAsync();

        Assert.Equal(1, (await PersonAsync("fine")).CareerShows);
        Assert.Null((await PersonAsync("failing")).CareerRefreshedAtUtc);
        await Worker.Time.RoundAsync(Minute);
        Assert.Equal(1, Provider.Count("career:failing"));
        await Worker.Time.RoundAsync(TimeSpan.FromHours(1));
        Assert.Equal(2, Provider.Count("career:failing"));
    }
}

/// <summary>
/// Actors' roles across the provider, for the reunion radar: who is asked about, what is stored, and what is sent on.
/// </summary>
public sealed class CastCreditsServiceTests(PostgresServer server) : WorkerJobTests(server)
{
    private static ProviderCastMember Actor(string name, string? id) => new(name, "Someone", null, [], id is null ? null : Person(id));

    private static ProviderActingRole Role(string showId, string title, string? character = "Someone", double popularity = 40) =>
        new(showId, title, $"https://img.test/{showId}.jpg", ShowStatus.Ended, new DateOnly(2019, 5, 1), popularity, 7.7, character, false);

    private Task StartAsync() => Worker.StartAsync(new CastCreditsService(Worker.Scopes, Worker.Time, Worker.Log<CastCreditsService>()));

    private async Task<List<PersonCastCredit>> CreditsAsync(string personExternalId)
    {
        var person = await PersonAsync(personExternalId);
        await using var db = Database.Context();
        return await db.CastCredits.AsNoTracking().Where(c => c.PersonId == person.Id).OrderBy(c => c.ShowExternalId).ToListAsync(Ct);
    }

    [Fact]
    public async Task An_actors_roles_are_stored_with_the_catalogs_show_where_it_has_one_and_sent_on()
    {
        var showId = await Worker.ImportAsync(WorkerServices.Show("harbour-lights", "Harbour Lights") with { Cast = [Actor("Ada Finch", "ada"), Actor("Tom Reed", "tom")] });
        Provider.Roles["ada"] = [Role("harbour-lights", "Harbour Lights", "Mara"), Role("elsewhere", "Elsewhere", null, popularity: 12)];
        Worker.Bus.Clear();

        await StartAsync();

        var credits = await CreditsAsync("ada");
        Assert.Equal([("elsewhere", null, "Elsewhere", null), ("harbour-lights", showId, "Harbour Lights", "Mara")],
            credits.Select(c => (c.ShowExternalId, c.ShowId, c.Title, c.Character)));
        Assert.Equal("https://img.test/elsewhere.jpg", credits[0].PosterUrl);
        Assert.Equal(ShowStatus.Ended, credits[0].Status);
        Assert.Equal(new DateOnly(2019, 5, 1), credits[0].Premiered);
        Assert.Equal(12, credits[0].Popularity);
        Assert.Equal(7.7, credits[0].Rating);
        Assert.False(credits[0].Voice);
        Assert.Equal(Worker.Time.GetUtcNow().UtcDateTime, (await PersonAsync("ada")).CastCreditsRefreshedAtUtc);

        // Both actors in one event; the one the provider knows no roles for is sent with none.
        var sent = Assert.Single(Worker.Bus.Of<PeopleCastCreditsUpdatedIntegrationEvent>()).People.ToDictionary(p => p.Name);
        Assert.Equal(["elsewhere", "harbour-lights"], sent["Ada Finch"].Roles.Select(r => r.ShowExternalId).Order());
        Assert.Equal(showId, sent["Ada Finch"].Roles.Single(r => r.ShowExternalId == "harbour-lights").ShowId);
        Assert.Empty(sent["Tom Reed"].Roles);
    }

    [Fact]
    public async Task Roles_are_read_again_after_four_months_and_what_the_provider_dropped_goes()
    {
        await Worker.ImportAsync(WorkerServices.Show("harbour-lights", "Harbour Lights") with { Cast = [Actor("Ada Finch", "ada")] });
        Provider.Roles["ada"] = [Role("kept", "Working Title"), Role("dropped", "Dropped")];
        await StartAsync();

        // Not the next minute, nor for 119 days.
        await Worker.Time.RoundAsync(Minute);
        await Worker.Time.RoundAsync(TimeSpan.FromDays(119));
        Assert.Equal(1, Provider.Count("roles:ada"));

        Provider.Roles["ada"] = [Role("kept", "Final Title", "Lead"), Role("new", "New")];
        Worker.Bus.Clear();
        await Worker.Time.RoundAsync(TimeSpan.FromDays(2));

        Assert.Equal([("kept", "Final Title", "Lead"), ("new", "New", "Someone")], (await CreditsAsync("ada")).Select(c => (c.ShowExternalId, c.Title, c.Character)));
        var sent = Assert.Single(Assert.Single(Worker.Bus.Of<PeopleCastCreditsUpdatedIntegrationEvent>()).People);
        Assert.Equal(["kept", "new"], sent.Roles.Select(r => r.ShowExternalId).Order());
    }

    [Fact]
    public async Task Only_actors_the_provider_has_an_id_for_are_asked_about()
    {
        await Worker.ImportAsync(WorkerServices.Show("harbour-lights", "Harbour Lights") with
        {
            Cast = [Actor("Ada Finch", "ada"), Actor("Known By Name Only", null)],
            // A maker with an id who is in no cast.
            Creatives = [new ProviderCreative("Nell Ward", null, ["Creator"], Person("nell"))]
        });
        Provider.Forget();

        await StartAsync();

        Assert.Equal(["roles:ada"], Provider.Asked);
    }

    [Fact]
    public async Task Thirty_actors_are_asked_about_in_a_round_and_the_rest_in_the_next()
    {
        await Worker.ImportAsync(WorkerServices.Show("big-cast", "Big Cast") with { Cast = [.. Enumerable.Range(0, 31).Select(i => Actor($"Actor {i:00}", $"a{i:00}"))] });
        Provider.Forget();

        await StartAsync();
        // The leads first.
        Assert.Equal(Enumerable.Range(0, 30).Select(i => $"roles:a{i:00}"), Provider.Asked);

        await Worker.Time.RoundAsync(Minute);
        Assert.Equal("roles:a30", Provider.Asked[^1]);
        Assert.Equal(31, Provider.Asked.Count);
    }

    [Fact]
    public async Task An_actor_the_provider_fails_is_tried_again_in_an_hour_and_the_others_are_stored()
    {
        await Worker.ImportAsync(WorkerServices.Show("harbour-lights", "Harbour Lights") with { Cast = [Actor("Ada Finch", "ada"), Actor("Tom Reed", "tom")] });
        Provider.Roles["tom"] = [Role("elsewhere", "Elsewhere")];
        Provider.Before = (call, _) => call == "roles:ada" ? throw new HttpRequestException("TVmaze answered 500.") : Task.CompletedTask;
        Worker.Bus.Clear();

        await StartAsync();

        Assert.Single(await CreditsAsync("tom"));
        Assert.Null((await PersonAsync("ada")).CastCreditsRefreshedAtUtc);
        Assert.Equal(["Tom Reed"], Assert.Single(Worker.Bus.Of<PeopleCastCreditsUpdatedIntegrationEvent>()).People.Select(p => p.Name));

        await Worker.Time.RoundAsync(Minute);
        Assert.Equal(1, Provider.Count("roles:ada"));
        await Worker.Time.RoundAsync(TimeSpan.FromHours(1));
        Assert.Equal(2, Provider.Count("roles:ada"));
    }

    [Fact]
    public async Task When_the_provider_fails_everyone_nothing_is_sent()
    {
        await Worker.ImportAsync(WorkerServices.Show("harbour-lights", "Harbour Lights") with { Cast = [Actor("Ada Finch", "ada")] });
        Provider.Before = (call, _) => call.StartsWith("roles:", StringComparison.Ordinal) ? throw new HttpRequestException("TVmaze answered 503.") : Task.CompletedTask;
        Worker.Bus.Clear();

        await StartAsync();

        Assert.Empty(Worker.Bus.Published);
    }

    [Fact]
    public async Task A_request_that_times_out_doesnt_end_the_job()
    {
        await Worker.ImportAsync(WorkerServices.Show("harbour-lights", "Harbour Lights") with { Cast = [Actor("Ada Finch", "ada")] });
        Provider.Roles["ada"] = [Role("elsewhere", "Elsewhere")];
        Provider.Before = (_, _) => throw TimedOut();

        // Coming back at all is the job waiting for its next round, not ended.
        await StartAsync();

        Provider.Before = null;
        await Worker.Time.RoundAsync(Minute);
        Assert.Single(await CreditsAsync("ada"));
    }
}

/// <summary>
/// The jobs that call Wikimedia and JustWatch through clients with a timeout of their own. A request that times out is
/// a cancellation nobody asked for; a job that took it for the worker stopping would end, and with it the worker.
/// </summary>
public sealed class JobsOutliveTimeoutsTests(PostgresServer server) : WorkerJobTests(server)
{
    [Fact]
    public async Task The_hourly_sync_goes_on_after_a_request_times_out()
    {
        var log = new FailureLog<CatalogSyncService>();
        Provider.Before = (call, _) => call == "featured" ? throw TimedOut() : Task.CompletedTask;
        var changes = new ProviderChanges(Worker.Scopes, Worker.Time, Worker.Log<ProviderChanges>());
        var job = new CatalogSyncService(Worker.Scopes, changes, Worker.Time, log);

        await job.StartAsync(Ct);
        try
        {
            for (var i = 0; i < 1000 && log.Failures == 0 && job.ExecuteTask is { IsCompleted: false }; i++)
            {
                await Task.Delay(10, Ct);
            }

            // The failed sync is logged as one, and the job is still there for the next tick.
            Assert.Equal(1, log.Failures);
            Assert.False(job.ExecuteTask!.IsCompleted);
        }
        finally
        {
            await job.StopAsync(CancellationToken.None);
            job.Dispose();
        }
    }

    [Fact]
    public async Task The_namesake_lookups_go_on_after_a_search_times_out()
    {
        var showId = await Worker.ImportAsync(WorkerServices.Show("the-office", "The Office"));
        Provider.Before = (call, _) => call.StartsWith("summaries:", StringComparison.Ordinal) ? throw TimedOut() : Task.CompletedTask;
        await Worker.StartAsync(new NamesakesService(Worker.Scopes, Worker.Time, Worker.Log<NamesakesService>()));

        // The first round, three minutes in, fails; the job tries again a minute later.
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(3));
        Provider.Before = null;
        Provider.Found["The Office"] = [new ProviderShowSummary("the-office", "The Office", null, null, null, null, "US", null, null, 50, null),
            new ProviderShowSummary("the-office-uk", "The Office (UK)", null, new DateOnly(2001, 7, 9), null, "BBC Two", "GB", "English", "scripted", 40, 8.5)];
        await Worker.Time.RoundAsync(Minute);

        await using var db = Database.Context();
        Assert.Equal("US", (await db.NamesakeLookups.AsNoTracking().SingleAsync(l => l.ShowId == showId, Ct)).Country);
        Assert.Equal("the-office-uk", (await db.Namesakes.AsNoTracking().SingleAsync(n => n.ShowId == showId, Ct)).ExternalId);
    }

    [Fact]
    public async Task The_quote_lookups_go_on_after_a_query_times_out()
    {
        await using (var db = Database.Context())
        {
            db.Shows.Add(new Show { Id = Guid.NewGuid(), Source = CatalogSources.TvMaze, ExternalId = "526", Title = "The Office" });
            await db.SaveChangesAsync(Ct);
        }
        using var wikimedia = new TimesOutOnce("""{"results":{"bindings":[]}}""");
        var job = new QuotesService(Worker.Scopes, new WikiquoteClient(wikimedia), Worker.Time, new ConfigurationBuilder().Build(), Worker.Log<QuotesService>());
        await Worker.StartAsync(job);

        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(3));
        await Worker.Time.RoundAsync(Minute);

        // The second round's query went, and the show counts as looked up.
        Assert.Equal(2, wikimedia.Requests);
        await using var after = Database.Context();
        Assert.Null((await after.QuoteSources.AsNoTracking().SingleAsync(Ct)).Page);
    }

    [Fact]
    public async Task The_where_to_watch_lookups_go_on_after_a_request_times_out()
    {
        using var justWatch = new TimesOutOnce("[]");
        var options = Options.Create(new JustWatchOptions { Token = "partner-token", Regions = ["US"] });
        using var http = new HttpClient(justWatch) { BaseAddress = new Uri("https://justwatch.test/contentpartner/") };
        var job = new JustWatchService(Worker.Scopes, new JustWatchClient(http, options), options, new ConfigurationBuilder().Build(), Worker.Time, Worker.Log<JustWatchService>());
        await Worker.StartAsync(job);

        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(2));
        await Worker.Time.RoundAsync(Minute);

        Assert.Equal(2, justWatch.Requests);
    }

    /// <summary>
    /// A service whose first request times out and whose later ones answer.
    /// </summary>
    private sealed class TimesOutOnce(string json) : HttpMessageHandler, IHttpClientFactory
    {
        private int requests;

        public int Requests => Volatile.Read(ref requests);

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Interlocked.Increment(ref requests) == 1
                ? throw TimedOut()
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
    }

    /// <summary>
    /// A job's log, counted: how many errors it wrote.
    /// </summary>
    private sealed class FailureLog<T> : ILogger<T>
    {
        private int failures;

        public int Failures => Volatile.Read(ref failures);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                Interlocked.Increment(ref failures);
            }
        }
    }
}

/// <summary>
/// JustWatch's where to watch: a show it fails on doesn't hold up the shows after it.
/// </summary>
public sealed class JustWatchFailuresTests(PostgresServer server) : WorkerJobTests(server)
{
    [Fact]
    public async Task A_show_justwatch_fails_on_keeps_what_it_has_and_lets_the_next_round_start_with_the_others()
    {
        var (failing, next, justWatch) = await TwoShowsAsync(HttpStatusCode.UnprocessableEntity);
        List<string> Asked() => [.. justWatch.Requests.Select(AskedAbout).OfType<string>()];

        // The first round ends at the failing show; the second, a minute on, asks about the next one.
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(2));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        await Worker.Time.RoundAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(["tt0000001", "tt0000002"], Asked());
        await using (var after = Database.Context())
        {
            var listing = await after.JustWatchListings.AsNoTracking().SingleAsync(l => l.ShowId == failing, Ct);
            Assert.Equal((true, "/us/tv-show/broken"), (listing.Found, listing.Path));
            Assert.Equal("Apple TV", (await after.WatchProviders.AsNoTracking().SingleAsync(w => w.ShowId == failing, Ct)).ProviderName);
            Assert.True((await after.JustWatchListings.AsNoTracking().SingleAsync(l => l.ShowId == next, Ct)).Found);
        }

        // A day later the failing show is asked about again.
        await Worker.Time.RoundAsync(TimeSpan.FromDays(1));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(["tt0000001", "tt0000002", "tt0000001"], Asked());
    }

    [Fact]
    public async Task JustWatch_being_down_puts_no_show_off()
    {
        var (failing, _, justWatch) = await TwoShowsAsync(HttpStatusCode.ServiceUnavailable);

        // Each round ends at the first show, and the next starts with it again: the outage says nothing about the show.
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(2));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(["tt0000001", "tt0000001"], [.. justWatch.Requests.Select(AskedAbout).OfType<string>()]);
        await using var after = Database.Context();
        // Still as long unasked as it was: checked a month before the test began.
        Assert.True((await after.JustWatchListings.AsNoTracking().SingleAsync(l => l.ShowId == failing, Ct)).CheckedAtUtc < Worker.Time.GetUtcNow().UtcDateTime.AddDays(-29));
    }

    [Fact]
    public async Task A_show_only_JustWatch_is_down_for_is_put_off_once_the_others_are_seen_to_answer()
    {
        var (failing, next, justWatch) = await TwoShowsAsync(HttpStatusCode.ServiceUnavailable);

        // Three rounds end at the first show. The fourth asks about it last: the other answers, it fails again.
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(2));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        await Worker.Time.RoundAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(["tt0000001", "tt0000001", "tt0000001", "tt0000002", "tt0000001"], [.. justWatch.Requests.Select(AskedAbout).OfType<string>()]);
        await using (var after = Database.Context())
        {
            // Put off for a day, with what it has; the other has its answer.
            var listing = await after.JustWatchListings.AsNoTracking().SingleAsync(l => l.ShowId == failing, Ct);
            Assert.Equal((true, "/us/tv-show/broken"), (listing.Found, listing.Path));
            Assert.True(listing.CheckedAtUtc > Worker.Time.GetUtcNow().UtcDateTime.AddDays(-29));
            Assert.True((await after.JustWatchListings.AsNoTracking().SingleAsync(l => l.ShowId == next, Ct)).Found);
        }

        // The next round has nothing to ask.
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(5, justWatch.Requests.Select(AskedAbout).OfType<string>().Count());
    }

    /// <summary>
    /// Two shows, the more popular with a listing a month old, and the service started against a JustWatch that
    /// answers for the second and says <paramref name="toTheFirst"/> to the first.
    /// </summary>
    private async Task<(Guid Failing, Guid Next, StandInHttp JustWatch)> TwoShowsAsync(HttpStatusCode toTheFirst)
    {
        var now = Worker.Time.GetUtcNow().UtcDateTime;
        Guid failing = Guid.NewGuid(), next = Guid.NewGuid();
        await using (var db = Database.Context())
        {
            db.Shows.AddRange(
                new Show { Id = failing, Source = CatalogSources.TvMaze, ExternalId = "broken", Title = "Broken", Popularity = 90, ImdbId = "tt0000001" },
                new Show { Id = next, Source = CatalogSources.TvMaze, ExternalId = "next", Title = "Next", Popularity = 80, ImdbId = "tt0000002" });
            await db.SaveChangesAsync(Ct);
            await JustWatchService.ApplyAsync(db, failing, "US", [new("Apple TV", WatchProviderType.Stream, "https://click.justwatch.com/a?r=x")], "/us/tv-show/broken", now.AddDays(-30), Ct);
        }
        // JustWatch, active in the US, with an answer for one show and an error for any other.
        var justWatch = new StandInHttp(asked =>
            asked.Url.AbsolutePath.EndsWith("/countries", StringComparison.Ordinal) ? StandInHttp.Json("""[ { "full_locale": "en_US", "status": "active" } ]""")
            : asked.Url.AbsolutePath.Contains("/providers/", StringComparison.Ordinal) ? StandInHttp.Json("[]")
            : AskedAbout(asked) == "tt0000002" ? StandInHttp.Json("""{ "title": "Next", "full_path": "/us/tv-show/next", "offers": [] }""")
            : new HttpResponseMessage(toTheFirst));
        var options = Options.Create(new JustWatchOptions { Token = "partner-token", Regions = ["US"] });
        var http = justWatch.CreateClient("justwatch");
        await Worker.StartAsync(new JustWatchService(Worker.Scopes, new JustWatchClient(http, options), options, new ConfigurationBuilder().Build(), Worker.Time, Worker.Log<JustWatchService>()));
        return (failing, next, justWatch);
    }

    /// <summary>
    /// The IMDb id a request asks about; null for JustWatch's countries and services.
    /// </summary>
    private static string? AskedAbout(StandInHttp.Asked asked) => System.Web.HttpUtility.ParseQueryString(asked.Url.Query)["id"];
}

/// <summary>
/// TMDB's ratings: which shows are asked about, and what each answer leaves on the show.
/// </summary>
public sealed class TmdbRatingsTests(PostgresServer server) : WorkerJobTests(server)
{
    [Fact]
    public async Task Shows_with_an_imdb_id_are_asked_about_most_popular_first_and_keep_what_tmdb_says()
    {
        var now = Worker.Time.GetUtcNow().UtcDateTime;
        Guid known = Guid.NewGuid(), unknown = Guid.NewGuid(), unvoted = Guid.NewGuid(), noImdb = Guid.NewGuid(), fresh = Guid.NewGuid(), stale = Guid.NewGuid();
        await using (var db = Database.Context())
        {
            Show Of(Guid id, string title, double popularity, string? imdb) =>
                new() { Id = id, Source = CatalogSources.TvMaze, ExternalId = title, Title = title, Popularity = popularity, ImdbId = imdb };
            var asked = Of(fresh, "Asked yesterday", 95, "tt0000005");
            (asked.TmdbId, asked.TmdbRating, asked.TmdbVotes, asked.TmdbCheckedAtUtc) = (5, 7.0, 40, now.AddDays(-1));
            var old = Of(stale, "Asked last month", 60, "tt0000006");
            (old.TmdbId, old.TmdbRating, old.TmdbVotes, old.TmdbCheckedAtUtc) = (6, 6.1, 90, now.AddDays(-30));
            db.Shows.AddRange(Of(known, "Known", 90, "tt0000001"), Of(unknown, "Unknown", 80, "tt0000002"), Of(unvoted, "Unvoted", 70, "tt0000003"),
                Of(noImdb, "No IMDb id", 99, null), asked, old);
            await db.SaveChangesAsync(Ct);
        }
        var tmdb = CannedTmdb(new()
        {
            ["tt0000001"] = """{ "tv_results": [ { "id": 1396, "vote_average": 8.9, "vote_count": 15000 } ] }""",
            ["tt0000002"] = """{ "tv_results": [] }""",
            ["tt0000003"] = """{ "tv_results": [ { "id": 77, "vote_average": 0, "vote_count": 0 } ] }""",
            // TMDB no longer has the show it once knew.
            ["tt0000006"] = """{ "tv_results": [] }""",
        });
        var options = Options.Create(new TmdbOptions { Token = "read-token" });
        using var http = tmdb.CreateClient("tmdb");
        await Worker.StartAsync(new TmdbRatingsService(Worker.Scopes, new TmdbClient(http, options), options, Worker.Time, Worker.Log<TmdbRatingsService>()));

        // The first round, three minutes in: a show, a pause, the next show; then the wait for the next round.
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(3));
        for (var i = 0; i < 4; i++)
        {
            await Worker.Time.RoundAsync(TimeSpan.FromSeconds(1));
        }

        // The show without an IMDb id and the one asked about yesterday are left alone.
        Assert.Equal(["tt0000001", "tt0000002", "tt0000003", "tt0000006"], Asked(tmdb));
        await using var after = Database.Context();
        var shows = await after.Shows.AsNoTracking().ToDictionaryAsync(s => s.Id, s => (s.TmdbId, s.TmdbRating, s.TmdbVotes, Checked: s.TmdbCheckedAtUtc != null), Ct);
        Assert.Equal((1396, 8.9, 15000, true), shows[known]);
        Assert.Equal((null, null, null, true), shows[unknown]);
        Assert.Equal((77, 0.0, 0, true), shows[unvoted]);
        Assert.Equal((null, null, null, false), shows[noImdb]);
        Assert.Equal((5, 7.0, 40, true), shows[fresh]);
        Assert.Equal((null, null, null, true), shows[stale]);
    }

    [Fact]
    public async Task A_show_tmdb_fails_on_keeps_its_rating_and_lets_the_next_round_start_with_the_others()
    {
        var (failing, next, tmdb) = await TwoShowsAsync(HttpStatusCode.UnprocessableEntity);

        // The first round ends at the failing show; the second, a minute on, asks about the next one.
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(3));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        await Worker.Time.RoundAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(["tt0000001", "tt0000002"], Asked(tmdb));
        await using (var after = Database.Context())
        {
            var broken = await after.Shows.AsNoTracking().SingleAsync(s => s.Id == failing, Ct);
            Assert.Equal((9, 7.7, 300), (broken.TmdbId, broken.TmdbRating, broken.TmdbVotes));
            Assert.Equal(8.1, (await after.Shows.AsNoTracking().SingleAsync(s => s.Id == next, Ct)).TmdbRating);
        }

        // A day later the failing show is asked about again.
        await Worker.Time.RoundAsync(TimeSpan.FromDays(1));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(["tt0000001", "tt0000002", "tt0000001"], Asked(tmdb));
    }

    [Fact]
    public async Task Tmdb_being_down_puts_no_show_off()
    {
        var now = Worker.Time.GetUtcNow().UtcDateTime;
        var (failing, _, tmdb) = await TwoShowsAsync(HttpStatusCode.ServiceUnavailable);

        // Each round ends at the first show, and the next starts with it again: the outage says nothing about the show.
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(3));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(["tt0000001", "tt0000001"], Asked(tmdb));
        await using var after = Database.Context();
        Assert.Equal(now.AddDays(-30), (await after.Shows.AsNoTracking().SingleAsync(s => s.Id == failing, Ct)).TmdbCheckedAtUtc);
    }

    [Fact]
    public async Task A_show_only_tmdb_is_down_for_is_put_off_once_the_others_are_seen_to_answer()
    {
        var now = Worker.Time.GetUtcNow().UtcDateTime;
        var (failing, next, tmdb) = await TwoShowsAsync(HttpStatusCode.ServiceUnavailable);

        // Three rounds end at the first show. The fourth asks about it last: the other answers, it fails again.
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(3));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        await Worker.Time.RoundAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(["tt0000001", "tt0000001", "tt0000001", "tt0000002", "tt0000001"], Asked(tmdb));
        await using (var after = Database.Context())
        {
            // Put off for a day, with the rating it has; the other has its answer.
            var broken = await after.Shows.AsNoTracking().SingleAsync(s => s.Id == failing, Ct);
            Assert.Equal((9, 7.7, 300), (broken.TmdbId, broken.TmdbRating, broken.TmdbVotes));
            Assert.True(broken.TmdbCheckedAtUtc > now.AddDays(-29));
            Assert.Equal(8.1, (await after.Shows.AsNoTracking().SingleAsync(s => s.Id == next, Ct)).TmdbRating);
        }

        // The next round has nothing to ask.
        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(5, Asked(tmdb).Count);
    }

    [Fact]
    public async Task Tmdb_being_down_for_every_show_puts_none_off_however_long_it_lasts()
    {
        var now = Worker.Time.GetUtcNow().UtcDateTime;
        var (failing, next, tmdb) = await TwoShowsAsync(HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable);

        await Worker.Time.RoundAsync(TimeSpan.FromMinutes(3));
        for (var round = 0; round < 8; round++)
        {
            await Worker.Time.RoundAsync(TimeSpan.FromMinutes(1));
        }

        // Three rounds at the first show, three at the second, then the first again: each round one request.
        Assert.Equal(["tt0000001", "tt0000001", "tt0000001", "tt0000002", "tt0000002", "tt0000002", "tt0000001", "tt0000001", "tt0000001"], Asked(tmdb));
        await using var after = Database.Context();
        Assert.Equal(now.AddDays(-30), (await after.Shows.AsNoTracking().SingleAsync(s => s.Id == failing, Ct)).TmdbCheckedAtUtc);
        Assert.Null((await after.Shows.AsNoTracking().SingleAsync(s => s.Id == next, Ct)).TmdbCheckedAtUtc);
    }

    /// <summary>
    /// Two shows, the more popular with a rating a month old, and the service started against a TMDB that answers
    /// for the second and says <paramref name="toTheFirst"/> to the first.
    /// </summary>
    private async Task<(Guid Failing, Guid Next, StandInHttp Tmdb)> TwoShowsAsync(HttpStatusCode toTheFirst, HttpStatusCode? toTheSecond = null)
    {
        var now = Worker.Time.GetUtcNow().UtcDateTime;
        Guid failing = Guid.NewGuid(), next = Guid.NewGuid();
        await using (var db = Database.Context())
        {
            var broken = new Show { Id = failing, Source = CatalogSources.TvMaze, ExternalId = "broken", Title = "Broken", Popularity = 90, ImdbId = "tt0000001" };
            (broken.TmdbId, broken.TmdbRating, broken.TmdbVotes, broken.TmdbCheckedAtUtc) = (9, 7.7, 300, now.AddDays(-30));
            db.Shows.AddRange(broken, new Show { Id = next, Source = CatalogSources.TvMaze, ExternalId = "next", Title = "Next", Popularity = 80, ImdbId = "tt0000002" });
            await db.SaveChangesAsync(Ct);
        }
        var tmdb = toTheSecond is { } down ? new StandInHttp(asked => new HttpResponseMessage(asked.Url.Segments[^1] == "tt0000001" ? toTheFirst : down))
            : CannedTmdb(new() { ["tt0000002"] = """{ "tv_results": [ { "id": 2, "vote_average": 8.1, "vote_count": 50 } ] }""" }, toTheFirst);
        var options = Options.Create(new TmdbOptions { Token = "read-token" });
        var http = tmdb.CreateClient("tmdb");
        await Worker.StartAsync(new TmdbRatingsService(Worker.Scopes, new TmdbClient(http, options), options, Worker.Time, Worker.Log<TmdbRatingsService>()));
        return (failing, next, tmdb);
    }

    /// <summary>
    /// TMDB with an answer for each IMDb id it is asked about, and an error for any other.
    /// </summary>
    private static StandInHttp CannedTmdb(Dictionary<string, string> answers, HttpStatusCode toTheRest = HttpStatusCode.InternalServerError) => new(asked =>
        answers.TryGetValue(asked.Url.Segments[^1], out var answer) ? StandInHttp.Json(answer) : new HttpResponseMessage(toTheRest));

    private static List<string> Asked(StandInHttp tmdb) => [.. tmdb.Requests.Select(r => r.Url.Segments[^1])];
}
