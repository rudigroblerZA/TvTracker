using Pgvector;
using TvTracker.IntegrationEvents;

namespace Catalog.Data;

public enum WatchProviderType
{
    Stream,
    Free,
    Rent,
    Buy
}

/// <summary>
/// Where a where-to-watch row came from: the catalog's provider (TVmaze's network or web channel, a guess at where
/// the show streams) or JustWatch's Partner API (what the service lists in that country, with JustWatch's own link).
/// </summary>
public enum WatchSource
{
    Catalog,
    JustWatch
}

/// <summary>
/// What JustWatch said about a show in one country, and when it was asked. While <see cref="Found"/>, the country's
/// where-to-watch rows are JustWatch's alone, even when it lists nothing there.
/// </summary>
public class JustWatchListing
{
    public Guid ShowId { get; set; }

    /// <summary>
    /// ISO 3166-1 country code.
    /// </summary>
    public required string Region { get; set; }

    /// <summary>
    /// Whether JustWatch knows the show in this country.
    /// </summary>
    public bool Found { get; set; }

    /// <summary>
    /// The show's page on justwatch.com ("/us/tv-show/breaking-bad"): where the credit beside the list links to.
    /// </summary>
    public string? Path { get; set; }

    public DateTime CheckedAtUtc { get; set; }
}

public class WatchProvider
{
    public Guid Id { get; set; }

    public Guid ShowId { get; set; }

    /// <summary>
    /// ISO 3166-1 country code.
    /// </summary>
    public required string Region { get; set; }

    public required string ProviderName { get; set; }

    public WatchProviderType Type { get; set; }

    public string? Url { get; set; }

    public WatchSource Source { get; set; }
}

/// <summary>
/// Catalog's copy of the affiliate programs in force, which Financials.API owns and publishes
/// (<c>AffiliateProgramsChangedIntegrationEvent</c>): where-to-watch links are built from it, so a click needs nothing
/// from Financials. One row; the newest published list wins.
/// </summary>
public class AffiliateProgramsCopy
{
    public const int OnlyId = 1;

    public int Id { get; set; }

    /// <summary>
    /// The programs, in the order they're tried, as JSON.
    /// </summary>
    public required string Programs { get; set; }

    /// <summary>
    /// When Financials.API said so.
    /// </summary>
    public DateTimeOffset AsOfUtc { get; set; }
}
