using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Tracking.API.IntegrationEvents;
using Tracking.Data;
using TvTracker.IntegrationEvents;

namespace Tracking.IntegrationTests;

/// <summary>
/// Tracking's copies of shows and episodes, kept by the catalog's events: a show is added or brought up to date, its
/// episodes come in batches, and an event delivered twice changes nothing more.
/// </summary>
public sealed class CatalogCopiesTests(TrackingDatabase database) : IClassFixture<TrackingDatabase>
{
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] Drama = ["Drama"];
    private static readonly string[] Comedy = ["Comedy", "Romance"];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider time = new(Start);
    private readonly Guid showId = Guid.NewGuid();

    private async Task ApplyAsync(Func<CatalogEventHandlers, Task> handle)
    {
        await using var db = database.Context();
        await handle(new CatalogEventHandlers(db, time));
    }

    private async Task<ShowCopy?> ShowAsync()
    {
        await using var db = database.Context();
        return await db.Shows.AsNoTracking().SingleOrDefaultAsync(s => s.ShowId == showId, Ct);
    }

    private async Task<List<EpisodeCopy>> EpisodesAsync()
    {
        await using var db = database.Context();
        return await db.Episodes.AsNoTracking().Where(e => e.ShowId == showId).OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber).ToListAsync(Ct);
    }

    private ShowAddedIntegrationEvent Added(string title = "Harbour Lights") =>
        new(showId, title, "poster.jpg", ShowStatus.Airing, Drama, [], [], [], 50);

    [Fact]
    public async Task A_show_added_is_copied_with_the_time_it_was()
    {
        await ApplyAsync(h => h.HandleAsync(Added(), Ct));

        var show = await ShowAsync();
        Assert.Equal(("Harbour Lights", "poster.jpg", ShowStatus.Airing, Start.UtcDateTime), (show!.Title, show.PosterUrl, show.Status, show.UpdatedAtUtc));
        Assert.Equal(Drama, show.Genres);
    }

    [Fact]
    public async Task An_update_changes_the_copy_and_makes_one_where_the_show_was_missed()
    {
        var update = new ShowUpdatedIntegrationEvent(showId, "Harbour Lights (2026)", null, ShowStatus.Ended, Comedy, [], [], [], 50);

        // Never added here: the update is enough.
        await ApplyAsync(h => h.HandleAsync(update, Ct));
        var made = await ShowAsync();
        Assert.Equal(("Harbour Lights (2026)", null, ShowStatus.Ended), (made!.Title, made.PosterUrl, made.Status));

        time.Advance(TimeSpan.FromHours(1));
        await ApplyAsync(h => h.HandleAsync(update with { Id = Guid.NewGuid(), Title = "Harbour Nights", PosterUrl = "new.jpg" }, Ct));

        var changed = await ShowAsync();
        Assert.Equal(("Harbour Nights", "new.jpg", Start.AddHours(1).UtcDateTime), (changed!.Title, changed.PosterUrl, changed.UpdatedAtUtc));
        Assert.Equal(Comedy, changed.Genres);
    }

    [Fact]
    public async Task A_status_change_is_kept_for_a_show_we_have_and_ignored_for_one_we_dont()
    {
        var ended = new ShowStatusChangedIntegrationEvent(showId, "Harbour Lights", ShowStatus.Airing, ShowStatus.Ended);

        await ApplyAsync(h => h.HandleAsync(ended, Ct));
        Assert.Null(await ShowAsync());

        await ApplyAsync(h => h.HandleAsync(Added(), Ct));
        time.Advance(TimeSpan.FromMinutes(5));
        await ApplyAsync(h => h.HandleAsync(ended with { Id = Guid.NewGuid() }, Ct));

        var show = await ShowAsync();
        Assert.Equal((ShowStatus.Ended, Start.AddMinutes(5).UtcDateTime), (show!.Status, show.UpdatedAtUtc));
    }

    [Fact]
    public async Task Episodes_are_added_then_changed_in_place()
    {
        var (pilot, second) = (Guid.NewGuid(), Guid.NewGuid());
        await ApplyAsync(h => h.HandleAsync(Added(), Ct));
        await ApplyAsync(h => h.HandleAsync(new EpisodesScheduledIntegrationEvent(showId, "Harbour Lights",
        [
            new ScheduledEpisode(pilot, 1, 1, "Pilot", Start, 45),
            new ScheduledEpisode(second, 1, 2, "TBA", null, null)
        ]), Ct));

        // The second gets its title, time and length; the pilot is as it was.
        await ApplyAsync(h => h.HandleAsync(new EpisodesScheduledIntegrationEvent(showId, "Harbour Lights",
            [new ScheduledEpisode(second, 1, 2, "Low Tide", Start.AddDays(7), 50)]), Ct));

        var episodes = await EpisodesAsync();
        Assert.Equal(2, episodes.Count);
        Assert.Equal((pilot, "Pilot", (DateTimeOffset?)Start, (int?)45), (episodes[0].EpisodeId, episodes[0].Title, episodes[0].AirsAtUtc, episodes[0].RuntimeMinutes));
        Assert.Equal((second, "Low Tide", (DateTimeOffset?)Start.AddDays(7), (int?)50), (episodes[1].EpisodeId, episodes[1].Title, episodes[1].AirsAtUtc, episodes[1].RuntimeMinutes));
    }

    [Fact]
    public async Task Episodes_that_arrive_before_their_show_bring_a_copy_of_it_by_title()
    {
        await ApplyAsync(h => h.HandleAsync(new EpisodesScheduledIntegrationEvent(showId, "Harbour Lights",
            [new ScheduledEpisode(Guid.NewGuid(), 1, 1, "Pilot", Start, 45)]), Ct));

        Assert.Equal("Harbour Lights", (await ShowAsync())!.Title);
        Assert.Single(await EpisodesAsync());

        // The show's own event then fills in the rest.
        await ApplyAsync(h => h.HandleAsync(Added(), Ct));
        Assert.Equal("poster.jpg", (await ShowAsync())!.PosterUrl);
    }

    [Fact]
    public async Task The_same_episode_twice_in_one_batch_is_one_row_with_the_later_details()
    {
        var episode = Guid.NewGuid();

        await ApplyAsync(h => h.HandleAsync(new EpisodesScheduledIntegrationEvent(showId, "Harbour Lights",
        [
            new ScheduledEpisode(episode, 1, 1, "TBA", null, null),
            new ScheduledEpisode(episode, 1, 1, "Pilot", Start, 45)
        ]), Ct));

        Assert.Equal("Pilot", Assert.Single(await EpisodesAsync()).Title);
    }

    [Fact]
    public async Task The_old_one_episode_event_still_applies()
    {
        var episode = Guid.NewGuid();

        await ApplyAsync(h => h.HandleAsync(new EpisodeScheduledIntegrationEvent(showId, "Harbour Lights", episode, 2, 3, "Storm Warning", Start, 42), Ct));

        var copy = Assert.Single(await EpisodesAsync());
        Assert.Equal((episode, 2, 3, "Storm Warning", (int?)42), (copy.EpisodeId, copy.SeasonNumber, copy.EpisodeNumber, copy.Title, copy.RuntimeMinutes));
        Assert.Equal("Harbour Lights", (await ShowAsync())!.Title);
    }

    [Fact]
    public async Task An_event_delivered_again_changes_nothing_more()
    {
        var added = Added();
        await ApplyAsync(h => h.HandleAsync(added, Ct));
        await ApplyAsync(h => h.HandleAsync(new ShowUpdatedIntegrationEvent(showId, "Harbour Nights", null, ShowStatus.Airing, Drama, [], [], [], 50), Ct));

        // The older "added", delivered a second time, doesn't put the old title back.
        time.Advance(TimeSpan.FromHours(1));
        await ApplyAsync(h => h.HandleAsync(added, Ct));

        var show = await ShowAsync();
        Assert.Equal(("Harbour Nights", Start.UtcDateTime), (show!.Title, show.UpdatedAtUtc));
    }
}
