using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Research.API.Apis;
using Research.API.Services;
using Research.Data;
using TvTracker;
using TvTracker.Tests;

namespace Research.IntegrationTests;

/// <summary>
/// The research workspace over HTTP: what a moderator sees of a show before anything is gathered, what gathering and
/// adding a page put there, and who is let in at all. Each test researches a show of its own.
/// </summary>
public sealed class ResearchWorkspaceApiTests(ResearchApp app) : IClassFixture<ResearchApp>
{
    /// <summary>
    /// A public address written as its number, so adding it asks no name server.
    /// </summary>
    private const string Site = "https://93.184.216.34";

    private const string Review = "Harbour is the rare crime drama that lets its port town breathe between the bodies.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Research(Guid showId, string rest = "") => $"/api/v1/research/{showId}{rest}";

    private Task<WorkspaceDto> WorkspaceAsync(Guid showId) => ResearchApp.GetAsync<WorkspaceDto>(app.Moderator, Research(showId));

    private static HttpResponseMessage ReviewPage(string title = "Harbour, reviewed") => StandInHttp.Page($"""
        <html><head><title>{title}</title></head><body><nav>Home</nav><article><p>{Review}</p></article></body></html>
        """);

    /// <summary>
    /// Wikidata has the show as Q42, on "Channel Nine", with an English article; Wikipedia has that article.
    /// </summary>
    private void WikimediaKnowsTheShow()
    {
        app.Wikidata = _ => StandInHttp.Json("""
            {"results":{"bindings":[{
              "item":{"value":"http://www.wikidata.org/entity/Q42"},
              "article":{"value":"https://en.wikipedia.org/wiki/Harbour_(TV_series)"},
              "start":{"value":"2020-03-01T00:00:00Z"},
              "seasons":{"value":"3"},
              "networks":{"value":"Channel Nine"}
            }]}}
            """);
        app.Wikipedia = asked => Uri.UnescapeDataString(asked.Url.AbsolutePath) == "/api/rest_v1/page/summary/Harbour_(TV_series)"
            ? StandInHttp.Json("""
                {"title":"Harbour (TV series)","description":"British television series","extract":"Harbour is a British crime drama.",
                 "content_urls":{"desktop":{"page":"https://en.wikipedia.org/wiki/Harbour_(TV_series)"}}}
                """)
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private void WikimediaKnowsNothing() => (app.Wikidata, app.Wikipedia) = (null, null);

    [Fact]
    public async Task A_show_nobody_has_researched_opens_with_the_catalogs_facts_and_nothing_else()
    {
        var show = app.AddShow("Harbour");

        var workspace = await WorkspaceAsync(show.Id);

        Assert.Equal((show.Id, "Harbour", null, null, null), (workspace.ShowId, workspace.Title, workspace.GatheredAtUtc, workspace.Draft, workspace.Saved));
        Assert.Equal((0, 0, 0), (workspace.Sources.Count, workspace.Versions.Count, workspace.Notes.Count));
        Assert.Equal((ResearchApp.ModelName, false), (workspace.Model, workspace.TmdbConfigured));
        Assert.Equal(ResearchFacts.All.Select(f => f.Key), workspace.Facts.Select(f => f.Key));
        Assert.Equal(new Dictionary<string, string?>
        {
            ["summary"] = "Harbour is a drama about a port town.",
            ["network"] = "Channel 9",
            ["premiered"] = "2020-03-01",
            ["creators"] = "Ada Wren",
            ["seasons"] = "3"
        }, workspace.Facts.Where(f => f.Catalog is not null).ToDictionary(f => f.Key, f => f.Catalog));
        Assert.Equal([new FactOptionDto("Channel 9", "catalog", null, null)], workspace.Facts.Single(f => f.Key == "network").Options);
        // Looking isn't researching: nothing is kept for the show yet.
        await using var db = app.Context();
        Assert.False(await db.Dossiers.AnyAsync(d => d.ShowId == show.Id, Ct));
    }

    [Fact]
    public async Task Research_is_for_moderators_a_member_who_isnt_one_finds_nothing_there()
    {
        var show = app.AddShow("Harbour");
        var member = app.ClientFor("member-1", "Mem Ber");

        using var list = await member.GetAsync("/api/v1/research", Ct);
        using var workspace = await member.GetAsync(Research(show.Id), Ct);
        using var gather = await member.PostAsync(Research(show.Id, "/gather"), null, Ct);
        using var source = await member.PostAsJsonAsync(Research(show.Id, "/sources"), new AddSourceRequest($"{Site}/review"), Ct);
        using var draft = await member.PostAsync(Research(show.Id, "/draft"), null, Ct);
        using var keep = await member.PutAsJsonAsync(Research(show.Id, "/draft"), new DraftRequest("Mine now."), Ct);
        using var save = await member.PostAsJsonAsync(Research(show.Id, "/save"), new SaveRequest("An insight.", []), Ct);
        using var queue = await member.GetAsync("/api/v1/research/queue", Ct);

        Assert.All(new[] { list, workspace, gather, source, draft, keep, save, queue }, r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        // And nothing outside was asked on their behalf, nor anything kept.
        Assert.DoesNotContain(app.Http.Requests, r => r.Url.AbsolutePath.Contains(show.Id.ToString(), StringComparison.Ordinal));
        await using var db = app.Context();
        Assert.False(await db.Dossiers.AnyAsync(d => d.ShowId == show.Id, Ct));
    }

    [Fact]
    public async Task A_visitor_is_asked_to_sign_in()
    {
        var show = app.AddShow("Harbour");

        using var list = await app.Visitor.GetAsync("/api/v1/research", Ct);
        using var workspace = await app.Visitor.GetAsync(Research(show.Id), Ct);
        using var save = await app.Visitor.PostAsJsonAsync(Research(show.Id, "/save"), new SaveRequest("An insight.", []), Ct);
        using var export = await app.Visitor.GetAsync("/api/v1/me/export", Ct);
        using var ops = await app.Visitor.GetAsync("/api/v1/ops/stats", Ct);

        Assert.All(new[] { list, workspace, save, export, ops }, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
    }

    [Fact]
    public async Task A_show_the_catalog_doesnt_have_has_no_workspace_even_for_a_moderator()
    {
        var unknown = Guid.NewGuid();

        using var workspace = await app.Moderator.GetAsync(Research(unknown), Ct);
        using var gather = await app.Moderator.PostAsync(Research(unknown, "/gather"), null, Ct);
        using var save = await app.Moderator.PostAsJsonAsync(Research(unknown, "/save"), new SaveRequest("An insight.", []), Ct);

        Assert.All(new[] { workspace, gather, save }, r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
    }

    [Fact]
    public async Task The_ops_numbers_are_for_the_services_own_callers_not_moderators()
    {
        using var ops = await app.Moderator.GetAsync("/api/v1/ops/stats", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, ops.StatusCode);
    }

    [Fact]
    public async Task Gathering_keeps_what_wikidata_and_wikipedia_say_as_numbered_sources_and_offers_their_facts()
    {
        var show = app.AddShow("Harbour");
        WikimediaKnowsTheShow();

        using var response = await app.Moderator.PostAsync(Research(show.Id, "/gather"), null, Ct);
        var gathered = await ResearchApp.ReadAsync<WorkspaceDto>(response);
        WikimediaKnowsNothing();
        var reopened = await WorkspaceAsync(show.Id);

        Assert.Equal(app.Time.GetUtcNow().UtcDateTime, gathered.GatheredAtUtc);
        Assert.Equal(["TMDB is off: set Research:TmdbApiKey to include it."], gathered.Notes);
        Assert.Equal(
            [
                (1, SourceKinds.Wikidata, "https://www.wikidata.org/wiki/Q42", "Wikidata Q42"),
                (2, SourceKinds.Wikipedia, "https://en.wikipedia.org/wiki/Harbour_(TV_series)", "Wikipedia: Harbour (TV series)")
            ],
            gathered.Sources.Select(s => (s.Number ?? 0, s.Kind, s.Url, s.Title)));
        Assert.Equal("British television series. Harbour is a British crime drama.", gathered.Sources[1].Excerpt);
        // The catalog's own value first, then what a source says differently; a source that agrees adds nothing.
        Assert.Equal(
            [new FactOptionDto("Channel 9", "catalog", null, null), new FactOptionDto("Channel Nine", "source", gathered.Sources[0].Id, "Wikidata Q42")],
            gathered.Facts.Single(f => f.Key == "network").Options);
        Assert.Equal([new FactOptionDto("2020-03-01", "catalog", null, null)], gathered.Facts.Single(f => f.Key == "premiered").Options);
        Assert.Equal([new FactOptionDto("https://www.wikidata.org/wiki/Q42", "source", gathered.Sources[0].Id, "Wikidata Q42")],
            gathered.Facts.Single(f => f.Key == "wikidata").Options);
        // Kept, not just shown: the same sources without asking again, and without the notes of the gathering.
        Assert.Equal(gathered.Sources, reopened.Sources);
        Assert.Empty(reopened.Notes);
    }

    [Fact]
    public async Task Gathering_a_show_nobody_outside_knows_says_so_and_keeps_no_sources()
    {
        var show = app.AddShow("Obscura");
        WikimediaKnowsNothing();

        using var response = await app.Moderator.PostAsync(Research(show.Id, "/gather"), null, Ct);
        var gathered = await ResearchApp.ReadAsync<WorkspaceDto>(response);

        Assert.Empty(gathered.Sources);
        Assert.Equal(
            [
                "Wikidata has no item with TVmaze id 4242.",
                "No Wikipedia article found; add its address by hand if there is one.",
                "TMDB is off: set Research:TmdbApiKey to include it."
            ],
            gathered.Notes);
        Assert.Equal(app.Time.GetUtcNow().UtcDateTime, gathered.GatheredAtUtc);
    }

    [Fact]
    public async Task A_page_added_by_its_address_becomes_a_source_numbered_after_the_gathered_ones()
    {
        var show = app.AddShow("Harbour");
        WikimediaKnowsTheShow();
        app.Pages = asked => asked.Url.AbsolutePath == "/harbour-review" ? ReviewPage() : new HttpResponseMessage(HttpStatusCode.NotFound);
        // The page first, so being numbered last isn't just the order they came in.
        using var added = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/sources"), new AddSourceRequest($"{Site}/harbour-review"), Ct);
        var afterPage = await ResearchApp.ReadAsync<WorkspaceDto>(added);

        using var gather = await app.Moderator.PostAsync(Research(show.Id, "/gather"), null, Ct);
        var afterGather = await ResearchApp.ReadAsync<WorkspaceDto>(gather);
        WikimediaKnowsNothing();

        var page = Assert.Single(afterPage.Sources);
        Assert.Equal((1, SourceKinds.Url, $"{Site}/harbour-review", "Harbour, reviewed", Review, true),
            (page.Number ?? 0, page.Kind, page.Url, page.Title, page.Excerpt, page.Included));
        Assert.Equal(app.Time.GetUtcNow().UtcDateTime, page.RetrievedAtUtc);
        Assert.Equal([(1, SourceKinds.Wikidata), (2, SourceKinds.Wikipedia), (3, SourceKinds.Url)], afterGather.Sources.Select(s => (s.Number ?? 0, s.Kind)));
        Assert.Equal(page.Id, afterGather.Sources[2].Id);
    }

    [Fact]
    public async Task Gathering_again_replaces_what_was_gathered_and_keeps_the_pages_added_by_hand()
    {
        var show = app.AddShow("Harbour");
        WikimediaKnowsTheShow();
        app.Pages = _ => ReviewPage();
        using var first = await app.Moderator.PostAsync(Research(show.Id, "/gather"), null, Ct);
        var before = await ResearchApp.ReadAsync<WorkspaceDto>(first);
        using var added = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/sources"), new AddSourceRequest($"{Site}/again"), Ct);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);

        // Wikidata has since lost the show; Wikipedia still has the article under the show's name.
        app.Wikidata = null;
        app.Wikipedia = asked => Uri.UnescapeDataString(asked.Url.AbsolutePath) == "/api/rest_v1/page/summary/Harbour_(TV_series)"
            ? StandInHttp.Json("""
                {"title":"Harbour (TV series)","description":"British television series","extract":"Harbour returned in 2026.",
                 "content_urls":{"desktop":{"page":"https://en.wikipedia.org/wiki/Harbour_(TV_series)"}}}
                """)
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        using var second = await app.Moderator.PostAsync(Research(show.Id, "/gather"), null, Ct);
        var after = await ResearchApp.ReadAsync<WorkspaceDto>(second);
        WikimediaKnowsNothing();

        Assert.Equal([(1, SourceKinds.Wikipedia), (2, SourceKinds.Url)], after.Sources.Select(s => (s.Number ?? 0, s.Kind)));
        Assert.DoesNotContain(after.Sources, s => before.Sources.Any(b => b.Id == s.Id));
        Assert.Equal("British television series. Harbour returned in 2026.", after.Sources[0].Excerpt);
        // Wikidata's "Channel Nine" went with its source.
        Assert.Equal([new FactOptionDto("Channel 9", "catalog", null, null)], after.Facts.Single(f => f.Key == "network").Options);
        await using var db = app.Context();
        Assert.Equal(0, await db.Candidates.CountAsync(c => c.ShowId == show.Id && before.Sources.Select(b => b.Id).Contains(c.SourceId), Ct));
    }

    [Theory]
    [InlineData("not an address", "That isn't a web address.")]
    [InlineData("http://localhost/admin", "That address isn't on the public web.")]
    [InlineData("http://10.0.0.7/wiki", "That address isn't on the public web.")]
    [InlineData("https://93.184.216.34:8443/review", "Only http and https addresses on the standard ports can be added.")]
    [InlineData("https://93.184.216.34/gone", "The page answered 404.")]
    [InlineData("https://93.184.216.34/report.pdf", "Only web pages and plain text can be added (this is application/pdf).")]
    public async Task An_address_that_cant_be_read_as_a_page_is_refused_with_why_and_adds_no_source(string address, string why)
    {
        var show = app.AddShow("Harbour");
        app.Pages = asked => asked.Url.AbsolutePath == "/report.pdf" ? StandInHttp.Page("%PDF-1.7", "application/pdf") : new HttpResponseMessage(HttpStatusCode.NotFound);

        using var response = await app.Moderator.PostAsJsonAsync(Research(show.Id, "/sources"), new AddSourceRequest(address), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(why, await ResearchApp.ErrorAsync(response, "url"));
        await using var db = app.Context();
        Assert.False(await db.Sources.AnyAsync(s => s.ShowId == show.Id, Ct));
    }

    [Fact]
    public async Task A_source_left_out_loses_its_number_and_its_facts_until_it_is_put_back()
    {
        var show = app.AddShow("Harbour");
        WikimediaKnowsTheShow();
        using var gather = await app.Moderator.PostAsync(Research(show.Id, "/gather"), null, Ct);
        var gathered = await ResearchApp.ReadAsync<WorkspaceDto>(gather);
        WikimediaKnowsNothing();
        var wikidata = gathered.Sources[0].Id;

        using var leftOut = await app.Moderator.PutAsJsonAsync(Research(show.Id, $"/sources/{wikidata}"), new IncludeRequest(false), Ct);
        var without = await WorkspaceAsync(show.Id);
        using var putBack = await app.Moderator.PutAsJsonAsync(Research(show.Id, $"/sources/{wikidata}"), new IncludeRequest(true), Ct);
        var with = await WorkspaceAsync(show.Id);

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (leftOut.StatusCode, putBack.StatusCode));
        // Wikipedia moves up to 1; Wikidata is still listed, last and unnumbered.
        Assert.Equal([(1, SourceKinds.Wikipedia, true), (0, SourceKinds.Wikidata, false)], without.Sources.Select(s => (s.Number ?? 0, s.Kind, s.Included)));
        Assert.Equal([new FactOptionDto("Channel 9", "catalog", null, null)], without.Facts.Single(f => f.Key == "network").Options);
        Assert.Equal([(1, SourceKinds.Wikidata), (2, SourceKinds.Wikipedia)], with.Sources.Select(s => (s.Number ?? 0, s.Kind)));
        Assert.Equal(2, with.Facts.Single(f => f.Key == "network").Options.Count);
    }

    [Fact]
    public async Task Removing_a_source_takes_its_facts_with_it_and_only_from_the_show_it_belongs_to()
    {
        var show = app.AddShow("Harbour");
        var other = app.AddShow("Ledger");
        WikimediaKnowsTheShow();
        using var gather = await app.Moderator.PostAsync(Research(show.Id, "/gather"), null, Ct);
        var gathered = await ResearchApp.ReadAsync<WorkspaceDto>(gather);
        WikimediaKnowsNothing();
        var wikidata = gathered.Sources[0].Id;

        using var throughAnotherShow = await app.Moderator.DeleteAsync(Research(other.Id, $"/sources/{wikidata}"), Ct);
        using var includeThroughAnotherShow = await app.Moderator.PutAsJsonAsync(Research(other.Id, $"/sources/{wikidata}"), new IncludeRequest(false), Ct);
        var untouched = await WorkspaceAsync(show.Id);
        using var removed = await app.Moderator.DeleteAsync(Research(show.Id, $"/sources/{wikidata}"), Ct);
        using var again = await app.Moderator.DeleteAsync(Research(show.Id, $"/sources/{wikidata}"), Ct);
        var after = await WorkspaceAsync(show.Id);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (throughAnotherShow.StatusCode, includeThroughAnotherShow.StatusCode));
        Assert.Equal(gathered.Sources, untouched.Sources);
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), (removed.StatusCode, again.StatusCode));
        Assert.Equal([(1, SourceKinds.Wikipedia)], after.Sources.Select(s => (s.Number ?? 0, s.Kind)));
        await using var db = app.Context();
        Assert.False(await db.Candidates.AnyAsync(c => c.SourceId == wikidata, Ct));
    }

    [Fact]
    public async Task The_list_is_the_shows_a_moderator_has_worked_on_latest_first()
    {
        var first = app.AddShow("Alder");
        var second = app.AddShow("Birch");
        var onlyLookedAt = app.AddShow("Cedar");
        app.Pages = _ => ReviewPage();
        using var one = await app.Moderator.PostAsJsonAsync(Research(first.Id, "/sources"), new AddSourceRequest($"{Site}/alder"), Ct);
        app.Time.Advance(TimeSpan.FromMinutes(5));
        var later = app.Time.GetUtcNow().UtcDateTime;
        using var two = await app.Moderator.PostAsJsonAsync(Research(second.Id, "/sources"), new AddSourceRequest($"{Site}/birch"), Ct);
        await WorkspaceAsync(onlyLookedAt.Id);

        var list = await ResearchApp.GetAsync<List<ResearchedShowDto>>(app.Moderator, "/api/v1/research");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (one.StatusCode, two.StatusCode));
        var mine = list.Where(s => s.ShowId == first.Id || s.ShowId == second.Id || s.ShowId == onlyLookedAt.Id).ToList();
        Assert.Equal([new ResearchedShowDto(second.Id, "Birch", null, null, later), new ResearchedShowDto(first.Id, "Alder", null, null, later.AddMinutes(-5))], mine);
    }
}

/// <summary>
/// Research with its flag off: the workspace and the saved research alike aren't there, for anyone.
/// </summary>
public sealed class ResearchFlagOffTests : IClassFixture<ResearchApp>
{
    private readonly ResearchApp app;

    public ResearchFlagOffTests(ResearchApp app)
    {
        this.app = app;
        app.Off.Add(FeatureFlags.Research);
    }

    [Fact]
    public async Task With_the_flag_off_there_is_no_research_for_a_moderator_or_a_reader()
    {
        var show = app.AddShow("Harbour");
        var ct = TestContext.Current.CancellationToken;

        using var list = await app.Moderator.GetAsync("/api/v1/research", ct);
        using var workspace = await app.Moderator.GetAsync($"/api/v1/research/{show.Id}", ct);
        using var queue = await app.Moderator.GetAsync("/api/v1/research/queue", ct);
        using var saved = await app.Visitor.GetAsync($"/api/v1/shows/{show.Id}/research", ct);

        Assert.All(new[] { list, workspace, queue, saved }, r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Empty(app.Http.Requests);
    }
}
