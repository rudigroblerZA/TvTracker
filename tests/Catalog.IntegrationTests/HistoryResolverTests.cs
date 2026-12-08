using Catalog.Data;
using Catalog.SyncWorker;
using Catalog.SyncWorker.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.IntegrationEvents;

namespace Catalog.IntegrationTests;

/// <summary>
/// Bring your history, as the worker answers it: the entries of someone's export go in, and what's asserted is which
/// provider show each was taken for, whether the catalog has it afterwards, and what the provider was asked. The
/// provider is staged; the synchronizer, the cache and the database are real.
/// </summary>
public sealed class HistoryResolverTests(CatalogDatabase database) : IClassFixture<CatalogDatabase>, IAsyncLifetime
{
    private readonly WorkerServices worker = new(database);

    /// <summary>
    /// Tests share a database: each one's show ids carry this, so they never meet.
    /// </summary>
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private StagedCatalogProvider Provider => worker.Provider;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => worker.DisposeAsync();

    // --- By id ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_show_found_by_its_imdb_id_is_imported_and_the_next_time_only_found()
    {
        var id = Offer("Breaking Bad");
        Provider.ByImdb["tt0903747"] = id;

        var first = await ResolveAsync(new ResolveShowRequest("row-1", null, "Something Else Entirely", 2008, "tt0903747"));
        var second = await ResolveAsync(new ResolveShowRequest("row-9", null, null, null, "tt0903747"));

        Assert.Equal([new ResolvedShow("row-1", id, "imported")], first);
        Assert.Equal([new ResolvedShow("row-9", id, "found")], second);
        Assert.True(await InCatalogAsync(id));
        // The id settles it: the title is never searched for.
        Assert.DoesNotContain(Provider.Asked, a => a.StartsWith("summaries:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_imdb_id_the_provider_doesnt_know_falls_back_to_the_tvdb_id_and_then_the_title()
    {
        var (byTvdb, byTitle) = (Offer("Severance"), Offer("Andor"));
        Provider.ByTvdb["371980"] = byTvdb;
        Provider.Found["Andor"] = [Summary(byTitle, "Andor", 2022)];

        var resolved = await ResolveAsync(
            new ResolveShowRequest("a", "371980", "Severance", 2022, "tt0000001"),
            new ResolveShowRequest("b", "999", "Andor", 2022, "tt0000002"));

        Assert.Equal([new ResolvedShow("a", byTvdb, "imported"), new ResolvedShow("b", byTitle, "imported")], resolved);
        Assert.Equal(["imdb:tt0000001", "tvdb:371980", $"show:{byTvdb}", "imdb:tt0000002", "tvdb:999", "summaries:Andor", $"show:{byTitle}"], Provider.Asked);
    }

    [Fact]
    public async Task A_lookup_is_remembered_hit_or_miss()
    {
        var id = Offer("Slow Horses");
        Provider.ByTvdb["5001"] = id;

        await ResolveAsync(new ResolveShowRequest("a", "5001", null, null), new ResolveShowRequest("b", "5002", "No Such Show", 1999));
        Provider.Forget();
        var again = await ResolveAsync(new ResolveShowRequest("a", "5001", null, null), new ResolveShowRequest("b", "5002", "No Such Show", 1999));

        // A second import of the same export costs the provider nothing.
        Assert.Equal([new ResolvedShow("a", id, "found"), new ResolvedShow("b", null, "not-found")], again);
        Assert.Empty(Provider.Asked);
    }

    [Fact]
    public async Task A_show_the_lookup_names_and_the_provider_then_doesnt_have_isnt_reported_as_in_the_catalog()
    {
        // The provider's index knows the id, and its show page is gone (or, on Wikidata, has no English name).
        Provider.ByTvdb["7001"] = $"vanished-{tag}";

        var resolved = await ResolveAsync(new ResolveShowRequest("a", "7001", null, null));

        Assert.Equal([new ResolvedShow("a", null, "not-found")], resolved);
        Assert.False(await InCatalogAsync($"vanished-{tag}"));
    }

    // --- By title -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_title_is_taken_only_for_a_show_of_the_same_name()
    {
        var office = Offer("The Office");
        Provider.Found["The Office"] = [Summary($"other-{tag}", "The Office Christmas Specials", 2003), Summary(office, "The Office (US)", 2005)];
        Provider.Found["Ghosts"] = [Summary($"wrong-{tag}", "Ghostwriter", 1992), Summary($"also-wrong-{tag}", "Ghosts of the Abyss", 2003)];

        var resolved = await ResolveAsync(
            // Case, punctuation and "&" don't count; a trailing "(US)" on the provider's title doesn't either.
            new ResolveShowRequest("a", null, "the office", null),
            new ResolveShowRequest("b", null, "Ghosts", null));

        Assert.Equal([new ResolvedShow("a", office, "imported"), new ResolvedShow("b", null, "not-found")], resolved);
        // The first search result for "Ghosts" isn't imported for looking close enough.
        Assert.DoesNotContain(Provider.Asked, a => a.StartsWith("show:wrong", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_year_tells_namesakes_apart_give_or_take_one()
    {
        var (uk, us, undated) = (Offer("Ghosts UK"), Offer("Ghosts US"), Offer("Ghosts Undated"));
        Provider.Found["Ghosts"] = [Summary(uk, "Ghosts", 2019), Summary(us, "Ghosts", 2021), Summary(undated, "Ghosts", null)];

        var resolved = await ResolveAsync(
            new ResolveShowRequest("us", null, "Ghosts", 2022),
            new ResolveShowRequest("uk", null, "Ghosts", 2019),
            // No show of the name started near 1990, but one has no date to be wrong by.
            new ResolveShowRequest("undated", null, "Ghosts", 1990));

        Assert.Equal([us, uk, undated], resolved.Select(r => r.ExternalId));
        // One search per year asked for: the answer is remembered by title and year.
        Assert.Equal(3, Provider.Count("summaries:Ghosts"));
    }

    [Fact]
    public async Task With_a_year_a_longer_title_from_that_year_is_taken_when_no_title_is_the_same()
    {
        var id = Offer("Shogun");
        Provider.Found["Shogun"] = [Summary($"older-{tag}", "James Clavell's Shogun", 1980), Summary(id, "FX's Shogun", 2024)];

        Assert.Equal([new ResolvedShow("a", id, "imported")], await ResolveAsync(new ResolveShowRequest("a", null, "Shogun", 2024)));
        // Without the year there is nothing to go by.
        Assert.Equal([new ResolvedShow("b", null, "not-found")], await ResolveAsync(new ResolveShowRequest("b", null, "Shogun", null)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("X")]
    public async Task An_entry_with_no_ids_and_no_real_title_is_not_found_without_asking(string? title)
    {
        Assert.Equal([new ResolvedShow("a", null, "not-found")], await ResolveAsync(new ResolveShowRequest("a", "", title, 2020, "")));
        Assert.Empty(Provider.Asked);
    }

    // --- When it can't finish -------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_show_the_provider_fails_is_failed_the_rest_go_on_and_the_failure_isnt_remembered()
    {
        var fine = Offer("Silo");
        Provider.ByTvdb["1"] = Offer("Dark");
        Provider.ByTvdb["2"] = fine;
        Provider.Before = (call, _) => call == "tvdb:1" ? throw new HttpRequestException("TVmaze answered 502.") : Task.CompletedTask;

        var resolved = await ResolveAsync(new ResolveShowRequest("a", "1", null, null), new ResolveShowRequest("b", "2", null, null));

        Assert.Equal([new ResolvedShow("a", null, "failed"), new ResolvedShow("b", fine, "imported")], resolved);

        // Sent again once the provider is well, it resolves.
        Provider.Before = null;
        Assert.Equal("imported", Assert.Single(await ResolveAsync(new ResolveShowRequest("a", "1", null, null))).Outcome);
    }

    [Fact]
    public async Task Shows_not_reached_in_fifteen_seconds_are_handed_back_for_later()
    {
        var ids = Enumerable.Range(1, 4).Select(i => Offer($"Show {i}")).ToList();
        for (var i = 0; i < ids.Count; i++)
        {
            Provider.ByTvdb[$"{i + 1}"] = ids[i];
        }
        // Each show's lookup takes the provider six seconds.
        Provider.Before = (call, _) =>
        {
            if (call.StartsWith("tvdb:", StringComparison.Ordinal))
            {
                worker.Time.Advance(TimeSpan.FromSeconds(6));
            }
            return Task.CompletedTask;
        };

        var resolved = await ResolveAsync([.. ids.Select((_, i) => new ResolveShowRequest($"row-{i + 1}", $"{i + 1}", null, null))]);

        // The third starts at twelve seconds and is seen through; the fourth would start at eighteen.
        Assert.Equal(["imported", "imported", "imported", "later"], resolved.Select(r => r.Outcome));
        Assert.Null(resolved[3].ExternalId);
        Assert.DoesNotContain("tvdb:4", Provider.Asked);
        Assert.False(await InCatalogAsync(ids[3]));
    }

    // --- Helpers --------------------------------------------------------------------------------------------------------

    private async Task<IReadOnlyList<ResolvedShow>> ResolveAsync(params ResolveShowRequest[] shows) =>
        (await worker.ScopedAsync((HistoryResolver r) => r.ResolveAsync(new ResolveShowsRequest(shows), Ct))).Shows;

    /// <summary>
    /// Has the provider offer a show under an id of this test's own, and gives the id.
    /// </summary>
    private string Offer(string title)
    {
        var id = $"{title.ToLowerInvariant().Replace(' ', '-')}-{tag}";
        Provider.Shows[id] = WorkerServices.Show(id, title);
        return id;
    }

    private static ProviderShowSummary Summary(string id, string title, int? premiered) =>
        new(id, title, null, premiered is { } year ? new DateOnly(year, 3, 1) : null, null, null, "US", "English", "scripted", 50, null);

    private async Task<bool> InCatalogAsync(string externalId)
    {
        await using var db = database.Context();
        return await db.Shows.AnyAsync(s => s.Source == Provider.Name && s.ExternalId == externalId, Ct);
    }
}

/// <summary>
/// What the worker does on other services' events: a followed show is refreshed soon, and Analytics' tags are stored on
/// the shows. Each event is applied once however often it is delivered.
/// </summary>
public sealed class CatalogEventHandlerTests(CatalogDatabase database) : IClassFixture<CatalogDatabase>, IAsyncLifetime
{
    private readonly WorkerServices worker = new(database);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => worker.DisposeAsync();

    [Fact]
    public async Task A_followed_show_is_due_for_a_refresh_now()
    {
        var show = await AddShowAsync(nextRefresh: SyncTime.AddDays(5));

        await FollowedAsync(new ShowFollowedIntegrationEvent("member-1", show));

        Assert.Equal(SyncTime, (await StoredAsync(show)).NextRefreshAtUtc);
    }

    [Fact]
    public async Task A_show_already_overdue_keeps_its_place_in_the_queue()
    {
        var show = await AddShowAsync(nextRefresh: SyncTime.AddHours(-3));

        await FollowedAsync(new ShowFollowedIntegrationEvent("member-1", show));

        Assert.Equal(SyncTime.AddHours(-3), (await StoredAsync(show)).NextRefreshAtUtc);
    }

    [Fact]
    public async Task A_follow_delivered_twice_is_applied_once()
    {
        var show = await AddShowAsync(nextRefresh: SyncTime.AddDays(5));
        var followed = new ShowFollowedIntegrationEvent("member-1", show);
        await FollowedAsync(followed);

        // The refresh it asked for has happened by the time the broker delivers it again.
        await using (var db = database.Context())
        {
            await db.Shows.Where(s => s.Id == show).ExecuteUpdateAsync(u => u.SetProperty(s => s.NextRefreshAtUtc, SyncTime.AddDays(7)), Ct);
        }
        await FollowedAsync(followed);

        Assert.Equal(SyncTime.AddDays(7), (await StoredAsync(show)).NextRefreshAtUtc);
    }

    [Fact]
    public async Task A_follow_of_a_show_the_catalog_doesnt_have_changes_nothing()
    {
        var other = await AddShowAsync(nextRefresh: SyncTime.AddDays(5));

        await FollowedAsync(new ShowFollowedIntegrationEvent("member-1", Guid.NewGuid()));

        Assert.Equal(SyncTime.AddDays(5), (await StoredAsync(other)).NextRefreshAtUtc);
    }

    [Fact]
    public async Task A_shows_tags_are_replaced_with_the_ones_sent()
    {
        var tagged = await AddShowAsync(tags: ["slow-burn"]);
        var cleared = await AddShowAsync(tags: ["gets-good"]);
        var untouched = await AddShowAsync(tags: ["cult-classic"]);

        await TagsChangedAsync(new ShowTagsChangedIntegrationEvent(
        [
            new ShowTagKeys(tagged, ["worth-it", "strong-ending"]),
            new ShowTagKeys(cleared, []),
            // A show the catalog doesn't have, and the same show twice: the first is the one that counts.
            new ShowTagKeys(Guid.NewGuid(), ["worth-it"]),
            new ShowTagKeys(tagged, ["something-else"])
        ]));

        Assert.Equal(["worth-it", "strong-ending"], (await StoredAsync(tagged)).Tags);
        Assert.Empty((await StoredAsync(cleared)).Tags);
        Assert.Equal(["cult-classic"], (await StoredAsync(untouched)).Tags);
    }

    [Fact]
    public async Task Tags_delivered_twice_are_applied_once()
    {
        var show = await AddShowAsync(tags: []);
        var first = new ShowTagsChangedIntegrationEvent([new ShowTagKeys(show, ["worth-it"])]);
        await TagsChangedAsync(first);
        await TagsChangedAsync(new ShowTagsChangedIntegrationEvent([new ShowTagKeys(show, ["worth-it", "gets-good"])]));

        // The older event comes again after the newer one: it doesn't undo it.
        await TagsChangedAsync(first);

        Assert.Equal(["worth-it", "gets-good"], (await StoredAsync(show)).Tags);
    }

    private static DateTime SyncTime => WorkerServices.Now.UtcDateTime;

    private async Task FollowedAsync(ShowFollowedIntegrationEvent e)
    {
        await using var scope = worker.Scopes.CreateAsyncScope();
        await new ShowFollowedHandler(scope.ServiceProvider.GetRequiredService<CatalogContext>(), scope.ServiceProvider.GetRequiredService<CatalogSynchronizer>()).HandleAsync(e, Ct);
    }

    private async Task TagsChangedAsync(ShowTagsChangedIntegrationEvent e)
    {
        await using var db = database.Context();
        await new ShowTagsChangedHandler(db).HandleAsync(e, Ct);
    }

    private async Task<Guid> AddShowAsync(DateTime? nextRefresh = null, List<string>? tags = null)
    {
        var id = Guid.NewGuid();
        await using var db = database.Context();
        db.Shows.Add(new Show { Id = id, Source = "staged", ExternalId = id.ToString("N"), Title = "A Show", NextRefreshAtUtc = nextRefresh ?? SyncTime, Tags = tags ?? [] });
        await db.SaveChangesAsync(Ct);
        return id;
    }

    private async Task<Show> StoredAsync(Guid id)
    {
        await using var db = database.Context();
        return await db.Shows.AsNoTracking().SingleAsync(s => s.Id == id, Ct);
    }
}
