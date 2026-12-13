using Pgvector;
using TvTracker.IntegrationEvents;

namespace Catalog.Data;

public class Show
{
    public Guid Id { get; set; }

    /// <summary>
    /// Which provider the show came from ("tvmaze", "wikidata", "tvdb" or "mock"; see <see cref="CatalogSources"/>).
    /// </summary>
    public required string Source { get; set; }

    public required string ExternalId { get; set; }

    public required string Title { get; set; }

    public string? Overview { get; set; }

    public string? PosterUrl { get; set; }

    /// <summary>
    /// A large wide image (the provider's background art), for the show page's hero.
    /// </summary>
    public string? BackdropUrl { get; set; }

    /// <summary>
    /// A thin wide banner, usually with the show's logo (TVmaze's 758×140 "banner").
    /// </summary>
    public string? BannerUrl { get; set; }

    public DateOnly? FirstAirDate { get; set; }

    /// <summary>
    /// The show's IMDb id ("tt0903747"), when the provider gives one: what JustWatch is asked for it by.
    /// </summary>
    public string? ImdbId { get; set; }

    public ShowStatus Status { get; set; }

    public string? Network { get; set; }

    public List<string> Genres { get; set; } = [];

    public List<string> Keywords { get; set; } = [];

    public double Popularity { get; set; }

    /// <summary>
    /// The provider's average rating (0-10, e.g. TVmaze's), or null if it has none.
    /// </summary>
    public double? ExternalRating { get; set; }

    /// <summary>
    /// The show's id at TMDB, once TMDB has been asked and knows it: what its page there is linked by.
    /// </summary>
    public int? TmdbId { get; set; }

    /// <summary>
    /// TMDB's average rating (0-10) and how many votes are behind it (0 of both when nobody has voted); null until
    /// asked, and when TMDB doesn't know the show. Kept beside <see cref="ExternalRating"/>, never in its place: the insights go by the provider's.
    /// </summary>
    public double? TmdbRating { get; set; }

    public int? TmdbVotes { get; set; }

    /// <summary>
    /// When TMDB was last asked about the show, whatever it answered.
    /// </summary>
    public DateTime? TmdbCheckedAtUtc { get; set; }

    /// <summary>
    /// Analytics' tags for the show ("bingeable", "fan-favorite", …), kept current from its events so search can filter
    /// by them. Empty until Analytics has computed the show.
    /// </summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>
    /// Slugs of the show's nanogenres (see <see cref="Nanogenre"/>), most specific first; kept so search can filter by
    /// them. Empty until the sync worker has discovered them, and for shows that fit none.
    /// </summary>
    public List<string> Nanogenres { get; set; } = [];

    /// <summary>
    /// The provider's "similar shows", as provider ids.
    /// </summary>
    public List<string> SimilarExternalIds { get; set; } = [];

    /// <summary>
    /// The similar shows that exist in this catalog, resolved from <see cref="SimilarExternalIds"/>.
    /// </summary>
    public List<Guid> SimilarShowIds { get; set; } = [];

    public DateTime CreatedAtUtc { get; set; }

    public DateTime LastSyncedAtUtc { get; set; }

    /// <summary>
    /// When the sync worker should next refresh the show from the provider.
    /// </summary>
    public DateTime NextRefreshAtUtc { get; set; }

    public List<Season> Seasons { get; set; } = [];

    public List<Episode> Episodes { get; set; } = [];

    public List<CastMember> Cast { get; set; } = [];

    /// <summary>
    /// Who made the show: its creators, developers and executive producers.
    /// </summary>
    public List<ShowCreative> Creatives { get; set; } = [];

    /// <summary>
    /// Whether <see cref="Creatives"/> came from the provider (it may still be empty). False for shows imported before
    /// creatives were; the sync worker backfills those.
    /// </summary>
    public bool CreativesImported { get; set; }

    public List<WatchProvider> WatchProviders { get; set; } = [];
}

/// <summary>
/// A fine-grained genre ("Sports comedy", "Animated family comedy") discovered by the sync worker from the catalog
/// itself: shows clustered by their text embeddings and genres, plus small groups sharing an uncommon genre pairing.
/// Rebuilt whole each time, so a slug can disappear when the catalog changes.
/// </summary>
public class Nanogenre
{
    public required string Slug { get; set; }

    public required string Name { get; set; }

    /// <summary>
    /// "cluster" (found by clustering) or "genres" (a small group sharing a genre pairing).
    /// </summary>
    public required string Source { get; set; }

    public int ShowCount { get; set; }

    public DateTime ComputedAtUtc { get; set; }
}

/// <summary>
/// A show's text (title, genres, network, summary) as a vector, for semantic search. Written by the sync worker,
/// which re-embeds a show when the text changes or the model does.
/// </summary>
public class ShowEmbedding
{
    /// <summary>
    /// The vector column's size; the embedding model has to match it.
    /// </summary>
    public const int Dimensions = 384;

    public Guid ShowId { get; set; }

    /// <summary>
    /// The embedding model that produced <see cref="Embedding"/>; vectors from different models can't be compared.
    /// </summary>
    public required string Model { get; set; }

    public required Vector Embedding { get; set; }

    /// <summary>
    /// A hash of the text that was embedded, so a refresh that changes nothing doesn't re-embed.
    /// </summary>
    public required string SourceHash { get; set; }

    public DateTime EmbeddedAtUtc { get; set; }
}

public class Season
{
    public Guid Id { get; set; }

    public Guid ShowId { get; set; }

    public int Number { get; set; }

    public required string Name { get; set; }

    public string? Overview { get; set; }

    public DateTimeOffset? PremieresAtUtc { get; set; }
}

public class Episode
{
    public Guid Id { get; set; }

    public Guid ShowId { get; set; }

    public required string ExternalId { get; set; }

    public int SeasonNumber { get; set; }

    public int EpisodeNumber { get; set; }

    public required string Title { get; set; }

    public string? Overview { get; set; }

    /// <summary>
    /// Air time in UTC; null until scheduled.
    /// </summary>
    public DateTimeOffset? AirsAtUtc { get; set; }

    public int? RuntimeMinutes { get; set; }

    /// <summary>
    /// The provider's average rating (0-10), or null if it has none (e.g. not aired yet).
    /// </summary>
    public double? ExternalRating { get; set; }

    /// <summary>
    /// Set once EpisodeAired has been published, so it is sent only once.
    /// </summary>
    public bool AiredPublished { get; set; }
}
