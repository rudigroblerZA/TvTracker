namespace TvTracker.UI.Models;

/// <summary>
/// The weekly digest as it would go out now (Social.API).
/// </summary>
public record DigestPreview(string Subject, IReadOnlyList<DigestSection> Sections);
