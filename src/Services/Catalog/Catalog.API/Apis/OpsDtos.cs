using System.Text.Json;

namespace Catalog.API.Apis;

/// <param name="Research">Research.API's counts; null when it's down or the research flag is off.</param>
/// <param name="TvMaze">The sync worker's TVmaze calls over the last hour, by caller; null when it's down or on the mock provider.</param>
/// <param name="DeadLetters">Events no service could handle after its retries, waiting in the shared dead-letter queue;
/// null when RabbitMQ can't be asked.</param>
public record OpsStats(DateTime GeneratedAtUtc, CatalogOpsStats Catalog, JsonElement? Analytics, JsonElement? BulkImport,
    JsonElement? Research = null, JsonElement? TvMaze = null, uint? DeadLetters = null);

public record CatalogOpsStats(
    int Shows,
    IReadOnlyDictionary<string, int> ShowsByStatus,
    int Seasons,
    int Episodes,
    int UpcomingEpisodes,
    int People,
    int PeopleWithDetails,
    int CastCredits,
    SemanticIndexStats SemanticIndex,
    int ShowsDueForRefresh,
    DateTime? LastSyncedAtUtc,
    IReadOnlyList<OpsGenre> TopGenres,
    IReadOnlyList<OpsRecentShow> RecentShows,
    IReadOnlyList<OpsActor> TopActors,
    OpsBackfills Backfills,
    OpsNanogenres Nanogenres,
    OpsUniverses? Universes,
    IReadOnlyList<OpsFlag> Flags,
    OpsDataQuality DataQuality,
    OpsOverrides? Overrides = null,
    OpsWikimedia? Wikimedia = null);

/// <summary>
/// The sync worker's slow fetches from Wikimedia, for Memorable lines (Wikiquote) and the TV atlas (Wikidata), and how far
/// through they are. Wikimedia rate-limits shared addresses hard, so a count that stays put usually means the job is
/// waiting out a 429.
/// </summary>
/// <param name="QuoteShowsChecked">Shows looked up on Wikidata for a Wikiquote page; <paramref name="QuotePages"/> had one.</param>
/// <param name="QuoteShowsRead">Of those with a page, read within the last 60 days.</param>
/// <param name="SettingsLookedUp">Shows looked up for settings and filming locations within the month.</param>
/// <param name="TvMazeShows">Shows the lookups cover (the catalog's TVmaze shows).</param>
public record OpsWikimedia(int QuoteShowsChecked, int QuotePages, int QuoteShowsRead, int Quotes, int QuoteEpisodes,
    DateTime? LastQuotesReadAtUtc, int TvMazeShows, int SettingsLookedUp, int ShowsSet, int ShowsFilmed, int Places,
    DateTime? LastSettingsAtUtc);

/// <summary>
/// Values that replace the provider's (accepted corrections and saved research), by field.
/// </summary>
public record OpsOverrides(int Count, int Shows, IReadOnlyDictionary<string, int> ByField);

/// <summary>
/// Gaps and oddities in the provider's data, over aired regular episodes. Mostly TVmaze's own: daily, reality and
/// anime shows go unrated and untitled ("Episode 12"), and crossovers can share an episode number.
/// </summary>
/// <param name="PlaceholderTitles">Titled "TBA", "TBD" or "Episode N".</param>
/// <param name="DuplicateNumbers">Season and episode numbers that more than one episode of a show has.</param>
/// <param name="SeasonsWithGaps">Seasons whose aired episode numbers skip some.</param>
public record OpsDataQuality(int AiredEpisodes, int Rated, int WithoutRuntime, int PlaceholderTitles, int DuplicateNumbers,
    int SeasonsWithGaps, int ShowsWithoutGenres, int ShowsWithoutEpisodes);

/// <summary>
/// The sync worker's slow background fetches from the provider, and how far through they are.
/// </summary>
/// <param name="Actors">People in a catalog show's cast with a provider id: the ones the cast-credit backfill fetches.</param>
/// <param name="ActorsWithCredits">Of those, fetched within the month (the reunion radar's data).</param>
/// <param name="ShowsWithCrew">Shows whose creators and producers have been imported.</param>
/// <param name="PeopleWithCareers">People whose career figures (shows created, produced) have been fetched.</param>
public record OpsBackfills(int Actors, int ActorsWithCredits, int ProviderCastCredits, DateTime? LastCastCreditsAtUtc,
    int ShowsWithCrew, int PeopleWithCareers);

/// <param name="Clusters">Found by clustering; the rest are small genre pairings.</param>
public record OpsNanogenres(int Count, int Clusters, int ShowsCovered, DateTime? ComputedAtUtc, IReadOnlyList<OpsNamedCount> Largest);

/// <summary>
/// Null until the universe map has been built (it's cached for 30 minutes).
/// </summary>
/// <param name="Characters">Characters the same actor plays in two or more catalog shows: the character trails within
/// the catalog (a trail also reaches shows outside it).</param>
public record OpsUniverses(int Count, int ShowsCovered, IReadOnlyList<OpsNamedCount> Largest, int Characters = 0);

public record OpsNamedCount(string Name, int Count);

/// <param name="On">Evaluated without a user, so a flag targeting particular users shows its default here.</param>
public record OpsFlag(string Key, bool On);

/// <param name="Current">Shows embedded with the current model since their last sync.</param>
/// <param name="Stale">Embedded, but synced since or by another model; the sync worker redoes these within a minute.</param>
public record SemanticIndexStats(string Model, int Current, int Stale, int Missing, DateTime? LastEmbeddedAtUtc);

public record OpsGenre(string Genre, int Shows);

public record OpsRecentShow(Guid Id, string Title, string? PosterUrl, string? Network, string Status, DateTime AddedAtUtc, bool Indexed);

public record OpsActor(Guid Id, string Name, string? PhotoUrl, int Shows, IReadOnlyList<string> ShowTitles);
