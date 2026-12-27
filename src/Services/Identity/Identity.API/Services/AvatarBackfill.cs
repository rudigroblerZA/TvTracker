using Identity.API.Apis;
using Identity.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.Persistence;

namespace Identity.API.Services;

/// <summary>
/// Fetches the pictures of members who gave an address before pictures were fetched and kept here, so theirs shows
/// again without their saving their profile. Shortly after each start it goes through the profiles with an address and
/// no picture, one at a time (<see cref="AvatarFetcher"/>); one it fetched is not among them again, so once all are
/// done this is a single query. One that can't be fetched keeps its address and is tried at the next start: the site
/// may only have been down, and the member's own next save forgets it if it still can't be.
/// </summary>
public sealed partial class AvatarBackfill(IServiceScopeFactory scopes, TimeProvider time, ILogger<AvatarBackfill> logger) : BackgroundService
{
    /// <summary>
    /// Lets the service, and those that hear of a changed profile, get going first.
    /// </summary>
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(FirstDelay, time, stoppingToken);
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            BackfillFailed(logger, ex);
        }
    }

    /// <summary>
    /// One pass over them all.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        List<string> waiting;
        await using (var scope = scopes.CreateAsyncScope())
        {
            waiting = await scope.ServiceProvider.GetRequiredService<IdentityContext>().Profiles
                .Where(p => p.AvatarUrl != null && p.AvatarVersion == null).OrderBy(p => p.UserId).Select(p => p.UserId).ToListAsync(ct);
        }
        if (waiting.Count == 0)
        {
            return;
        }

        var kept = 0;
        foreach (var userId in waiting)
        {
            try
            {
                kept += await FetchAsync(userId, ct) ? 1 : 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // The member's own change at the same moment, say, or a slow broker. The others still get theirs.
                PictureFailed(logger, ex, userId);
            }
        }
        BackfillDone(logger, kept, waiting.Count);
    }

    private async Task<bool> FetchAsync(string userId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityContext>();
        var address = await db.Profiles.Where(p => p.UserId == userId).Select(p => p.AvatarUrl).SingleOrDefaultAsync(ct);
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url))
        {
            return false;
        }
        var fetched = await scope.ServiceProvider.GetRequiredService<AvatarFetcher>().FetchAsync(url, ct);
        if (fetched.Bytes is not { } bytes || fetched.ContentType is not { } contentType)
        {
            return false;
        }

        // Read only now: the member may have given another picture, or gone, while this one was on its way.
        var profile = await db.Profiles.SingleOrDefaultAsync(p => p.UserId == userId && p.AvatarUrl == address && p.AvatarVersion == null, ct);
        if (profile is null)
        {
            return false;
        }
        var now = time.GetUtcNow();
        // Added, never put over one: a picture that got in since that look has the row, which fails this save whole.
        db.Avatars.Add(new ProfileAvatar { UserId = userId, ContentType = contentType, Bytes = bytes, UpdatedAtUtc = now.UtcDateTime });
        profile.AvatarVersion = now.ToUnixTimeMilliseconds();
        await ProfileApi.SaveProfileAsync(profile, db, scope.ServiceProvider.GetRequiredService<IIntegrationEventOutbox>(), now, ct);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't look for pictures to fetch; trying again at the next start")]
    private static partial void BackfillFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't keep the picture of {UserId}")]
    private static partial void PictureFailed(ILogger logger, Exception exception, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fetched {Kept} of {Waiting} pictures whose addresses were given before pictures were kept here")]
    private static partial void BackfillDone(ILogger logger, int kept, int waiting);
}
