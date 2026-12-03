using Pgvector;
using TvTracker.IntegrationEvents;

namespace Catalog.Data;

public class Person
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public string? PhotoUrl { get; set; }

    /// <summary>
    /// The provider's id for the person (TVmaze's), so two actors with the same name stay apart.
    /// </summary>
    public string? ExternalId { get; set; }

    public DateOnly? Birthday { get; set; }

    public DateOnly? Deathday { get; set; }

    public string? Gender { get; set; }

    /// <summary>
    /// Country name, e.g. "United States".
    /// </summary>
    public string? Country { get; set; }

    /// <summary>
    /// Shows they're credited on behind the camera, across the provider (not just this catalog); null until looked up.
    /// </summary>
    public int? CareerShows { get; set; }

    /// <summary>
    /// Shows they created or developed, across the provider.
    /// </summary>
    public int? CareerCreated { get; set; }

    /// <summary>
    /// Shows they were an executive producer on, across the provider.
    /// </summary>
    public int? CareerExecutiveProduced { get; set; }

    /// <summary>
    /// Their best-known shows behind the camera, most popular first (titles; many aren't in this catalog).
    /// </summary>
    public List<string> CareerNotableShows { get; set; } = [];

    /// <summary>
    /// When the career figures were last fetched from the provider.
    /// </summary>
    public DateTime? CareerRefreshedAtUtc { get; set; }

    /// <summary>
    /// When <see cref="PersonCastCredit"/>s were last fetched for them (actors in catalog shows only).
    /// </summary>
    public DateTime? CastCreditsRefreshedAtUtc { get; set; }
}

/// <summary>
/// A show someone is in the main cast of, anywhere on the provider (most aren't in this catalog): what the reunion
/// radar finds actors working together again in. Replaced whole when the person's credits are refreshed.
/// </summary>
public class PersonCastCredit
{
    public Guid PersonId { get; set; }

    /// <summary>
    /// The provider's id for the show.
    /// </summary>
    public required string ShowExternalId { get; set; }

    /// <summary>
    /// The catalog's id, when the show was in the catalog at the last refresh.
    /// </summary>
    public Guid? ShowId { get; set; }

    public required string Title { get; set; }

    public string? PosterUrl { get; set; }

    public ShowStatus Status { get; set; }

    public DateOnly? Premiered { get; set; }

    /// <summary>
    /// The provider's popularity (TVmaze's weight, 0-100).
    /// </summary>
    public double Popularity { get; set; }

    public double? Rating { get; set; }

    /// <summary>
    /// The character, or several joined with " / ".
    /// </summary>
    public string? Character { get; set; }

    public bool Voice { get; set; }
}

/// <summary>
/// A show someone created or developed, from the provider's crew credits for them (fetched with their career, so no
/// call of its own): what From the makers lists, in the catalog or not. Each person's rows are replaced at every fetch,
/// and matched to catalog shows by the provider's id when read, so a show imported later links up.
/// </summary>
public class PersonMadeShow
{
    public Guid PersonId { get; set; }

    public required string ShowExternalId { get; set; }

    public required string Title { get; set; }

    public string? PosterUrl { get; set; }

    public DateOnly? Premiered { get; set; }

    public DateOnly? Ended { get; set; }

    public ShowStatus Status { get; set; }

    public double? Rating { get; set; }

    public double Popularity { get; set; }

    /// <summary>
    /// The provider's type, lower case ("scripted", "animation", …).
    /// </summary>
    public string? Kind { get; set; }

    /// <summary>
    /// "Creator" and/or "Developer".
    /// </summary>
    public List<string> Roles { get; set; } = [];
}

/// <summary>
/// A person who made a show, with their roles on it.
/// </summary>
public class ShowCreative
{
    public Guid ShowId { get; set; }

    public Guid PersonId { get; set; }

    public Person Person { get; set; } = null!;

    /// <summary>
    /// "Creator", "Developer" and/or "Executive Producer".
    /// </summary>
    public List<string> Roles { get; set; } = [];

    /// <summary>
    /// Creators and developers first, as the provider lists them.
    /// </summary>
    public int Order { get; set; }
}

public class CastMember
{
    public Guid ShowId { get; set; }

    public Guid PersonId { get; set; }

    public Person Person { get; set; } = null!;

    public string? Character { get; set; }

    /// <summary>
    /// The provider's ids for the characters this person plays in the show. TVmaze's are per show, even for the same
    /// character in a spin-off, so crossovers are found by actor and character name instead (Catalog.API's Universes).
    /// </summary>
    public List<string> CharacterExternalIds { get; set; } = [];

    public int Order { get; set; }
}
