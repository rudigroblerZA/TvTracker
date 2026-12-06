using System.Net;
using System.Net.Http.Json;
using Catalog.API.Apis;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using Pgvector;

namespace Catalog.IntegrationTests;

/// <summary>
/// Blend, Mixtape, the mood fit and the history import's resolve, asked over HTTP (<see cref="CatalogApp"/>). Three
/// dramas whose meanings point along three axes of their own, with shows between them; three reality shows placed by how
/// calm they are (the fixture's model puts every mood on the last axis); and one show the provider knows, for an import.
/// </summary>
public sealed class MixesMoodAndHistoryApiTests(CatalogApp app) : IClassFixture<CatalogApp>, IAsyncLifetime
{
    private const int Last = ShowEmbedding.Dimensions - 1;

    private static readonly Guid Harbour = Guid.NewGuid(), Office = Guid.NewGuid(), Orbit = Guid.NewGuid(), Between = Guid.NewGuid(),
        NearHarbour = Guid.NewGuid(), Centre = Guid.NewGuid(), NotIndexed = Guid.NewGuid();

    private static readonly Guid Calm = Guid.NewGuid(), HalfCalm = Guid.NewGuid(), Loud = Guid.NewGuid();
    private static readonly Guid Imported = Guid.NewGuid(), Pilot = Guid.NewGuid(), Second = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await using var db = app.Context();
        if (await db.Shows.AnyAsync(Ct))
        {
            return;
        }

        Add(db, Harbour, "Harbour", "scripted", ["Drama", "Crime"], (0, 1));
        Add(db, Office, "Office Hours", "scripted", ["Comedy", "Drama"], (1, 1));
        Add(db, Orbit, "Orbit", "scripted", ["Crime", "Drama"], (2, 1));
        Add(db, Between, "Between", "scripted", ["Crime", "Comedy", "Drama"], (0, 1), (1, 1));
        Add(db, NearHarbour, "Near Harbour", "scripted", ["Crime"], (0, 0.96f), (1, 0.28f));
        Add(db, Centre, "Centre", "scripted", ["Drama"], (0, 1), (1, 1), (2, 1));
        // As much between the two as Between is, but a remake of one of them, and another kind of show.
        Add(db, Guid.NewGuid(), "Harbour", "scripted", [], (0, 1), (1, 1));
        Add(db, Guid.NewGuid(), "Harbour Wives", "reality", [], (0, 1), (1, 1));
        Add(db, NotIndexed, "Not Indexed", "scripted", []);

        Add(db, Calm, "Calm", "reality", [], (Last, 1));
        Add(db, HalfCalm, "Half Calm", "reality", [], (Last, 0.6f), (5, 0.8f));
        Add(db, Loud, "Loud", "reality", [], (5, 1));

        db.Shows.Add(new Show
        {
            Id = Imported,
            Source = CatalogSources.TvMaze,
            ExternalId = "tm-1",
            Title = "Imported",
            PosterUrl = "https://img.test/imported.jpg",
            Episodes =
            [
                new Episode { Id = Pilot, ExternalId = "e1", SeasonNumber = 1, EpisodeNumber = 1, Title = "Pilot" },
                new Episode { Id = Second, ExternalId = "e2", SeasonNumber = 1, EpisodeNumber = 2, Title = "Second" },
            ],
        });
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_blend_ranks_the_show_between_the_two_above_one_that_is_only_like_the_first()
    {
        var blend = await app.GetAsync<BlendDto>($"/api/v1/shows/blend?a={Harbour}&b={Office}");

        Assert.Equal(("Harbour", "Office Hours", 50, true, false), (blend.A.Title, blend.B.Title, blend.Lean, blend.Indexed, blend.Loose));
        // The remake of Harbour and the reality show aren't offered; nor are shows about something else altogether.
        Assert.Equal([Between, Centre, NearHarbour], blend.Matches.Take(3).Select(m => m.Show.Id));
        Assert.DoesNotContain(blend.Matches, m => m.Show.Title is "Harbour" or "Harbour Wives" or "Calm");
        var between = blend.Matches[0];
        Assert.Equal((71, 50), (between.Fit, between.LikeA));
        Assert.Equal("Crime", Assert.Single(between.GenresFromA));
        Assert.Equal("Comedy", Assert.Single(between.GenresFromB));
        Assert.Equal("Drama", Assert.Single(between.GenresFromBoth));
        Assert.Equal((28, 95), (blend.Matches[2].Fit, blend.Matches[2].LikeA));
    }

    [Fact]
    public async Task Leaning_a_blend_towards_one_show_puts_the_show_most_like_it_first()
    {
        var blend = await app.GetAsync<BlendDto>($"/api/v1/shows/blend?a={Harbour}&b={Office}&lean=80");
        var beyond = await app.GetAsync<BlendDto>($"/api/v1/shows/blend?a={Harbour}&b={Office}&lean=500");

        Assert.Equal(80, blend.Lean);
        Assert.Equal([(NearHarbour, 71), (Between, 53)], blend.Matches.Take(2).Select(m => (m.Show.Id, m.Fit)));
        Assert.Equal(100, beyond.Lean);
    }

    [Fact]
    public async Task A_blend_with_a_show_not_yet_indexed_says_so_and_has_no_matches()
    {
        var blend = await app.GetAsync<BlendDto>($"/api/v1/shows/blend?a={Harbour}&b={NotIndexed}");

        Assert.False(blend.Indexed);
        Assert.Empty(blend.Matches);
        Assert.Equal("Not Indexed", blend.B.Title);
    }

    [Fact]
    public async Task A_blend_of_a_show_with_itself_is_refused_and_one_with_an_unknown_show_isnt_found()
    {
        using var same = await app.Client.GetAsync($"/api/v1/shows/blend?a={Harbour}&b={Harbour}", Ct);
        using var unknown = await app.Client.GetAsync($"/api/v1/shows/blend?a={Harbour}&b={Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        Assert.Contains("Pick two different shows.", await same.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task A_mixtape_puts_the_show_that_fits_all_three_first_and_says_how_close_it_is_to_each()
    {
        var mixtape = await app.GetAsync<MixtapeDto>($"/api/v1/shows/mixtape?ids={Harbour},{Office},{Orbit}");

        Assert.Equal([Harbour, Office, Orbit], mixtape.Shows.Select(s => s.Id));
        Assert.Equal((true, false), (mixtape.Indexed, mixtape.Loose));
        // In all three, then in two.
        Assert.Equal(["Drama", "Crime"], mixtape.SharedGenres);
        var centre = mixtape.Matches[0];
        Assert.Equal((Centre, 58), (centre.Show.Id, centre.Fit));
        Assert.Equal([Harbour, Office, Orbit], centre.Links.Select(l => l.ShowId));
        Assert.All(centre.Links, link => Assert.Equal((58, "Drama"), (link.Closeness, Assert.Single(link.SharedGenres))));
        // Between two of them is nowhere near the third.
        var between = Assert.Single(mixtape.Matches, m => m.Show.Id == Between);
        Assert.Equal(0, between.Fit);
        Assert.Equal([71, 71, 0], between.Links.Select(l => l.Closeness));
    }

    [Theory]
    [InlineData("two")]
    [InlineData("six")]
    [InlineData("twice")]
    [InlineData("not-an-id")]
    public async Task A_mixtape_takes_three_to_five_different_shows(string given)
    {
        var ids = given switch
        {
            "two" => $"{Harbour},{Office}",
            "six" => string.Join(',', Enumerable.Range(0, 6).Select(_ => Guid.NewGuid())),
            "twice" => $"{Harbour},{Office},{Harbour}",
            _ => $"{Harbour},{Office},orbit",
        };

        using var response = await app.Client.GetAsync($"/api/v1/shows/mixtape?ids={ids}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Pick 3 to 5 different shows.", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_mixtape_with_an_unknown_show_isnt_found()
    {
        using var response = await app.Client.GetAsync($"/api/v1/shows/mixtape?ids={Harbour},{Office},{Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_mood_scores_the_shows_given_best_fit_first_and_leaves_out_one_not_indexed()
    {
        using var response = await app.Client.PostAsJsonAsync("/api/v1/shows/mood", new MoodRequest(" something calm ", [Loud, Calm, HalfCalm, NotIndexed, Calm]), Ct);
        var mood = (await response.Content.ReadFromJsonAsync<MoodResponse>(Ct))!;

        Assert.True(mood.Available);
        // Fit is relative to the shows given: the best is 1 and the worst 0.
        Assert.Equal([new MoodFitDto(Calm, 1, 0), new MoodFitDto(HalfCalm, 0.6, 0.4), new MoodFitDto(Loud, 0, 1)], mood.Fits);
    }

    [Fact]
    public async Task A_mood_with_no_shows_fits_none_and_one_too_short_or_too_long_is_refused()
    {
        using var none = await app.Client.PostAsJsonAsync("/api/v1/shows/mood", new MoodRequest("calm", []), Ct);
        using var tooShort = await app.Client.PostAsJsonAsync("/api/v1/shows/mood", new MoodRequest(" x ", [Calm]), Ct);
        using var tooLong = await app.Client.PostAsJsonAsync("/api/v1/shows/mood", new MoodRequest(new string('x', 201), [Calm]), Ct);

        var fitsNone = (await none.Content.ReadFromJsonAsync<MoodResponse>(Ct))!;
        Assert.True(fitsNone.Available);
        Assert.Empty(fitsNone.Fits);
        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
    }

    [Fact]
    public async Task Resolving_a_history_gives_each_show_its_catalog_id_and_the_ids_of_the_episodes_the_catalog_has()
    {
        ResolveShowsRequest? asked = null;
        app.SyncWorker = async (request, ct) =>
        {
            Assert.Equal("/api/v1/imports/resolve", request.RequestUri!.AbsolutePath);
            asked = await request.Content!.ReadFromJsonAsync<ResolveShowsRequest>(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new ResolveShowsResult(
                [
                    new ResolvedShow("watched", "tm-1", "found"),
                    new ResolvedShow("followed", "tm-1", "imported"),
                    new ResolvedShow("unknown", null, "not-found"),
                    // The worker says it is in, but the catalog doesn't have it.
                    new ResolvedShow("lost", "tm-9", "imported"),
                ])),
            };
        };
        using var member = app.ClientFor("importer");

        using var response = await member.PostAsJsonAsync("/api/v1/history/resolve", new HistoryResolveRequest(
        [
            new HistoryShowRequest("watched", "81189", "Imported", 2019, [new(1, 1), new(1, 3), new(1, 2)], "tt0000001"),
            new HistoryShowRequest("followed", null, "Imported", null, []),
            new HistoryShowRequest("unknown", null, "No Such Show", null, [new(1, 1)]),
            new HistoryShowRequest("lost", null, "Lost", null, [new(1, 1)]),
            new HistoryShowRequest("skipped", null, "Skipped", null, [new(1, 1)]),
        ]), Ct);
        var shows = (await response.Content.ReadFromJsonAsync<HistoryResolveResult>(Ct))!.Shows;

        Assert.Equal(["watched", "followed", "unknown", "lost", "skipped"], shows.Select(s => s.Key));
        var watched = shows[0];
        Assert.Equal(((Guid?)Imported, "Imported", "https://img.test/imported.jpg", "found"), (watched.ShowId, watched.Title, watched.PosterUrl, watched.Outcome));
        // There is no third episode.
        Assert.Equal([new HistoryEpisodeDto(1, 1, Pilot), new HistoryEpisodeDto(1, 2, Second)], watched.Episodes);
        Assert.Equal(((Guid?)Imported, "imported", 0), (shows[1].ShowId, shows[1].Outcome, shows[1].Episodes.Count));
        Assert.Equal([(null, "not-found"), (null, "imported"), (null, "failed")], shows.Skip(2).Select(s => (s.ShowId, s.Outcome)));
        Assert.Equal(new ResolveShowRequest("watched", "81189", "Imported", 2019, "tt0000001"), asked!.Shows[0]);
        Assert.Equal(5, asked.Shows.Count);
    }

    [Fact]
    public async Task Resolving_a_history_while_the_sync_worker_is_down_or_failing_says_to_try_again_later()
    {
        using var member = app.ClientFor("importer");
        var request = new HistoryResolveRequest([new HistoryShowRequest("watched", null, "Imported", null, [])]);

        app.SyncWorker = null;
        using var down = await member.PostAsJsonAsync("/api/v1/history/resolve", request, Ct);
        app.SyncWorker = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var failing = await member.PostAsJsonAsync("/api/v1/history/resolve", request, Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        Assert.Contains("Try again in a few minutes.", await down.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failing.StatusCode);
    }

    [Fact]
    public async Task Resolving_a_history_takes_one_to_ten_shows_from_a_member_only()
    {
        using var member = app.ClientFor("importer");
        var eleven = Enumerable.Range(0, 11).Select(n => new HistoryShowRequest($"k{n}", null, $"Show {n}", null, [])).ToList();

        using var none = await member.PostAsJsonAsync("/api/v1/history/resolve", new HistoryResolveRequest([]), Ct);
        using var tooMany = await member.PostAsJsonAsync("/api/v1/history/resolve", new HistoryResolveRequest(eleven), Ct);
        using var visitor = await app.Client.PostAsJsonAsync("/api/v1/history/resolve", new HistoryResolveRequest(eleven.Take(1).ToList()), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal("Give 1 to 10 shows.", await tooMany.Content.ReadFromJsonAsync<string>(Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, visitor.StatusCode);
    }

    /// <summary>
    /// A show, and its meaning when <paramref name="direction"/> says where it points: each pair is an axis and how far
    /// along it.
    /// </summary>
    private static void Add(CatalogContext db, Guid id, string title, string kind, List<string> genres, params (int Axis, float Length)[] direction)
    {
        db.Shows.Add(new Show { Id = id, Source = "test", ExternalId = id.ToString("N"), Title = title, Keywords = [kind], Genres = genres });
        if (direction.Length == 0)
        {
            return;
        }

        var vector = new float[ShowEmbedding.Dimensions];
        var norm = MathF.Sqrt(direction.Sum(d => d.Length * d.Length));
        foreach (var (axis, length) in direction)
        {
            vector[axis] = length / norm;
        }
        db.ShowEmbeddings.Add(new ShowEmbedding
        {
            ShowId = id,
            Model = "test-model",
            Embedding = new Vector(vector),
            SourceHash = "test",
            EmbeddedAtUtc = CatalogApp.Now.UtcDateTime,
        });
    }
}
