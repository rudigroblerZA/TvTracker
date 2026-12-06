using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Research.API.Apis;
using Research.API.Services;
using Research.Data;
using TvTracker.Tests;

namespace Research.IntegrationTests;

/// <summary>
/// Drafting an insight with the model and saving a version, over HTTP: the draft is written in the background from the
/// included sources and kept on the show; a save checks the insight and facts, puts the catalog's fields through the
/// sync worker first, and only then keeps a version anyone can read. Each test researches a show of its own.
/// </summary>
public sealed class ResearchDraftAndSaveApiTests(ResearchApp app) : IClassFixture<ResearchApp>
{
    private const string Site = "https://93.184.216.34";
    private const string Review = "Harbour is the rare crime drama that lets its port town breathe between the bodies.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Research(Guid showId, string rest = "") => $"/api/v1/research/{showId}{rest}";

    private Task<WorkspaceDto> WorkspaceAsync(Guid showId) => ResearchApp.GetAsync<WorkspaceDto>(app.Moderator, Research(showId));

    /// <summary>
    /// A show with one source, a review page added by hand.
    /// </summary>
    private async Task<(CatalogShow Show, SourceDto Source)> ShowWithASourceAsync(string title = "Harbour")
    {
        var show = app.AddShow(title);
        app.Pages = _ => StandInHttp.Page($"<html><head><title>{title}, reviewed</title></head><body><article><p>{Review}</p></article></body></html>");
        using var added = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/sources"), new AddSourceRequest($"{Site}/{show.Id}"), Ct);
        return (show, Assert.Single((await ResearchApp.ReadAsync<WorkspaceDto>(added)).Sources));
    }

    /// <summary>
    /// The workspace once the draft being written has been stored, one way or the other.
    /// </summary>
    private async Task<WorkspaceDto> DraftedAsync(Guid showId)
    {
        for (var tries = 0; tries < 400; tries++)
        {
            var workspace = await WorkspaceAsync(showId);
            if (workspace.DraftingSinceUtc is null)
            {
                return workspace;
            }
            await Task.Delay(25, Ct);
        }
        Assert.Fail("The draft was never stored.");
        return null!;
    }

    private List<StandInHttp.Asked> ChatsAbout(string title) =>
        app.Http.Requests.Where(r => r.Url.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal) && r.Body.Contains($"Series: {title}", StringComparison.Ordinal)).ToList();

    private IEnumerable<StandInHttp.Asked> SyncWorkerAsked(Guid showId) =>
        app.Http.Requests.Where(r => r.Url.Host == "catalog-sync.test"
            && (r.Body.Contains(showId.ToString(), StringComparison.Ordinal) || r.Url.AbsolutePath.Contains(CatalogOverrides.OverrideId(showId, "show-network").ToString(), StringComparison.Ordinal)));

    [Fact]
    public async Task A_draft_is_written_by_the_model_from_the_included_sources_and_kept_without_what_it_wasnt_given()
    {
        var (show, _) = await ShowWithASourceAsync("Quayside");
        // It cites the one source, and a second nobody gave it.
        app.Model = _ => ResearchApp.Wrote("Quayside lets its port town breathe [1]. Critics adored it [2].");

        using var asked = await app.Moderator.PostAsync(Research(show.Id, "/draft"), null, Ct);
        var drafted = await DraftedAsync(show.Id);

        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        Assert.Equal(("Quayside lets its port town breathe [1]. Critics adored it.", null), (drafted.Draft, drafted.DraftProblem));
        var chat = Assert.Single(ChatsAbout("Quayside"));
        using var request = JsonDocument.Parse(chat.Body);
        Assert.Equal(ResearchApp.ModelName, request.RootElement.GetProperty("model").GetString());
        var prompt = request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString();
        Assert.Contains($"<source number=\"1\">\nQuayside, reviewed ({Site}/{show.Id})\n{Review}\n</source>", prompt);
    }

    [Fact]
    public async Task A_draft_the_model_server_refuses_leaves_the_kept_draft_and_says_what_happened()
    {
        var (show, _) = await ShowWithASourceAsync("Mudflats");
        using var kept = await app.Moderator.PutAsJsonAsync(Research(show.Id, "/draft"), new DraftRequest("Written by hand."), Ct);
        app.Model = _ => StandInHttp.Json("""{"error":"model is loading"}""", HttpStatusCode.ServiceUnavailable);

        using var asked = await app.Moderator.PostAsync(Research(show.Id, "/draft"), null, Ct);
        var drafted = await DraftedAsync(show.Id);
        app.Model = null;

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.Accepted), (kept.StatusCode, asked.StatusCode));
        Assert.Equal(("Written by hand.", "The model server answered 503. Write the insight by hand, or try again."), (drafted.Draft, drafted.DraftProblem));
    }

    [Fact]
    public async Task Asking_for_a_draft_while_one_is_being_written_doesnt_start_another()
    {
        var (show, _) = await ShowWithASourceAsync("Tidewater");
        using var release = new ManualResetEventSlim();
        app.Model = _ =>
        {
            release.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
            return ResearchApp.Wrote("Tidewater is slow and sure [1].");
        };

        using var first = await app.Moderator.PostAsync(Research(show.Id, "/draft"), null, Ct);
        var writing = await WorkspaceAsync(show.Id);
        using var second = await app.Moderator.PostAsync(Research(show.Id, "/draft"), null, Ct);
        release.Set();
        var drafted = await DraftedAsync(show.Id);
        app.Model = null;

        Assert.Equal((HttpStatusCode.Accepted, HttpStatusCode.Accepted), (first.StatusCode, second.StatusCode));
        Assert.Equal(app.Time.GetUtcNow().UtcDateTime, writing.DraftingSinceUtc);
        Assert.Equal("Tidewater is slow and sure [1].", drafted.Draft);
        Assert.Single(ChatsAbout("Tidewater"));
    }

    [Fact]
    public async Task There_is_nothing_to_draft_from_without_an_included_source_or_before_any_research()
    {
        var (show, source) = await ShowWithASourceAsync("Saltmarsh");
        var untouched = app.AddShow("Untouched");
        using var leftOut = await app.Moderator.PutAsJsonAsync(Research(show.Id, $"/sources/{source.Id}"), new IncludeRequest(false), Ct);

        using var noSources = await app.Moderator.PostAsync(Research(show.Id, "/draft"), null, Ct);
        using var noResearch = await app.Moderator.PostAsync(Research(untouched.Id, "/draft"), null, Ct);
        using var noResearchToKeep = await app.Moderator.PutAsJsonAsync(Research(untouched.Id, "/draft"), new DraftRequest("Too soon."), Ct);

        Assert.Equal(HttpStatusCode.NoContent, leftOut.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noSources.StatusCode);
        Assert.Equal("Include at least one source to draft from.", await ResearchApp.ErrorAsync(noSources, "sources"));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (noResearch.StatusCode, noResearchToKeep.StatusCode));
        Assert.Null((await WorkspaceAsync(show.Id)).DraftingSinceUtc);
        Assert.Empty(ChatsAbout("Saltmarsh"));
    }

    [Fact]
    public async Task A_moderators_own_draft_is_kept_as_typed_and_an_empty_one_clears_it()
    {
        var (show, _) = await ShowWithASourceAsync("Breakwater");

        using var kept = await app.Moderator.PutAsJsonAsync(Research(show.Id, "/draft"), new DraftRequest("  Half a thought [1]"), Ct);
        var typed = await WorkspaceAsync(show.Id);
        using var cleared = await app.Moderator.PutAsJsonAsync(Research(show.Id, "/draft"), new DraftRequest(""), Ct);
        var empty = await WorkspaceAsync(show.Id);

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (kept.StatusCode, cleared.StatusCode));
        Assert.Equal(("  Half a thought [1]", null), (typed.Draft, empty.Draft));
    }

    [Fact]
    public async Task Saving_applies_the_catalogs_fields_keeps_version_one_and_anyone_can_read_it()
    {
        var (show, source) = await ShowWithASourceAsync("Harbour");

        using var response = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/save"), new SaveRequest("  Harbour lets its port town breathe [1].  ",
        [
            new SavedFact("ended", "2024-11-02", null),
            new SavedFact("network", " Channel Nine ", source.Id),
            new SavedFact("tagline", "   ", null)
        ]), Ct);
        var result = await ResearchApp.ReadAsync<SaveResultDto>(response);
        var read = await ResearchApp.GetAsync<SavedResearchDto>(app.Visitor, $"/api/v1/shows/{show.Id}/research");
        var workspace = await WorkspaceAsync(show.Id);

        var now = app.Time.GetUtcNow().UtcDateTime;
        Assert.Equal((show.Id, 1, "Harbour lets its port town breathe [1].", now, ResearchApp.ModeratorName),
            (result.Saved.ShowId, result.Saved.Version, result.Saved.Insight, result.Saved.SavedAtUtc, result.Saved.SavedBy));
        // In the facts' own order, the blank one dropped, and the network's source by its number.
        Assert.Equal([new SavedFactDto("network", "Network", "text", "Channel Nine", 1), new SavedFactDto("ended", "Ended", "date", "2024-11-02", null)], result.Saved.Facts);
        Assert.Equal([new SavedSource(1, source.Id, SourceKinds.Url, "Harbour, reviewed", $"{Site}/{show.Id}", source.RetrievedAtUtc)], result.Saved.Sources);
        Assert.Equal([new CatalogFieldOutcome("network", "show-network", "applied")], result.Catalog);
        // The one catalog field went to the sync worker under an id that is the same every time.
        var applied = Assert.Single(SyncWorkerAsked(show.Id));
        using var sent = JsonDocument.Parse(applied.Body);
        Assert.Equal((HttpMethod.Post, "/api/v1/overrides", CatalogOverrides.OverrideId(show.Id, "show-network"), show.Id, "show-network", "Channel Nine"),
            (applied.Method, applied.Url.AbsolutePath, sent.RootElement.GetProperty("id").GetGuid(), sent.RootElement.GetProperty("showId").GetGuid(),
                sent.RootElement.GetProperty("field").GetString(), sent.RootElement.GetProperty("value").GetString()));
        Assert.Equal((result.Saved.Version, result.Saved.Insight), (read.Version, read.Insight));
        Assert.Equal(result.Saved.Facts, read.Facts);
        // Back in the workspace: the saved value first with its source, the insight as the draft, one version.
        Assert.Equal(new FactOptionDto("Channel Nine", "saved", source.Id, "Harbour, reviewed"), workspace.Facts.Single(f => f.Key == "network").Options[0]);
        Assert.Equal(("Harbour lets its port town breathe [1].", new VersionDto(1, now, ResearchApp.ModeratorName)), (workspace.Draft, Assert.Single(workspace.Versions)));
        await using var db = app.Context();
        var stored = await db.Saved.AsNoTracking().SingleAsync(s => s.ShowId == show.Id, Ct);
        Assert.Equal((ResearchApp.ModeratorId, 3), (stored.SavedById, stored.SeasonsAtSave));
    }

    [Fact]
    public async Task Saving_again_keeps_a_new_version_and_takes_back_a_catalog_field_no_longer_given()
    {
        var (show, _) = await ShowWithASourceAsync("Estuary");
        using var first = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/save"), new SaveRequest("First take [1].", [new SavedFact("network", "Channel Nine", null)]), Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        app.Time.Advance(TimeSpan.FromHours(1));

        using var second = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/save"), new SaveRequest("Second take [1].", []), Ct);
        var result = await ResearchApp.ReadAsync<SaveResultDto>(second);
        var workspace = await WorkspaceAsync(show.Id);
        var read = await ResearchApp.GetAsync<SavedResearchDto>(app.ClientFor("reader-1"), $"/api/v1/shows/{show.Id}/research");

        Assert.Equal((2, "Second take [1].", 0), (result.Saved.Version, result.Saved.Insight, result.Saved.Facts.Count));
        Assert.Equal([new CatalogFieldOutcome("network", "show-network", "removed")], result.Catalog);
        Assert.Equal([(HttpMethod.Post, "/api/v1/overrides"), (HttpMethod.Delete, $"/api/v1/overrides/{CatalogOverrides.OverrideId(show.Id, "show-network")}")],
            SyncWorkerAsked(show.Id).Select(r => (r.Method, r.Url.AbsolutePath)));
        var now = app.Time.GetUtcNow().UtcDateTime;
        Assert.Equal([new VersionDto(2, now, ResearchApp.ModeratorName), new VersionDto(1, now.AddHours(-1), ResearchApp.ModeratorName)], workspace.Versions);
        Assert.Equal((2, "Second take [1]."), (read.Version, read.Insight));
    }

    public static TheoryData<string, string, string?, string, string> BadSaves() => new()
    {
        { "   ", "ended", "2024-11-02", "insight", "The insight is 1 to 4000 characters." },
        { "It ran and ran [2].", "ended", "2024-11-02", "insight", "The insight cites [2], but 1 sources are included." },
        { "Fine [1].", "ended", "November 2024", "ended", "Ended is a date, yyyy-MM-dd." },
        { "Fine [1].", "episodes", "many", "episodes", "Episodes is a whole number." },
        { "Fine [1].", "imdb", "tt0903747", "imdb", "IMDb is a web address." },
        { "Fine [1].", "shoe-size", "44", "shoe-size", "Unknown fact \"shoe-size\"." },
    };

    [Theory]
    [MemberData(nameof(BadSaves))]
    public async Task A_save_with_a_bad_insight_or_fact_is_refused_with_why_and_nothing_is_kept_or_sent(
        string insight, string factKey, string? factValue, string field, string why)
    {
        var (show, _) = await ShowWithASourceAsync("Shoal");

        using var response = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/save"),
            new SaveRequest(insight, [new SavedFact(factKey, factValue!, null), new SavedFact("network", "Channel Nine", null)]), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(why, await ResearchApp.ErrorAsync(response, field));
        Assert.Empty(SyncWorkerAsked(show.Id));
        await using var db = app.Context();
        Assert.False(await db.Saved.AnyAsync(s => s.ShowId == show.Id, Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Visitor.GetAsync($"/api/v1/shows/{show.Id}/research", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_fact_given_twice_or_credited_to_a_source_that_isnt_included_is_refused()
    {
        var (show, source) = await ShowWithASourceAsync("Sandbar");
        var (_, elsewhere) = await ShowWithASourceAsync("Elsewhere");

        using var twice = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/save"),
            new SaveRequest("Fine [1].", [new SavedFact("tagline", "One", source.Id), new SavedFact("tagline", "Two", null)]), Ct);
        using var anothersSource = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/save"),
            new SaveRequest("Fine [1].", [new SavedFact("tagline", "One", elsewhere.Id)]), Ct);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (twice.StatusCode, anothersSource.StatusCode));
        Assert.Equal("Give each fact once.", await ResearchApp.ErrorAsync(twice, "tagline"));
        Assert.Equal("That source isn't included.", await ResearchApp.ErrorAsync(anothersSource, "tagline"));
        await using var db = app.Context();
        Assert.False(await db.Saved.AnyAsync(s => s.ShowId == show.Id, Ct));
    }

    [Fact]
    public async Task When_the_catalog_refuses_a_field_or_cant_be_reached_nothing_is_saved()
    {
        var (show, _) = await ShowWithASourceAsync("Undertow");
        var save = new SaveRequest("Fine [1].", [new SavedFact("network", "Channel Nine", null)]);

        app.SyncWorker = _ => StandInHttp.Page("No such network", "text/plain", HttpStatusCode.BadRequest);
        using var refused = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/save"), save, Ct);
        app.SyncWorker = _ => throw new HttpRequestException("Connection refused");
        using var unreachable = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/save"), save, Ct);
        app.SyncWorker = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        using var gone = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/save"), save, Ct);
        app.SyncWorker = null;

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable),
            (refused.StatusCode, unreachable.StatusCode, gone.StatusCode));
        Assert.Equal("The catalog refused the network: No such network. Nothing was saved.", await DetailAsync(refused));
        Assert.Equal("The catalog sync worker didn't answer, so its fields couldn't be applied. Nothing was saved; try again.", await DetailAsync(unreachable));
        Assert.Equal("The show is no longer in the catalog. Nothing was saved.", await DetailAsync(gone));
        await using var db = app.Context();
        Assert.False(await db.Saved.AnyAsync(s => s.ShowId == show.Id, Ct));
    }

    [Fact]
    public async Task The_export_holds_the_versions_the_member_saved_and_nobody_elses()
    {
        var (show, _) = await ShowWithASourceAsync("Longshore");
        using var saved = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/save"), new SaveRequest("Longshore, in a line [1].", []), Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var theirs = await ResearchApp.GetAsync<ResearchExport>(app.Moderator, "/api/v1/me/export");
        var mine = await ResearchApp.GetAsync<ResearchExport>(app.ClientFor("reader-2"), "/api/v1/me/export");

        Assert.Equal(new ExportedResearchVersion(show.Id, 1, app.Time.GetUtcNow().UtcDateTime, ResearchApp.ModeratorName, "Longshore, in a line [1]."),
            Assert.Single(theirs.SavedVersions, v => v.ShowId == show.Id));
        Assert.Equal((0, 0), (mine.SavedVersions.Count, mine.EpisodeNotes.Count));
    }

    private static async Task<string?> DetailAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return problem.RootElement.GetProperty("detail").GetString();
    }
}
