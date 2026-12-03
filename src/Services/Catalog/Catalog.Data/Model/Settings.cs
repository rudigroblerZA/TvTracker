using Pgvector;
using TvTracker.IntegrationEvents;

namespace Catalog.Data;

/// <summary>
/// A place a show is set in (Wikidata's narrative location, P840) or filmed in (filming location, P915), from the item
/// with the show's TVmaze id: a place with coordinates on Earth. Replaced whole for the show at each lookup; a show with
/// none simply has no rows.
/// </summary>
public class ShowSetting
{
    public Guid ShowId { get; set; }

    /// <summary>
    /// <see cref="ShowSettingKinds.Set"/> or <see cref="ShowSettingKinds.Filmed"/>; a city can be both.
    /// </summary>
    public string Kind { get; set; } = ShowSettingKinds.Set;

    /// <summary>
    /// The place's Wikidata item ("Q34804" for Albuquerque).
    /// </summary>
    public required string PlaceId { get; set; }

    public required string Name { get; set; }

    /// <summary>
    /// The place's country, when Wikidata gives one in English.
    /// </summary>
    public string? Country { get; set; }

    public double Latitude { get; set; }

    public double Longitude { get; set; }
}

public static class ShowSettingKinds
{
    public const string Set = "set";
    public const string Filmed = "filmed";
}

/// <summary>
/// What Wikidata has for a show's fields the provider may leave empty, and when it was last asked (found or not). Not
/// the show's own values: the synchronizer fills a field from here only while the provider gives none, on every sync,
/// so a refresh doesn't empty it again and the provider's value wins as soon as it has one.
/// </summary>
public class ShowSupplement
{
    public Guid ShowId { get; set; }

    /// <summary>
    /// The Wikidata item ("Q1079"); null when Wikidata has no item with the provider's id.
    /// </summary>
    public string? Item { get; set; }

    /// <summary>
    /// The English Wikipedia article's lead, else Wikidata's one-line description. Only read when the show had none.
    /// </summary>
    public string? Overview { get; set; }

    public string? Network { get; set; }

    public DateOnly? FirstAirDate { get; set; }

    public string? PosterUrl { get; set; }

    public DateTime CheckedAtUtc { get; set; }
}

/// <summary>
/// When a show's settings were last looked up on Wikidata, found or not.
/// </summary>
public class ShowSettingLookup
{
    public Guid ShowId { get; set; }

    public DateTime CheckedAtUtc { get; set; }
}
