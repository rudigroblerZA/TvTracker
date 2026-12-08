using Catalog.Data;
using Catalog.SyncWorker;
using Microsoft.EntityFrameworkCore;
using TvTracker.IntegrationEvents;

namespace Catalog.IntegrationTests;

/// <summary>
/// The bulk import through its runner: a job is started as the import CLI starts one, and what's asserted is what its
/// status says while it runs and when it's done, and which shows the catalog holds afterwards. The provider is staged;
/// the synchronizer and the database are real.
/// </summary>
public sealed class BulkImportTests(CatalogDatabase database) : IClassFixture<CatalogDatabase>, IAsyncLifetime
{
    private readonly WorkerServices worker = new(database);

    /// <summary>
    /// Tests share a database: each one's show ids carry this, so they never meet.
    /// </summary>
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private BulkImportRunner Runner => worker.Get<BulkImportRunner>();

    private StagedCatalogProvider Provider => worker.Provider;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => worker.DisposeAsync();

    // --- What a job imports ---------------------------------------------------------------------------------------------

    [Fact]
    public void Before_any_job_there_is_none_to_follow()
    {
        Assert.Null(Runner.Current);
        Assert.False(Runner.TryCancel(Guid.NewGuid()));
    }

    [Fact]
    public async Task Ids_are_imported_one_by_one_and_each_is_counted_by_how_it_went()
    {
        var had = Offer("Slow Horses");
        await worker.ScopedAsync((CatalogSynchronizer s) => s.ImportShowAsync(had, Ct));
        var (severance, andor) = (Offer("Severance"), Offer("Andor"));

        var (started, first) = Runner.TryStart(new BulkImportRequest(Ids: [severance, had, $"gone-{tag}", andor]));

        Assert.True(started);
        Assert.Equal(("running", worker.Time.GetUtcNow().UtcDateTime, (DateTime?)null), (first.State, first.StartedAtUtc, first.FinishedAtUtc));
        var done = await FinishedAsync();
        Assert.Equal(first.Id, done.Id);
        Assert.Equal(("completed", (string?)null, (string?)null), (done.State, done.Stage, done.Error));
        Assert.Equal((4, 4, 2, 1, 1, 0), (done.Total, done.Processed, done.Imported, done.AlreadyInCatalog, done.NotFound, done.Failed));
        Assert.Equal("Andor", done.LastImported);
        Assert.Equal([new BulkImportProblem($"gone-{tag}", "no show with this id")], done.Problems);
        Assert.Equal(worker.Time.GetUtcNow().UtcDateTime, done.FinishedAtUtc);
        Assert.Equal(["Andor", "Severance", "Slow Horses"], await StoredTitlesAsync());
        // The catalog's other services hear of each new show, as from any import.
        Assert.Equal(["Slow Horses", "Severance", "Andor"], worker.Bus.Of<ShowAddedIntegrationEvent>().Select(e => e.Title));
    }

    [Fact]
    public async Task A_title_imports_the_providers_best_match_and_one_without_a_match_is_a_problem()
    {
        Offer("Shrinking");
        Offer("Shrinking Violets");

        Runner.TryStart(new BulkImportRequest(Titles: ["Shrinking", "Nothing Like It"]));

        var done = await FinishedAsync();
        Assert.Equal((2, 1, 1), (done.Total, done.Imported, done.NotFound));
        Assert.Equal([new BulkImportProblem("Nothing Like It", "no match")], done.Problems);
        Assert.Equal(["search:Shrinking", "search:Nothing Like It"], Provider.Asked.Where(a => a.StartsWith("search:", StringComparison.Ordinal)));
        // Only the first of the two the search found.
        Assert.Equal(["Shrinking"], await StoredTitlesAsync());
    }

    [Fact]
    public async Task The_top_shows_are_the_providers_most_popular_as_many_as_asked_for()
    {
        var ids = new[] { Offer("Silo"), Offer("Dark"), Offer("Tehran") };
        Provider.Popular = [ids[1], ids[2], ids[0]];

        Runner.TryStart(new BulkImportRequest(Top: 2));

        var done = await FinishedAsync();
        Assert.Equal((2, 2, "Tehran"), (done.Total, done.Imported, done.LastImported));
        Assert.Equal(["Dark", "Tehran"], await StoredTitlesAsync());
    }

    [Fact]
    public async Task While_the_index_is_read_the_job_says_which_page_it_is_on()
    {
        Offer("Silo");
        Provider.IndexPages = 3;
        var index = Hold("popular");

        Runner.TryStart(new BulkImportRequest(Top: 1));
        await index.Reached;

        Assert.Equal(("running", "Reading staged's show index (page 3)", 0), (Runner.Current!.State, Runner.Current.Stage, Runner.Current.Total));
        index.Release();
        Assert.Equal(1, (await FinishedAsync()).Imported);
    }

    [Fact]
    public async Task An_index_that_cant_be_read_fails_the_job_with_why()
    {
        Provider.Before = (call, _) => call == "popular" ? throw new HttpRequestException("TVmaze answered 503.") : Task.CompletedTask;

        Runner.TryStart(new BulkImportRequest(Top: 10));

        var done = await FinishedAsync();
        Assert.Equal(("failed", "TVmaze answered 503.", 0), (done.State, done.Error, done.Processed));
        Assert.NotNull(done.FinishedAtUtc);
    }

    // --- When a show goes wrong -----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_show_the_provider_fails_is_counted_and_the_rest_still_import()
    {
        var (first, bad, last) = (Offer("Poker Face"), Offer("Broken"), Offer("Pachinko"));
        Provider.Before = (call, _) => call == $"show:{bad}" ? throw new HttpRequestException("TVmaze answered 500.") : Task.CompletedTask;

        Runner.TryStart(new BulkImportRequest(Ids: [first, bad, last]));

        var done = await FinishedAsync();
        Assert.Equal(("completed", 3, 3, 2, 1), (done.State, done.Total, done.Processed, done.Imported, done.Failed));
        Assert.Equal([new BulkImportProblem(bad, "TVmaze answered 500.")], done.Problems);
        Assert.Equal(["Pachinko", "Poker Face"], await StoredTitlesAsync());
    }

    [Fact]
    public async Task A_show_whose_request_times_out_is_one_failed_show_not_the_end_of_the_job()
    {
        var (slow, next) = (Offer("Stalled"), Offer("Trying"));
        // What HttpClient throws when its own timeout passes: a cancellation nobody asked for.
        Provider.Before = (call, _) => call == $"show:{slow}"
            ? throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 70 seconds elapsing.", new TimeoutException())
            : Task.CompletedTask;

        Runner.TryStart(new BulkImportRequest(Ids: [slow, next]));

        var done = await FinishedAsync();
        Assert.Equal(("completed", 2, 1, 1), (done.State, done.Processed, done.Imported, done.Failed));
        Assert.Equal(slow, Assert.Single(done.Problems).Item);
        Assert.Equal(["Trying"], await StoredTitlesAsync());
    }

    [Fact]
    public async Task Only_the_first_two_hundred_problems_are_kept_and_all_are_counted()
    {
        var missing = Enumerable.Range(0, 205).Select(i => $"missing-{i:000}-{tag}").ToList();

        Runner.TryStart(new BulkImportRequest(Ids: missing));

        var done = await FinishedAsync();
        Assert.Equal((205, 205, 205), (done.Total, done.Processed, done.NotFound));
        Assert.Equal(missing.Take(200), done.Problems.Select(p => p.Item));
    }

    // --- One at a time, and stopping one --------------------------------------------------------------------------------

    [Fact]
    public async Task While_a_job_runs_another_isnt_started_and_a_new_one_may_follow_it()
    {
        var (first, second) = (Offer("Fleabag"), Offer("The Crown"));
        var held = Hold($"show:{first}");
        var (_, running) = Runner.TryStart(new BulkImportRequest(Ids: [first]));
        await held.Reached;

        var (started, status) = Runner.TryStart(new BulkImportRequest(Ids: [second]));

        // The caller is told of the job that is running.
        Assert.False(started);
        Assert.Equal((running.Id, "running", "Importing", 1, 0), (status.Id, status.State, status.Stage, status.Total, status.Processed));

        held.Release();
        await FinishedAsync();
        var (again, next) = Runner.TryStart(new BulkImportRequest(Ids: [second]));
        Assert.True(again);
        Assert.NotEqual(running.Id, next.Id);
        Assert.Equal((next.Id, 1), ((await FinishedAsync()).Id, Runner.Current!.Imported));
        Assert.Equal(["Fleabag", "The Crown"], await StoredTitlesAsync());
    }

    [Fact]
    public async Task A_cancelled_job_stops_after_the_show_it_is_on()
    {
        var ids = new[] { Offer("Broadchurch"), Offer("Good Omens"), Offer("Dept. Q") };
        var held = Hold($"show:{ids[1]}");
        var (_, job) = Runner.TryStart(new BulkImportRequest(Ids: ids));
        await held.Reached;

        // Another job's id cancels nothing.
        Assert.False(Runner.TryCancel(Guid.NewGuid()));
        Assert.True(Runner.TryCancel(job.Id));
        held.Release();

        var done = await FinishedAsync();
        Assert.Equal(("cancelled", (string?)null, 3), (done.State, done.Error, done.Total));
        Assert.NotNull(done.FinishedAtUtc);
        Assert.DoesNotContain($"show:{ids[2]}", Provider.Asked);
        Assert.DoesNotContain("Dept. Q", await StoredTitlesAsync());
        // There's nothing left to cancel, and the next job may start.
        Assert.False(Runner.TryCancel(job.Id));
        Assert.True(Runner.TryStart(new BulkImportRequest(Ids: [ids[2]])).Started);
        await FinishedAsync();
    }

    [Fact]
    public async Task The_worker_shutting_down_cancels_the_job()
    {
        var ids = new[] { Offer("Babylon Berlin"), Offer("Succession") };
        var held = Hold($"show:{ids[0]}");
        Runner.TryStart(new BulkImportRequest(Ids: ids));
        await held.Reached;

        worker.Lifetime.StopApplication();
        held.Release();

        Assert.Equal("cancelled", (await FinishedAsync()).State);
        Assert.DoesNotContain($"show:{ids[1]}", Provider.Asked);
    }

    // --- Helpers --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Has the provider offer a show under an id of this test's own, and gives the id.
    /// </summary>
    private string Offer(string title)
    {
        var id = $"{title.ToLowerInvariant().Replace(' ', '-')}-{tag}";
        Provider.Shows[id] = WorkerServices.Show(id, title);
        return id;
    }

    /// <summary>
    /// Holds one of the provider's calls up until the test lets it go, so the job can be looked at mid-run.
    /// </summary>
    private (Task Reached, Action Release) Hold(string call)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Provider.Before = async (asked, _) =>
        {
            if (asked == call)
            {
                reached.TrySetResult();
                await released.Task.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
            }
        };
        return (reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct), () => released.TrySetResult());
    }

    /// <summary>
    /// The job's status once it has stopped running, however it ended.
    /// </summary>
    private async Task<BulkImportStatus> FinishedAsync()
    {
        for (var i = 0; i < 3000 && Runner.Current is not { State: not "running" }; i++)
        {
            await Task.Delay(10, Ct);
        }
        Assert.NotEqual("running", Runner.Current?.State);
        return Runner.Current!;
    }

    /// <summary>
    /// This test's shows the catalog holds, by title.
    /// </summary>
    private async Task<List<string>> StoredTitlesAsync()
    {
        await using var db = database.Context();
        return (await db.Shows.AsNoTracking().Where(s => s.Source == Provider.Name && s.ExternalId.EndsWith(tag)).Select(s => s.Title).ToListAsync(Ct))
            .Order(StringComparer.Ordinal).ToList();
    }
}
