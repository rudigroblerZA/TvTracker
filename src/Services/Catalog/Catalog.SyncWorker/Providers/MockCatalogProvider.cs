using Catalog.Data;
using TvTracker.IntegrationEvents;

namespace Catalog.SyncWorker.Providers;

/// <summary>
/// Fake catalog for offline development (set Catalog:Provider to "mock"). All shows, people and services are invented.
/// Air times are relative to the start of the current week (Monday 00:00 UTC), so there are always
/// episodes that aired recently and episodes airing in the coming days. The anchor only moves once a
/// week, so refreshes don't report spurious air-time changes.
/// The shows have no pictures unless Catalog:MockPictures is the address of a folder with <c>{id}-poster.jpg</c> and
/// <c>{id}-backdrop.jpg</c>, as scripts/store-screenshots draws them.
/// </summary>
public sealed class MockCatalogProvider(TimeProvider timeProvider, IConfiguration configuration) : ICatalogProvider
{
    public string Name => CatalogSources.Mock;

    public Task<IReadOnlyList<string>> GetFeaturedShowIdsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(BuildCatalog().Select(s => s.ExternalId).ToList());

    /// <summary>
    /// The invented shows have no crew, so there are no careers to look up.
    /// </summary>
    public Task<ProviderCareer?> GetCareerAsync(string personExternalId, CancellationToken cancellationToken = default) =>
        Task.FromResult<ProviderCareer?>(null);

    public Task<IReadOnlyList<ProviderActingRole>?> GetCastCreditsAsync(string personExternalId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProviderActingRole>?>(null);

    public Task<IReadOnlyList<string>> GetPopularShowIdsAsync(int count, Action<int>? onPage = null, CancellationToken cancellationToken = default)
    {
        onPage?.Invoke(1);
        return Task.FromResult<IReadOnlyList<string>>(BuildCatalog()
            .OrderByDescending(s => s.Popularity)
            .Take(count)
            .Select(s => s.ExternalId)
            .ToList());
    }

    public Task<string?> LookUpShowByTvdbAsync(string tvdbId, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    public Task<string?> LookUpShowByImdbAsync(string imdbId, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    public Task<IReadOnlyDictionary<string, DateTimeOffset>?> GetChangedShowsAsync(TimeSpan within, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>?>(null);

    public Task<IReadOnlyDictionary<string, DateTimeOffset>?> GetChangedPeopleAsync(TimeSpan within, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>?>(null);

    public Task<IReadOnlyList<ProviderShowSummary>> SearchShowsAsync(string query, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProviderShowSummary>>([]);

    public Task<IReadOnlyList<string>> SearchShowIdsAsync(string query, int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(BuildCatalog()
            .Where(s => s.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(s => s.ExternalId)
            .Take(limit)
            .ToList());

    public Task<ProviderShow?> GetShowAsync(string externalId, CancellationToken cancellationToken = default) =>
        Task.FromResult(BuildCatalog().FirstOrDefault(s => s.ExternalId == externalId));

    private static readonly string[] Titles = ["The Long Way Round", "What the Tide Left", "Glass Houses", "A Quiet Word", "Low Season", "The Spare Key", "Third Time", "Every Other Sunday",
        "Weather Permitting", "The Wrong Door", "Old Money", "Half Past Never", "Small Print", "The Good Chair", "Nobody's Fault", "Lost Property", "A Borrowed Coat", "Loose Change", "The Quiet Car",
        "Two Left Shoes", "Before the Thaw", "Safe Hands", "The Last Bus", "Open Water", "House Rules", "The Second Letter", "Paper Trail", "Keep the Lights On", "Plain Sight", "Fair Warning", "Dead Reckoning"];

    private ProviderShow[] BuildCatalog()
    {
        var pictures = configuration["Catalog:MockPictures"] is { Length: > 0 } address ? address.TrimEnd('/') : null;
        var now = timeProvider.GetUtcNow();
        var daysSinceMonday = ((int)now.DayOfWeek + 6) % 7;
        var anchor = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero).AddDays(-daysSinceMonday);

        ProviderShow[] shows =
        [
            Build(anchor, now, "mock-lighthouse", "The Lighthouse Keepers",
                "Three siblings inherit a remote lighthouse and the secrets buried beneath it.",
                ShowStatus.Airing, "Northlight", 2025, 92.5,
                genres: ["Drama", "Mystery"], keywords: ["family", "island", "secrets", "coastal"],
                seasons: [new(1, 8, -400, 20, 52), new(2, 10, -35, 20, 55)],
                cast: [("Mara Ellison", "Ruth Calder"), ("Tomas Reyes", "Ben Calder"), ("Ada Okafor", "Iris Calder"), ("Glen Whitcombe", "Harbourmaster Doyle")],
                similar: ["mock-hollow", "mock-harbour", "mock-tides"],
                watch: [("US", "Northlight+", WatchProviderType.Stream), ("GB", "Northlight+", WatchProviderType.Stream), ("ZA", "Lanternbox", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-orbit", "Orbit Street",
                "Life, love and lease disputes in the only apartment block on a lunar colony.",
                ShowStatus.Airing, "Halyard", 2026, 81.2,
                genres: ["Comedy", "Science-Fiction"], keywords: ["space", "neighbours", "workplace", "sitcom"],
                seasons: [new(1, 10, -14, 1, 24)],
                cast: [("Priya Natarajan", "Commander Dee"), ("Leo Brandt", "Gus"), ("Sam Okoro", "Twelve")],
                similar: ["mock-byte", "mock-precinct"],
                watch: [("US", "Halyard+", WatchProviderType.Stream), ("GB", "Viewhall", WatchProviderType.Buy), ("ZA", "Viewhall", WatchProviderType.Buy)]),

            Build(anchor, now, "mock-harbour", "Cold Harbour",
                "A disgraced detective returns to the fishing town where her career collapsed.",
                ShowStatus.Ended, "Northlight", 2023, 64.0,
                genres: ["Crime", "Thriller"], keywords: ["detective", "coastal", "small town", "murder"],
                seasons: [new(1, 6, -800, 21, 58), new(2, 6, -430, 21, 58)],
                cast: [("Hanna Lindqvist", "DI Carys Bell"), ("Owen Price", "Tam Rhys"), ("Mira Solberg", "Elin Bell")],
                similar: ["mock-lighthouse", "mock-precinct", "mock-hollow"],
                watch: [("US", "Northlight+", WatchProviderType.Stream), ("GB", "Commonhouse", WatchProviderType.Free), ("ZA", "Lanternbox", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-frontiers", "Wild Frontiers",
                "Filmmakers spend a year in the planet's least explored places.",
                ShowStatus.Airing, "Fernway", 2024, 58.3,
                genres: ["Documentary"], keywords: ["nature", "wildlife", "travel", "planet"],
                seasons: [new(1, 6, -500, 19, 50), new(2, 6, -150, 19, 50), new(3, 6, 3, 19, 50)],
                cast: [("Dr. Imani Achebe", "Narrator")],
                similar: ["mock-deepfield"],
                watch: [("US", "Fernway", WatchProviderType.Stream), ("GB", "Fernway", WatchProviderType.Stream), ("ZA", "Fernway", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-signal", "Signal Lost",
                "When a deep-space probe starts answering back, a small team must decide who to tell.",
                ShowStatus.Renewed, "Halyard", 2026, 88.9,
                genres: ["Science-Fiction", "Thriller"], keywords: ["space", "conspiracy", "first contact", "science"],
                seasons: [new(1, 8, -63, 2, 47), new(2, 0, 45, 2, 47)],
                cast: [("Jonah Weller", "Dr. Felix Amari"), ("Rosa Lindgren", "Kit Haldane"), ("Ade Bankole", "Director Moss")],
                similar: ["mock-deepfield", "mock-orbit", "mock-crown"],
                watch: [("US", "Halyard+", WatchProviderType.Stream), ("GB", "Lanternbox", WatchProviderType.Stream), ("ZA", "Lanternbox", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-kitchen", "Midnight Kitchen",
                "Home cooks compete overnight in a pop-up restaurant that opens at midnight.",
                ShowStatus.Airing, "Saltbox", 2022, 47.1,
                genres: ["Reality", "Food"], keywords: ["cooking", "competition", "restaurant"],
                seasons: [new(1, 10, -1200, 18, 44), new(2, 10, -850, 18, 44), new(3, 10, -480, 18, 44), new(4, 12, -21, 18, 44)],
                cast: [("Chef Lorenzo Vitali", "Host"), ("Nomvula Dube", "Judge")],
                similar: ["mock-frontiers"],
                watch: [("US", "Commonhouse", WatchProviderType.Free), ("ZA", "Saltbox", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-crown", "The Ashen Crown",
                "Rival heirs fight for a throne that burns whoever sits on it.",
                ShowStatus.Upcoming, "Lanternbox", 2026, 95.4,
                genres: ["Fantasy", "Drama"], keywords: ["kingdom", "magic", "war", "succession"],
                seasons: [new(1, 8, 10, 21, 62)],
                cast: [("Elena Varga", "Queen Ysolde"), ("Marcus Hale", "Prince Corran"), ("Thandi Mokoena", "The Ember Witch"), ("Felix Moreau", "Lord Vane")],
                similar: ["mock-signal", "mock-lighthouse"],
                watch: [("US", "Lanternbox", WatchProviderType.Stream), ("GB", "Lanternbox", WatchProviderType.Stream), ("ZA", "Lanternbox", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-precinct", "Precinct 9",
                "The least ambitious police precinct in the city keeps accidentally solving big cases.",
                ShowStatus.Cancelled, "Halyard", 2024, 52.7,
                genres: ["Comedy", "Crime"], keywords: ["police", "workplace", "sitcom"],
                seasons: [new(1, 10, -700, 1, 22), new(2, 10, -300, 1, 22)],
                cast: [("Dev Kapoor", "Sgt. Rollo"), ("Bea Hart", "Captain Lin"), ("Moses Adeyemi", "Officer Pike")],
                similar: ["mock-orbit", "mock-byte", "mock-harbour"],
                watch: [("US", "Halyard+", WatchProviderType.Stream), ("GB", "Viewhall", WatchProviderType.Rent)]),

            Build(anchor, now, "mock-tides", "Between Tides",
                "Two marine biologists, one research station, and a decade of almosts.",
                ShowStatus.Airing, "Northlight", 2026, 61.8,
                genres: ["Drama", "Romance"], keywords: ["ocean", "science", "love", "coastal"],
                seasons: [new(1, 6, -7, 20, 48)],
                cast: [("Isla Moreno", "Dr. June Avery"), ("Kwame Mensah", "Dr. Theo Lake")],
                similar: ["mock-lighthouse"],
                watch: [("US", "Northlight+", WatchProviderType.Stream), ("ZA", "Lanternbox", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-byte", "Byte Club",
                "A failing start-up's staff will do anything to avoid shipping their product.",
                ShowStatus.Ended, "Lanternbox", 2022, 70.4,
                genres: ["Comedy"], keywords: ["start-up", "technology", "workplace", "sitcom"],
                seasons: [new(1, 8, -900, 23, 28), new(2, 8, -520, 23, 28), new(3, 8, -160, 23, 28)],
                cast: [("Noah Feld", "Max"), ("Zoe Adair", "Priya"), ("Ken Tanaka", "Hiro")],
                similar: ["mock-orbit", "mock-precinct"],
                watch: [("US", "Lanternbox", WatchProviderType.Stream), ("GB", "Lanternbox", WatchProviderType.Stream), ("ZA", "Lanternbox", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-deepfield", "Deep Field",
                "Astronomers explain what the newest telescopes are seeing, week by week.",
                ShowStatus.Airing, "Fernway", 2026, 39.6,
                genres: ["Documentary", "Science-Fiction"], keywords: ["space", "science", "astronomy"],
                seasons: [new(1, 5, -1, 3, 45)],
                cast: [("Dr. Sofia Ruiz", "Host")],
                similar: ["mock-frontiers", "mock-signal"],
                watch: [("US", "Fernway", WatchProviderType.Stream), ("ZA", "Fernway", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-hollow", "Hollow Pines",
                "A summer camp reopens thirty years after the night that closed it.",
                ShowStatus.Airing, "Lanternbox", 2026, 77.0,
                genres: ["Horror", "Mystery"], keywords: ["small town", "secrets", "teen", "forest"],
                seasons: [new(1, 8, -42, 22, 50)],
                cast: [("Lily Chen", "Mags"), ("Ethan Cole", "Counselor Ray"), ("Grace Mbeki", "Sheriff Ana")],
                similar: ["mock-lighthouse", "mock-harbour"],
                watch: [("US", "Lanternbox", WatchProviderType.Stream), ("GB", "Lanternbox", WatchProviderType.Stream), ("ZA", "Lanternbox", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-cartographer", "The Cartographer's Daughter",
                "In 1890s Lisbon, a mapmaker's daughter finds an island on no other chart, and people who want it kept that way.",
                ShowStatus.Airing, "Northlight", 2025, 90.1,
                genres: ["Drama", "History"], keywords: ["maps", "family", "voyage", "secrets"],
                seasons: [new(1, 8, -420, 20, 54), new(2, 8, -30, 20, 56)],
                cast: [("Beatriz Amaral", "Leonor Vaz"), ("Rui Falcao", "Captain Serra"), ("Tomas Reyes", "Father Duarte")],
                similar: ["mock-winterbourne", "mock-lighthouse"],
                watch: [("US", "Northlight+", WatchProviderType.Stream), ("GB", "Northlight+", WatchProviderType.Stream), ("ZA", "Northlight+", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-hours", "Small Hours",
                "Two strangers host a phone-in show for people who can't sleep, and slowly stop being strangers.",
                ShowStatus.Airing, "Lanternbox", 2025, 86.4,
                genres: ["Drama", "Romance"], keywords: ["radio", "night", "city", "love"],
                seasons: [new(1, 8, -380, 21, 42), new(2, 8, -18, 21, 43)],
                cast: [("Amara Quist", "Nell"), ("Joel Hartman", "Dominic"), ("Priya Natarajan", "Station manager Roz")],
                similar: ["mock-tides", "mock-lanterns"],
                watch: [("US", "Lanternbox", WatchProviderType.Stream), ("GB", "Lanternbox", WatchProviderType.Stream), ("ZA", "Lanternbox", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-fallow", "Fallow Ground",
                "A farm accountant notices that three failed harvests were paid for in advance.",
                ShowStatus.Ended, "Halyard", 2025, 79.5,
                genres: ["Crime", "Thriller"], keywords: ["farm", "money", "small town", "detective"],
                seasons: [new(1, 6, -640, 21, 52), new(2, 6, -270, 21, 52)],
                cast: [("Greta Holm", "Ingrid Falk"), ("Owen Price", "Sheriff Dunne")],
                similar: ["mock-harbour", "mock-ferry"],
                watch: [("US", "Halyard+", WatchProviderType.Stream), ("GB", "Halyard+", WatchProviderType.Stream), ("ZA", "Halyard+", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-understudies", "The Understudies",
                "The second cast of a hit musical has waited four years for somebody to be ill.",
                ShowStatus.Airing, "Commonhouse", 2025, 74.2,
                genres: ["Comedy", "Music"], keywords: ["theatre", "friends", "workplace", "ambition"],
                seasons: [new(1, 10, -500, 19, 27), new(2, 10, -45, 19, 27)],
                cast: [("Bea Hart", "Coral"), ("Leo Brandt", "Jasper"), ("Zoe Adair", "Min")],
                similar: ["mock-byte", "mock-helpings"],
                watch: [("US", "Commonhouse", WatchProviderType.Stream), ("GB", "Commonhouse", WatchProviderType.Stream), ("ZA", "Commonhouse", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-lanterns", "Paper Lanterns",
                "Four friends promise to meet at the same festival every summer, whatever happens in between.",
                ShowStatus.Ended, "Viewhall", 2025, 83.0,
                genres: ["Drama", "Romance"], keywords: ["friends", "summer", "festival", "love"],
                seasons: [new(1, 10, -560, 20, 46)],
                cast: [("Mei Tanaka", "Hana"), ("Ken Tanaka", "Sora"), ("Lily Chen", "Yun")],
                similar: ["mock-hours", "mock-tides"],
                watch: [("US", "Viewhall", WatchProviderType.Stream), ("GB", "Viewhall", WatchProviderType.Stream), ("ZA", "Viewhall", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-republic", "Glass Republic",
                "In a city where every wall is transparent, a clerk is asked to hide one person.",
                ShowStatus.Airing, "Halyard", 2025, 91.3,
                genres: ["Science-Fiction", "Thriller"], keywords: ["future", "city", "surveillance", "conspiracy"],
                seasons: [new(1, 8, -330, 2, 51), new(2, 8, -24, 2, 53)],
                cast: [("Ade Bankole", "Tobias Wren"), ("Rosa Lindgren", "Marshal Ives"), ("Noah Feld", "Pell")],
                similar: ["mock-signal", "mock-borrowed"],
                watch: [("US", "Halyard+", WatchProviderType.Stream), ("GB", "Halyard+", WatchProviderType.Stream), ("ZA", "Halyard+", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-kin", "Saltwater Kin",
                "Three generations, one leaking boat and a summer of taking tourists out to see the whales.",
                ShowStatus.Renewed, "Commonhouse", 2025, 71.8,
                genres: ["Drama", "Family"], keywords: ["family", "ocean", "boat", "coastal"],
                seasons: [new(1, 8, -300, 18, 41), new(2, 0, 38, 18, 41)],
                cast: [("Kwame Mensah", "Grandpa Joss"), ("Isla Moreno", "Tilly"), ("Grace Mbeki", "Aunt Bo")],
                similar: ["mock-tides", "mock-lighthouse"],
                watch: [("US", "Commonhouse", WatchProviderType.Stream), ("GB", "Commonhouse", WatchProviderType.Stream), ("ZA", "Commonhouse", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-ferry", "The Night Ferry",
                "Every passenger on the last crossing gave a false name. One of them doesn't get off.",
                ShowStatus.Ended, "Northlight", 2025, 87.6,
                genres: ["Mystery", "Crime"], keywords: ["murder", "ship", "night", "secrets"],
                seasons: [new(1, 7, -210, 21, 49)],
                cast: [("Hanna Lindqvist", "Inspector Aas"), ("Glen Whitcombe", "The purser"), ("Elena Varga", "Cabin 12")],
                similar: ["mock-harbour", "mock-lighthouse"],
                watch: [("US", "Northlight+", WatchProviderType.Stream), ("GB", "Northlight+", WatchProviderType.Stream), ("ZA", "Northlight+", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-borrowed", "Borrowed Time",
                "A watchmaker can give people one more hour. She has never asked where it comes from.",
                ShowStatus.Airing, "Lanternbox", 2025, 84.9,
                genres: ["Science-Fiction", "Drama"], keywords: ["time", "magic", "city", "grief"],
                seasons: [new(1, 9, -26, 21, 50)],
                cast: [("Thandi Mokoena", "Odile"), ("Marcus Hale", "The Lender")],
                similar: ["mock-republic", "mock-crown"],
                watch: [("US", "Lanternbox", WatchProviderType.Stream), ("GB", "Lanternbox", WatchProviderType.Stream), ("ZA", "Lanternbox", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-helpings", "Second Helpings",
                "A retired school cook opens a restaurant with a menu written by nine-year-olds.",
                ShowStatus.Airing, "Saltbox", 2025, 68.7,
                genres: ["Comedy", "Food"], keywords: ["cooking", "restaurant", "school", "family"],
                seasons: [new(1, 10, -410, 19, 25), new(2, 10, -40, 19, 25)],
                cast: [("Nomvula Dube", "Marge Pell"), ("Sam Okoro", "Dev")],
                similar: ["mock-kitchen", "mock-understudies"],
                watch: [("US", "Saltbox", WatchProviderType.Stream), ("GB", "Saltbox", WatchProviderType.Stream), ("ZA", "Saltbox", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-winterbourne", "Winterbourne",
                "Snowed in for a season, the staff of a great house decide that they own it.",
                ShowStatus.Ended, "Northlight", 2025, 88.2,
                genres: ["Drama", "History"], keywords: ["house", "servants", "winter", "class"],
                seasons: [new(1, 8, -760, 20, 57), new(2, 8, -390, 20, 57), new(3, 8, -95, 20, 58)],
                cast: [("Ada Okafor", "Mrs Thorne"), ("Ethan Cole", "Pritchard"), ("Mara Ellison", "Lady Winterbourne")],
                similar: ["mock-cartographer"],
                watch: [("US", "Northlight+", WatchProviderType.Stream), ("GB", "Northlight+", WatchProviderType.Stream), ("ZA", "Northlight+", WatchProviderType.Stream)]),

            Build(anchor, now, "mock-kestrel", "Kestrel",
                "A courier pilot who never asks about the cargo opens the box.",
                ShowStatus.Airing, "Viewhall", 2025, 76.9,
                genres: ["Action", "Thriller"], keywords: ["pilot", "chase", "smuggling", "conspiracy"],
                seasons: [new(1, 8, -200, 22, 46), new(2, 8, -12, 22, 46)],
                cast: [("Dev Kapoor", "Rafi Kestrel"), ("Mira Solberg", "Agent Lund")],
                similar: ["mock-fallow", "mock-republic"],
                watch: [("US", "Viewhall", WatchProviderType.Stream), ("GB", "Viewhall", WatchProviderType.Stream), ("ZA", "Viewhall", WatchProviderType.Stream)])
        ];

        return pictures is null ? shows
            : [.. shows.Select(s => s with { PosterUrl = $"{pictures}/{s.ExternalId}-poster.jpg", BackdropUrl = $"{pictures}/{s.ExternalId}-backdrop.jpg" })];
    }

    /// <summary>
    /// The same on every run (string.GetHashCode isn't), so refreshes don't report changes.
    /// </summary>
    private static int Hash(int seed, string key) => key.Aggregate(seed, (h, c) => unchecked(h * 31 + c));

    /// <summary>
    /// A made-up rating: the show's base rating plus or minus up to 0.7 per episode.
    /// </summary>
    private static double MockRating(double baseRating, string key) =>
        Math.Round(Math.Clamp(baseRating + (Math.Abs(Hash(17, key) % 15) - 7) / 10.0, 1, 10), 1);

    private static string EpisodeTitle(string showId, int season, int number) => (season, number) switch
    {
        (1, 1) => "Pilot",
        (_, 1) => "Return",
        _ => Titles[Math.Abs(Hash(7, $"{showId}{season}") % 1000 + number * 7) % Titles.Length]
    };

    /// <param name="EpisodeCount">0 for a season that has been announced but has no episodes scheduled yet.</param>
    /// <param name="FirstAirsDay">Days from the anchor to the first episode (or premiere); episodes are weekly.</param>
    private record SeasonSpec(int Number, int EpisodeCount, int FirstAirsDay, int HourUtc, int RuntimeMinutes);

    private static ProviderShow Build(
        DateTimeOffset anchor, DateTimeOffset now, string id, string title, string overview, ShowStatus status, string network,
        int startYear, double popularity, string[] genres, string[] keywords, SeasonSpec[] seasons,
        (string Name, string Character)[] cast, string[] similar, (string Region, string Provider, WatchProviderType Type)[] watch)
    {
        var providerSeasons = new List<ProviderSeason>();
        var episodes = new List<ProviderEpisode>();

        // Popularity 39-95 maps to a 6.3-9.2 base rating.
        var baseRating = Math.Round(5 + popularity / 22.5, 1);

        foreach (var season in seasons)
        {
            var premiere = anchor.AddDays(season.FirstAirsDay).AddHours(season.HourUtc);
            providerSeasons.Add(new ProviderSeason(season.Number, $"Season {season.Number}", null, premiere));

            for (var n = 1; n <= season.EpisodeCount; n++)
            {
                episodes.Add(new ProviderEpisode(
                    ExternalId: $"{id}-s{season.Number:00}e{n:00}",
                    SeasonNumber: season.Number,
                    EpisodeNumber: n,
                    Title: EpisodeTitle(id, season.Number, n),
                    Overview: null,
                    AirsAtUtc: premiere.AddDays(7 * (n - 1)),
                    RuntimeMinutes: season.RuntimeMinutes,
                    // Like a real provider, only aired episodes have ratings.
                    Rating: premiere.AddDays(7 * (n - 1)) <= now ? MockRating(baseRating, $"{id}-s{season.Number}e{n}") : null));
            }
        }

        return new ProviderShow(
            ExternalId: id,
            Title: title,
            Overview: overview,
            PosterUrl: null,
            BackdropUrl: null,
            // startYear is informational; the first air date follows the generated schedule.
            FirstAirDate: providerSeasons.Count > 0
                ? DateOnly.FromDateTime(providerSeasons.Min(s => s.PremieresAtUtc!.Value).UtcDateTime)
                : new DateOnly(startYear, 1, 1),
            Status: status,
            Network: network,
            Genres: genres,
            Keywords: keywords,
            Popularity: popularity,
            Seasons: providerSeasons,
            Episodes: episodes,
            Cast: cast.Select(c => new ProviderCastMember(c.Name, c.Character, null, [])).ToList(),
            WatchOptions: watch.Select(w => new ProviderWatchOption(w.Region, w.Provider, w.Type, null)).ToList(),
            SimilarExternalIds: similar,
            Rating: episodes.Any(e => e.Rating is not null) ? baseRating : null);
    }
}
