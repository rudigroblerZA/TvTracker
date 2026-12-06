using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Research.API.Apis;
using TvTracker.IntegrationEvents;

namespace Research.IntegrationTests;

/// <summary>
/// Episode notes over HTTP: a moderator marks an episode essential or skippable, with why and where it comes from, and
/// every change sends the show's whole list on. Each test notes a show of its own.
/// </summary>
public sealed class EpisodeNotesApiTests(ResearchApp app) : IClassFixture<ResearchApp>
{
    private const string Source = "https://example.org/filler-guide";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Notes(Guid showId, Guid? episodeId = null) =>
        $"/api/v1/research/{showId}/episode-notes{(episodeId is { } id ? $"/{id}" : "")}";

    private Task<HttpResponseMessage> PutAsync(Guid showId, Guid episodeId, string mark, string reason = "A recap of the season so far.", string source = Source) =>
        app.Moderator.PutAsJsonAsync(Notes(showId, episodeId), new EpisodeNoteRequest(mark, reason, source), Ct);

    private EpisodeNotesChangedIntegrationEvent LastSentFor(Guid showId) =>
        app.Bus.Of<EpisodeNotesChangedIntegrationEvent>().Last(e => e.ShowId == showId);

    [Fact]
    public async Task A_note_is_kept_with_who_wrote_it_and_listed_in_episode_order()
    {
        var show = app.AddShow("Harbour");
        var late = app.AddEpisode(show, 2, 1);
        var early = app.AddEpisode(show, 1, 4);

        using var first = await PutAsync(show.Id, late.Id, EpisodeMarks.Essential, "  The storm everything after turns on.  ");
        using var second = await PutAsync(show.Id, early.Id, EpisodeMarks.Skippable);

        var note = await ResearchApp.ReadAsync<EpisodeNoteDto>(first);
        Assert.Equal((late.Id, 2, 1, EpisodeMarks.Essential, "The storm everything after turns on.", Source, ResearchApp.Now.UtcDateTime, ResearchApp.ModeratorName),
            (note.EpisodeId, note.SeasonNumber, note.EpisodeNumber, note.Mark, note.Reason, note.SourceUrl, note.NotedAtUtc, note.NotedBy));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var listed = await ResearchApp.GetAsync<List<EpisodeNoteDto>>(app.Moderator, Notes(show.Id));
        Assert.Equal([early.Id, late.Id], listed.Select(n => n.EpisodeId));
        await using var db = app.Context();
        Assert.Equal(ResearchApp.ModeratorId, (await db.EpisodeNotes.SingleAsync(n => n.EpisodeId == late.Id, Ct)).NotedById);
    }

    [Fact]
    public async Task Every_change_sends_the_shows_whole_list_as_it_is_after_it()
    {
        var show = app.AddShow("Ledger");
        var one = app.AddEpisode(show, 1, 1);
        var two = app.AddEpisode(show, 1, 2);

        using var noted = await PutAsync(show.Id, one.Id, EpisodeMarks.Essential);
        Assert.Equal([(one.Id, EpisodeMarks.Essential)], LastSentFor(show.Id).Notes.Select(n => (n.EpisodeId, n.Mark)));

        using var another = await PutAsync(show.Id, two.Id, EpisodeMarks.Skippable);
        Assert.Equal(new HashSet<Guid> { one.Id, two.Id }, LastSentFor(show.Id).Notes.Select(n => n.EpisodeId).ToHashSet());

        // Noting the same episode again changes its note rather than adding one.
        using var changed = await PutAsync(show.Id, one.Id, EpisodeMarks.Skippable, "On second thoughts, a clip show.");
        var sent = LastSentFor(show.Id);
        Assert.Equal(2, sent.Notes.Count);
        Assert.Equal((EpisodeMarks.Skippable, "On second thoughts, a clip show."), sent.Notes.Where(n => n.EpisodeId == one.Id).Select(n => (n.Mark, n.Reason)).Single());

        using var removed = await app.Moderator.DeleteAsync(Notes(show.Id, one.Id), Ct);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal([two.Id], LastSentFor(show.Id).Notes.Select(n => n.EpisodeId));
        Assert.Equal([two.Id], (await ResearchApp.GetAsync<List<EpisodeNoteDto>>(app.Moderator, Notes(show.Id))).Select(n => n.EpisodeId));
    }

    [Fact]
    public async Task A_note_without_a_mark_a_reason_or_a_source_is_turned_down_with_each_problem()
    {
        var show = app.AddShow("Orchard");
        var episode = app.AddEpisode(show, 1, 1);

        using var response = await PutAsync(show.Id, episode.Id, "great", "ok", "ftp://example.org/guide");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Use essential or skippable.", await ResearchApp.ErrorAsync(response, "mark"));
        Assert.Equal("Say why in 3 to 280 characters.", await ResearchApp.ErrorAsync(response, "reason"));
        Assert.Equal("Give the address of the page it comes from (http or https).", await ResearchApp.ErrorAsync(response, "sourceUrl"));
        Assert.Empty(await ResearchApp.GetAsync<List<EpisodeNoteDto>>(app.Moderator, Notes(show.Id)));
    }

    [Fact]
    public async Task An_episode_the_catalog_doesnt_have_or_has_under_another_show_cant_be_noted()
    {
        var show = app.AddShow("Quarry");
        var other = app.AddShow("Harbour");
        var elsewhere = app.AddEpisode(other, 1, 1);

        using var unknown = await PutAsync(show.Id, Guid.NewGuid(), EpisodeMarks.Essential);
        using var anotherShows = await PutAsync(show.Id, elsewhere.Id, EpisodeMarks.Essential);
        using var neverNoted = await app.Moderator.DeleteAsync(Notes(show.Id, elsewhere.Id), Ct);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound),
            (unknown.StatusCode, anotherShows.StatusCode, neverNoted.StatusCode));
        Assert.DoesNotContain(app.Bus.Of<EpisodeNotesChangedIntegrationEvent>(), e => e.ShowId == show.Id);
    }

    [Fact]
    public async Task Notes_are_for_moderators_a_member_finds_nothing_there_and_a_visitor_is_asked_to_sign_in()
    {
        var show = app.AddShow("Harbour");
        var episode = app.AddEpisode(show, 1, 1);
        using var noted = await PutAsync(show.Id, episode.Id, EpisodeMarks.Essential);
        var member = app.ClientFor("member-1", "Mem Ber");

        using var list = await member.GetAsync(Notes(show.Id), Ct);
        using var put = await member.PutAsJsonAsync(Notes(show.Id, episode.Id), new EpisodeNoteRequest(EpisodeMarks.Skippable, "Not for me.", Source), Ct);
        using var delete = await member.DeleteAsync(Notes(show.Id, episode.Id), Ct);
        using var visitor = await app.Visitor.GetAsync(Notes(show.Id), Ct);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.Unauthorized),
            (list.StatusCode, put.StatusCode, delete.StatusCode, visitor.StatusCode));
        Assert.Equal(EpisodeMarks.Essential, (await ResearchApp.GetAsync<List<EpisodeNoteDto>>(app.Moderator, Notes(show.Id))).Single().Mark);
    }
}

/// <summary>
/// Episode notes with their flag off: not there, even for a moderator.
/// </summary>
public sealed class EpisodeNotesOffTests(ResearchApp app) : IClassFixture<ResearchApp>
{
    [Fact]
    public async Task With_the_flag_off_the_notes_arent_there()
    {
        app.Off.Add(TvTracker.FeatureFlags.EpisodeNotes);
        app.Off.Add(TvTracker.FeatureFlags.ResearchAssistant);
        app.Off.Add(TvTracker.FeatureFlags.AwardsShelf);
        var show = app.AddShow("Harbour");

        using var notes = await app.Moderator.GetAsync($"/api/v1/research/{show.Id}/episode-notes", TestContext.Current.CancellationToken);
        using var run = await app.Moderator.PostAsync("/api/v1/research/assistant/run", null, TestContext.Current.CancellationToken);
        using var awards = await app.Visitor.GetAsync("/api/v1/awards", TestContext.Current.CancellationToken);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound), (notes.StatusCode, run.StatusCode, awards.StatusCode));
    }
}
