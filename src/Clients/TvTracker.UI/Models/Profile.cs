namespace TvTracker.UI.Models;

// Identity

/// <param name="Avatar">The picture to show (see <c>Avatar.razor</c>): the kept one's path, else null.</param>
/// <param name="AvatarUrl">The address their picture was fetched from, when they gave one. Never loaded by a client.</param>
/// <param name="AvatarUploaded">Whether they have a picture kept by Identity (uploaded, or fetched from <paramref name="AvatarUrl"/>).</param>
public record Profile(string UserId, string DisplayName, string? Email, string? AvatarUrl, string TimeZone, string Region, string Language,
    string? Avatar = null, bool AvatarUploaded = false);
