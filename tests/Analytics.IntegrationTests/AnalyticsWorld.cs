using Analytics.Data;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Analytics.IntegrationTests;

/// <summary>
/// <see cref="AnalyticsApp"/> with a small catalog and two members' history in it, seeded once for a test class:
/// <list type="bullet">
/// <item><b>Harbour</b> (airing, Netflix): four weekly episodes of 50 minutes aired, the last a week ago, and the fifth a
/// week after <see cref="AnalyticsApp.Now"/>.</item>
/// <item><b>Ledger</b> (ended, HBO): three hour-long episodes.</item>
/// <item><b>Orchard</b> (renewed, Apple TV+): two half-hours aired, season 2 premiering on 1 July.</item>
/// <item><b>Quarry</b> (ended, no network): six half-hours.</item>
/// <item><b><see cref="Ana"/></b> (on Plus): watched Harbour's four episodes on the four days up to today, follows
/// Harbour, Orchard and Quarry, gave Ledger five stars and Orchard two, and pays for Netflix.</item>
/// <item><b><see cref="Ben"/></b> (on Free): watched Ledger's first episode two weeks ago, follows Ledger and gave
/// Harbour four stars.</item>
/// </list>
/// A test that writes uses a member of its own.
/// </summary>
public sealed class AnalyticsWorld(PostgresServer server) : IAsyncLifetime
{
    public const string Ana = "ana";
    public const string Ben = "ben";

    public static readonly Guid Harbour = Guid.NewGuid();
    public static readonly Guid Ledger = Guid.NewGuid();
    public static readonly Guid Orchard = Guid.NewGuid();
    public static readonly Guid Quarry = Guid.NewGuid();

    /// <summary>
    /// Harbour's fifth episode, the one still to air.
    /// </summary>
    public static readonly DateTimeOffset HarbourNext = Utc(2026, 6, 22);

    public static readonly DateTimeOffset OrchardSeasonTwo = Utc(2026, 7, 1);

    public AnalyticsApp App { get; } = new(server);

    public async ValueTask InitializeAsync()
    {
        await App.InitializeAsync();
        await using var db = App.Context();

        db.Shows.AddRange(
            new ShowCopy { ShowId = Harbour, Title = "Harbour", Status = ShowStatus.Airing, Network = "Netflix", Genres = ["Crime"], Popularity = 80 },
            new ShowCopy { ShowId = Ledger, Title = "Ledger", Status = ShowStatus.Ended, Network = "HBO", Genres = ["Drama"], Popularity = 60 },
            new ShowCopy { ShowId = Orchard, Title = "Orchard", Status = ShowStatus.Renewed, Network = "Apple TV+", Genres = ["Comedy"], Popularity = 40 },
            new ShowCopy { ShowId = Quarry, Title = "Quarry", Status = ShowStatus.Ended, Genres = ["Crime"], Popularity = 20 });

        var harbour = Enumerable.Range(1, 4).Select(n => Episode(Harbour, 1, n, Utc(2026, 5, 18).AddDays(7 * (n - 1)), 50)).ToList();
        harbour.Add(Episode(Harbour, 1, 5, HarbourNext, 50));
        var ledger = Enumerable.Range(1, 3).Select(n => Episode(Ledger, 1, n, Utc(2025, 3, 1).AddDays(7 * (n - 1)), 60)).ToList();
        db.Episodes.AddRange(harbour);
        db.Episodes.AddRange(ledger);
        db.Episodes.AddRange(Enumerable.Range(1, 2).Select(n => Episode(Orchard, 1, n, Utc(2026, 1, 5).AddDays(7 * (n - 1)), 30)));
        db.Episodes.Add(Episode(Orchard, 2, 1, OrchardSeasonTwo, 30));
        db.Episodes.AddRange(Enumerable.Range(1, 6).Select(n => Episode(Quarry, 1, n, Utc(2024, 2, 1).AddDays(7 * (n - 1)), 30)));

        // One a day, the last of them this morning.
        db.Watches.AddRange(harbour.Take(4).Select((e, i) => Watch(Ana, e, new DateTime(2026, 6, 12 + i, 10, 0, 0, DateTimeKind.Utc))));
        db.Follows.AddRange(new[] { Harbour, Orchard, Quarry }.Select(id => new UserFollow { UserId = Ana, ShowId = id, FollowedAtUtc = Utc(2026, 5, 1).UtcDateTime }));
        db.ShowRatings.Add(new UserShowRating { UserId = Ana, ShowId = Ledger, Stars = 5, RatedAtUtc = Utc(2026, 5, 1).UtcDateTime });
        db.ShowRatings.Add(new UserShowRating { UserId = Ana, ShowId = Orchard, Stars = 2, RatedAtUtc = Utc(2026, 5, 1).UtcDateTime });
        db.UserServices.Add(new UserService { UserId = Ana, ServiceKey = "netflix", AddedAtUtc = Utc(2026, 5, 1).UtcDateTime });
        db.Plans.Add(new TvTracker.Persistence.UserPlanCopy { UserId = Ana, Plan = Plans.Plus, ChangedAtUtc = Utc(2026, 5, 1) });

        db.Watches.Add(Watch(Ben, ledger[0], new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc)));
        db.Follows.Add(new UserFollow { UserId = Ben, ShowId = Ledger, FollowedAtUtc = Utc(2026, 5, 1).UtcDateTime });
        db.ShowRatings.Add(new UserShowRating { UserId = Ben, ShowId = Harbour, Stars = 4, RatedAtUtc = Utc(2026, 5, 1).UtcDateTime });

        await db.SaveChangesAsync();
    }

    public ValueTask DisposeAsync() => App.DisposeAsync();

    /// <summary>
    /// A member nobody else is, for a test that writes.
    /// </summary>
    public static string NewMember() => $"member-{Guid.NewGuid():N}";

    public static DateTimeOffset Utc(int year, int month, int day) => new(year, month, day, 0, 0, 0, TimeSpan.Zero);

    private static EpisodeCopy Episode(Guid showId, int season, int number, DateTimeOffset airs, int minutes) => new()
    {
        EpisodeId = Guid.NewGuid(),
        ShowId = showId,
        SeasonNumber = season,
        EpisodeNumber = number,
        Title = $"Episode {number}",
        AirsAtUtc = airs,
        RuntimeMinutes = minutes
    };

    private static UserEpisodeWatch Watch(string userId, EpisodeCopy episode, DateTime at) =>
        new() { UserId = userId, EpisodeId = episode.EpisodeId, ShowId = episode.ShowId, WatchedAtUtc = at, RecordedAtUtc = at };
}
