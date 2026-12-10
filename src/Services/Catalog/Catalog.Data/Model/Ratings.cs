using Microsoft.EntityFrameworkCore;
using TvTracker.Persistence;

namespace Catalog.Data;

public class ShowRating
{
    public required string UserId { get; set; }
    public Guid ShowId { get; set; }
    public int Stars { get; set; }
    public DateTime RatedAtUtc { get; set; }
}

public class EpisodeRating
{
    public required string UserId { get; set; }
    public Guid EpisodeId { get; set; }
    public Guid ShowId { get; set; }
    public int Stars { get; set; }
    public DateTime RatedAtUtc { get; set; }
}

/// <summary>
/// A post people can flag and moderators can hide: a comment or a community insight.
/// </summary>
public interface IModeratedPost
{
    string UserId { get; }
    bool IsSpoiler { get; set; }
    string? HiddenReason { get; set; }
}

public class Comment : IModeratedPost
{
    /// <summary>
    /// The most characters a comment's words may run to.
    /// </summary>
    public const int MaxLength = 2000;

    public Guid Id { get; set; }
    public Guid EpisodeId { get; set; }
    public Guid ShowId { get; set; }
    public required string UserId { get; set; }
    public required string DisplayName { get; set; }
    public required string Text { get; set; }

    /// <summary>
    /// The GIPHY id of a GIF posted with (or instead of) the text. Only the id is kept: GIPHY's terms don't allow
    /// storing its media or their addresses, so the reader's browser asks GIPHY for the picture.
    /// </summary>
    public string? GifId { get; set; }

    /// <summary>
    /// The author says the comment contains spoilers; it stays hidden until the reader opts in.
    /// </summary>
    public bool IsSpoiler { get; set; }

    /// <summary>
    /// Why only its author sees it; null when everyone does. One of <see cref="HiddenReasons"/>.
    /// </summary>
    public string? HiddenReason { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>
    /// When its author last changed its words; null if never.
    /// </summary>
    public DateTime? EditedAtUtc { get; set; }
}

/// <summary>
/// Why a comment or community insight is hidden from everyone but its author.
/// </summary>
public static class HiddenReasons
{
    /// <summary>
    /// Enough readers flagged it; it waits for a moderator.
    /// </summary>
    public const string Flags = "flags";

    /// <summary>
    /// Held for review when posted (it had a link); it waits for a moderator.
    /// </summary>
    public const string Held = "held";

    /// <summary>
    /// A moderator removed it.
    /// </summary>
    public const string Moderator = "moderator";
}

/// <summary>
/// Someone reporting a comment or community insight. Resolved once a moderator restores or removes it.
/// </summary>
public class ContentFlag
{
    public Guid Id { get; set; }

    /// <summary>
    /// "comment" or "insight".
    /// </summary>
    public required string TargetKind { get; set; }

    public Guid TargetId { get; set; }
    public required string UserId { get; set; }

    /// <summary>
    /// spoiler, abuse, spam, off-topic or wrong.
    /// </summary>
    public required string Reason { get; set; }

    public string? Note { get; set; }
    public bool Resolved { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// What a viewer knows about a show or an episode and wants to pass on ("the first two episodes are slow; it gets good at
/// 3", "watch the 2005 film first"). Others mark it helpful; the most helpful lead.
/// </summary>
public class CommunityInsight : IModeratedPost
{
    public Guid Id { get; set; }
    public Guid ShowId { get; set; }

    /// <summary>
    /// Null for the show as a whole.
    /// </summary>
    public Guid? EpisodeId { get; set; }

    public required string UserId { get; set; }
    public required string DisplayName { get; set; }
    public required string Text { get; set; }
    public bool IsSpoiler { get; set; }

    /// <summary>
    /// As for comments: one of <see cref="HiddenReasons"/>, or null.
    /// </summary>
    public string? HiddenReason { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

public class InsightVote
{
    public Guid InsightId { get; set; }
    public required string UserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// A suggested fix to the catalog's data for a show or an episode. A moderator accepts it (the catalog sync worker then
/// overrides the provider's value, refresh after refresh) or rejects it; an accepted one can be reverted.
/// </summary>
public class Correction
{
    public Guid Id { get; set; }
    public Guid ShowId { get; set; }
    public Guid? EpisodeId { get; set; }

    /// <summary>
    /// show-summary, episode-title, episode-summary, episode-airdate, episode-runtime, or other (not applied).
    /// </summary>
    public required string Field { get; set; }

    /// <summary>
    /// What the page showed when it was suggested, so the moderator sees both.
    /// </summary>
    public string? CurrentValue { get; set; }

    public required string SuggestedValue { get; set; }
    public string? Note { get; set; }

    /// <summary>
    /// The show and episode as the suggester saw them ("Severance · S01E03"), for the queue.
    /// </summary>
    public string? Context { get; set; }

    public required string UserId { get; set; }
    public required string DisplayName { get; set; }

    /// <summary>
    /// pending, accepted, rejected or reverted.
    /// </summary>
    public required string Status { get; set; }

    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// What a moderator did, for the log on the moderation page.
/// </summary>
public class ModerationAction
{
    public Guid Id { get; set; }
    public required string ModeratorId { get; set; }
    public required string ModeratorName { get; set; }

    /// <summary>
    /// restore, remove, accept, reject or revert.
    /// </summary>
    public required string Action { get; set; }

    /// <summary>
    /// "comment", "insight" or "correction".
    /// </summary>
    public required string TargetKind { get; set; }

    public Guid TargetId { get; set; }
    public string? Summary { get; set; }
    public DateTime AtUtc { get; set; }
}

public class Reaction
{
    public required string UserId { get; set; }
    public Guid EpisodeId { get; set; }
    public required string Emoji { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// A user's favourite character of an episode: one per user and episode, naming the catalog's cast member.
/// </summary>
public class CharacterVote
{
    public required string UserId { get; set; }
    public Guid EpisodeId { get; set; }
    public Guid ShowId { get; set; }
    public Guid PersonId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// One "which was better?" answer between two episodes of a show the user watched (episode duels).
/// </summary>
public class EpisodeDuel
{
    public Guid Id { get; set; }
    public required string UserId { get; set; }
    public Guid ShowId { get; set; }
    public Guid WinnerId { get; set; }
    public Guid LoserId { get; set; }
    public DateTime DecidedAtUtc { get; set; }
}
