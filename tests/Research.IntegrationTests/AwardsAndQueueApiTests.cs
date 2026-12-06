using System.Net;
using System.Text.Json;
using Research.API.Apis;
using Research.API.Services;
using Research.Data;
using TvTracker.IntegrationEvents;

namespace Research.IntegrationTests;

/// <summary>
/// The awards shelf over HTTP: the most-awarded shows, what one show has won, and a moderator's checked wording in
/// place of Wikidata's.
/// </summary>
public sealed class AwardsApiTests(ResearchApp app) : IClassFixture<ResearchApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Guid> AwardAsync(string title, int wins, string summary)
    {
        var id = Guid.NewGuid();
        await using var db = app.Context();
        db.ShowAwards.Add(new ShowAward
        {
            ShowId = id,
            ShowTitle = title,
            PosterUrl = $"https://img.test/{title}.jpg",
            Wins = wins,
            Summary = summary,
            WikidataUrl = $"https://www.wikidata.org/wiki/{title}",
            CheckedAtUtc = ResearchApp.Now.UtcDateTime
        });
        await db.SaveChangesAsync(Ct);
        return id;
    }

    private async Task SaveResearchAsync(Guid showId, string title, int version, params SavedFact[] facts)
    {
        await using var db = app.Context();
        if (await db.Dossiers.FindAsync([showId], Ct) is null)
        {
            db.Dossiers.Add(new Dossier { ShowId = showId, ShowTitle = title, UpdatedAtUtc = ResearchApp.Now.UtcDateTime });
        }
        db.Saved.Add(new SavedResearch
        {
            Id = Guid.NewGuid(),
            ShowId = showId,
            Version = version,
            Insight = "A drama about a port town.",
            Facts = JsonSerializer.Serialize(facts, JsonSerializerOptions.Web),
            Sources = "[]",
            SavedAtUtc = ResearchApp.Now.UtcDateTime,
            SavedByName = ResearchApp.ModeratorName
        });
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task The_shelf_lists_the_most_awarded_first_and_no_more_than_asked_for()
    {
        var orchard = await AwardAsync("Orchard", 900, "Primetime Emmy Award × 900");
        var ledger = await AwardAsync("Ledger", 800, "Golden Globe Award × 800");
        var harbour = await AwardAsync("Harbour", 800, "BAFTA TV Award × 800");

        var top = await ResearchApp.GetAsync<List<AwardedShowDto>>(app.Visitor, "/api/v1/awards?limit=3");
        var one = await ResearchApp.GetAsync<List<AwardedShowDto>>(app.Visitor, "/api/v1/awards?limit=0");

        // Wins first, then title.
        Assert.Equal([orchard, harbour, ledger], top.Select(a => a.ShowId));
        Assert.Equal(new AwardedShowDto(orchard, "Orchard", "https://img.test/Orchard.jpg", 900, "Primetime Emmy Award × 900", false, "https://www.wikidata.org/wiki/Orchard"), top[0]);
        Assert.Equal([orchard], one.Select(a => a.ShowId));
    }

    [Fact]
    public async Task A_moderators_checked_awards_replace_wikidatas_wording_from_the_latest_save()
    {
        var show = await AwardAsync("Quarry", 3, "Peabody Award × 3");
        await SaveResearchAsync(show, "Quarry", 1, new SavedFact("awards", "Two Peabodys, checked.", null));
        await SaveResearchAsync(show, "Quarry", 2, new SavedFact("network", "Channel 9", null), new SavedFact("awards", "Three Peabody Awards (2021 to 2023).", null));

        var award = await ResearchApp.GetAsync<AwardedShowDto>(app.Visitor, $"/api/v1/shows/{show}/awards");
        var listed = (await ResearchApp.GetAsync<List<AwardedShowDto>>(app.Visitor, "/api/v1/awards?limit=100")).Single(a => a.ShowId == show);

        Assert.Equal(new AwardedShowDto(show, "Quarry", "https://img.test/Quarry.jpg", 3, "Three Peabody Awards (2021 to 2023).", true, null), award);
        Assert.Equal(award, listed);
    }

    [Fact]
    public async Task A_researched_show_outside_the_popular_ones_shows_its_checked_awards_alone()
    {
        var researched = Guid.NewGuid();
        await SaveResearchAsync(researched, "Tideline", 1, new SavedFact("awards", "A Rose d'Or.", null));
        var noAwardsFact = Guid.NewGuid();
        await SaveResearchAsync(noAwardsFact, "Saltmarsh", 1, new SavedFact("network", "Channel 9", null));

        var award = await ResearchApp.GetAsync<AwardedShowDto>(app.Visitor, $"/api/v1/shows/{researched}/awards");
        using var none = await app.Visitor.GetAsync($"/api/v1/shows/{noAwardsFact}/awards", Ct);
        using var unknown = await app.Visitor.GetAsync($"/api/v1/shows/{Guid.NewGuid()}/awards", Ct);

        Assert.Equal(new AwardedShowDto(researched, "Tideline", null, null, "A Rose d'Or.", true, null), award);
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (none.StatusCode, unknown.StatusCode));
    }
}

/// <summary>
/// The research queue over HTTP: what a moderator is told to research next, from the catalog's popular shows, the
/// daily Wikidata check and what's already saved.
/// </summary>
public sealed class ResearchQueueApiTests(ResearchApp app) : IClassFixture<ResearchApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CatalogShowFacts Facts(Guid id, string title) =>
        new(id, title, null, "tvmaze", "1", "Channel 9", new DateOnly(2020, 3, 1), ShowStatus.Airing, 50, 22);

    [Fact]
    public async Task The_queue_lists_what_is_unresearched_what_wikidata_disputes_and_what_is_due_a_refresh()
    {
        var now = ResearchApp.Now.UtcDateTime;
        // Harbour has four seasons now; its research was saved at three, and long ago.
        var harbour = app.AddShow("Harbour") with { Seasons = [new(1, 8), new(2, 8), new(3, 6), new(4, 6), new(0, 2)] };
        app.Shows[harbour.Id] = harbour;
        var (ledger, orchard, quarry, tideline) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        app.Popular = [Facts(harbour.Id, "Harbour"), Facts(ledger, "Ledger"), Facts(orchard, "Orchard"), Facts(quarry, "Quarry"), Facts(tideline, "Tideline")];
        await using (var db = app.Context())
        {
            db.Saved.Add(new SavedResearch
            {
                Id = Guid.NewGuid(),
                ShowId = harbour.Id,
                Version = 2,
                Insight = "A drama.",
                Facts = "[]",
                Sources = "[]",
                SavedAtUtc = now.AddDays(-400),
                SeasonsAtSave = 3,
                SavedByName = ResearchApp.ModeratorName
            });
            // Saved yesterday and nothing has changed since: not due.
            db.Saved.Add(new SavedResearch
            {
                Id = Guid.NewGuid(),
                ShowId = tideline,
                Version = 1,
                Insight = "A drama.",
                Facts = "[]",
                Sources = "[]",
                SavedAtUtc = now.AddDays(-1),
                SavedByName = ResearchApp.ModeratorName
            });
            // Ledger: a moderator has started. Orchard: the assistant prepared it, and nobody has touched it since.
            db.Dossiers.Add(new Dossier { ShowId = ledger, ShowTitle = "Ledger", UpdatedAtUtc = now.AddHours(-2) });
            db.Dossiers.Add(new Dossier { ShowId = orchard, ShowTitle = "Orchard", UpdatedAtUtc = now.AddHours(-1), AssistantPreparedAtUtc = now.AddHours(-1) });
            db.CatalogChecks.Add(new CatalogCheck
            {
                ShowId = quarry,
                Field = "premiered",
                ShowTitle = "Quarry",
                CatalogValue = "2020-03-01",
                WikidataValue = "2019-11-02",
                WikidataUrl = "https://www.wikidata.org/wiki/Q7",
                Rank = 4,
                CheckedAtUtc = now.AddHours(-3)
            });
            db.CatalogChecks.Add(new CatalogCheck
            {
                ShowId = quarry,
                Field = "network",
                ShowTitle = "Quarry",
                CatalogValue = null,
                WikidataValue = "Channel Nine",
                WikidataUrl = "https://www.wikidata.org/wiki/Q7",
                Rank = 4,
                CheckedAtUtc = now.AddHours(-3)
            });
            db.CatalogChecks.Add(new CatalogCheck
            {
                ShowId = harbour.Id,
                Field = "episodes",
                ShowTitle = "Harbour",
                CatalogValue = "22",
                WikidataValue = "28",
                WikidataUrl = "https://www.wikidata.org/wiki/Q1",
                Rank = 1,
                CheckedAtUtc = now.AddHours(-3)
            });
            await db.SaveChangesAsync(Ct);
        }

        var queue = await ResearchApp.GetAsync<ResearchQueueDto>(app.Moderator, "/api/v1/research/queue");

        Assert.Equal([(ledger, 2, true, false), (orchard, 3, false, true), (quarry, 4, false, false)],
            queue.Unresearched.Select(s => (s.ShowId, s.Rank, s.Started, s.Prepared)));
        Assert.Equal(("Ledger", "Channel 9", 2020), (queue.Unresearched[0].Title, queue.Unresearched[0].Network, queue.Unresearched[0].Year));
        Assert.Equal([(harbour.Id, true), (quarry, false)], queue.Disagreements.Select(d => (d.ShowId, d.Researched)));
        Assert.Equal([new DisagreementDto("network", null, "Channel Nine"), new DisagreementDto("premiered", "2020-03-01", "2019-11-02")], queue.Disagreements[1].Fields);
        Assert.Equal(now.AddHours(-3), queue.CheckedAtUtc);
        var due = Assert.Single(queue.Refresh!);
        Assert.Equal((harbour.Id, "Harbour", 1, 2, false), (due.ShowId, due.Title, due.Rank, due.Version, due.Prepared));
        Assert.Equal([RefreshReasons.NewSeason, RefreshReasons.Wikidata, RefreshReasons.Old], due.Reasons);
    }

    [Fact]
    public async Task The_queue_and_the_assistant_are_for_moderators()
    {
        var member = app.ClientFor("member-1", "Mem Ber");

        using var queue = await member.GetAsync("/api/v1/research/queue", Ct);
        using var run = await member.PostAsync("/api/v1/research/assistant/run", null, Ct);
        using var visitor = await app.Visitor.GetAsync("/api/v1/research/queue", Ct);
        using var started = await app.Moderator.PostAsync("/api/v1/research/assistant/run", null, Ct);
        // Asked again before the first run has started: still accepted, and one run is due.
        using var again = await app.Moderator.PostAsync("/api/v1/research/assistant/run", null, Ct);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.Unauthorized), (queue.StatusCode, run.StatusCode, visitor.StatusCode));
        Assert.Equal((HttpStatusCode.Accepted, HttpStatusCode.Accepted), (started.StatusCode, again.StatusCode));
    }
}
