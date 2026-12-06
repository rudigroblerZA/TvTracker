namespace TvTracker.UI.Models;

/// <summary>
/// "It's complicated": the user's relationship status with each show they follow or started.
/// </summary>
/// <param name="Status">Their own status with TV; null until there are enough shows.</param>
/// <param name="GhostRate">The share of started shows they ghosted or love-bombed; null with too few started.</param>
public record Relationships(bool Enough, int Shows, RelationshipStatus? Status, double? GhostRate, LongestRelationship? Longest,
    IReadOnlyList<RelationshipGroup> Groups);

public record RelationshipStatus(string Key, string Name, string Line);

/// <param name="Count">Every show with the status; <paramref name="Shows"/> is the most recent of them.</param>
public record RelationshipGroup(string Key, string Name, string Meaning, int Count, IReadOnlyList<RelationshipShow> Shows);

public record RelationshipShow(Guid ShowId, string Title, string? PosterUrl, string Line, int Watched, int Aired);

public record LongestRelationship(Guid ShowId, string Title, string? PosterUrl, int Days);
