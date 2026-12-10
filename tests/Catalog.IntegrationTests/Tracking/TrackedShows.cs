using Microsoft.EntityFrameworkCore;
using Catalog.Data;
using TvTracker.IntegrationEvents;

namespace Catalog.IntegrationTests;

/// <summary>
/// The two shows the endpoint tests track, in the catalog: a drama still airing (three episodes
/// of season 1 and one of season 2 aired, one of season 2 three days off, and a special) and a comedy that has ended
/// (two episodes, both aired). Times are around <see cref="TrackingApp.Now"/>.
/// </summary>
public static class TrackedShows
{
    public static readonly Guid Harbour = Guid.NewGuid(), Bakery = Guid.NewGuid();

    /// <summary>
    /// The drama's episodes in watch order: season 1's three, then season 2's aired one and its unaired one.
    /// </summary>
    public static readonly Guid[] HarbourEpisodes = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

    public static readonly Guid HarbourSpecial = Guid.NewGuid();

    public static readonly Guid[] BakeryEpisodes = [Guid.NewGuid(), Guid.NewGuid()];

    public static Guid Unaired => HarbourEpisodes[4];

    /// <summary>
    /// Adds the shows to the class's database, once.
    /// </summary>
    public static async Task SeedAsync(TrackingApp app)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = app.Context();
        if (await db.Shows.AnyAsync(ct))
        {
            return;
        }

        var now = TrackingApp.Now;
        db.Shows.AddRange(
            new Show { Id = Harbour, Source = "test", ExternalId = "harbour", Title = "Harbour Lights", Status = ShowStatus.Airing, Genres = ["Drama", "Mystery"], PosterUrl = "https://img.test/harbour.jpg" },
            new Show { Id = Bakery, Source = "test", ExternalId = "bakery", Title = "Night Bakery", Status = ShowStatus.Ended, Genres = ["Comedy"] });
        db.Episodes.AddRange(
            Episode(HarbourEpisodes[0], Harbour, 1, 1, "Low Tide", now.AddDays(-400), 45),
            Episode(HarbourEpisodes[1], Harbour, 1, 2, "The Ferry", now.AddDays(-393), 45),
            Episode(HarbourEpisodes[2], Harbour, 1, 3, "Storm Warning", now.AddDays(-386), 50),
            Episode(HarbourEpisodes[3], Harbour, 2, 1, "Back to Port", now.AddDays(-4), null),
            Episode(HarbourEpisodes[4], Harbour, 2, 2, "Fog", now.AddDays(3), 45),
            Episode(HarbourSpecial, Harbour, 0, 1, "Behind the Scenes", now.AddDays(-380), 20),
            Episode(BakeryEpisodes[0], Bakery, 1, 1, "First Batch", now.AddDays(-900), 30),
            Episode(BakeryEpisodes[1], Bakery, 1, 2, "Last Orders", now.AddDays(-893), 30));
        await db.SaveChangesAsync(ct);
    }

    private static Episode Episode(Guid id, Guid showId, int season, int number, string title, DateTimeOffset airs, int? minutes) =>
        new() { Id = id, ShowId = showId, ExternalId = id.ToString("N"), SeasonNumber = season, EpisodeNumber = number, Title = title, AirsAtUtc = airs, RuntimeMinutes = minutes };
}
