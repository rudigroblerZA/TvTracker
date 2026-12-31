namespace TvTracker.UI.Services;

/// <summary>
/// What a failed renewal of the phone app's sign-in means. Only the sign-in server saying no ends it. Anything else
/// (the server restarting, a proxy's error page, a connection that dropped half way) says nothing about the member, who
/// stays signed in and is served as without a connection until a renewal gets through.
/// </summary>
public static class SignInRenewal
{
    /// <summary>
    /// The token endpoint's own refusals (RFC 6749, 5.2). The client library gives these as they are, and for any other
    /// failure the HTTP status in words ("Bad Gateway") or the exception's message.
    /// </summary>
    private static readonly HashSet<string> Refusals = ["invalid_grant", "invalid_client", "unauthorized_client"];

    public static bool IsRefused(string? error) => error is not null && Refusals.Contains(error);
}

/// <summary>
/// One renewal for everyone who needs it, and no long wait when the sign-in server doesn't answer: a page asks for
/// several things at once, and each would otherwise wait for its own.
/// <list type="bullet">
/// <item><b>Shared:</b> callers that come while a renewal is under way wait for that one.</item>
/// <item><b><see cref="Wait"/> at most:</b> then they fail as without a connection. The renewal itself isn't stopped: the
/// server may have answered it with a new refresh token, which has to be kept.</item>
/// <item><b>Remembered:</b> for <see cref="Pause"/> after a failure the next callers fail at once.</item>
/// </list>
/// </summary>
/// <typeparam name="T">What a renewal gives.</typeparam>
public sealed class SharedRenewal<T>(TimeProvider time)
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(8);

    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);

    private readonly Lock gate = new();
    private TaskCompletionSource<T>? underWay;
    private DateTimeOffset? failedAt;

    /// <param name="renew">Throws <see cref="HttpRequestException"/> when the server couldn't say, as this does.</param>
    public async Task<T> RunAsync(Func<Task<T>> renew)
    {
        TaskCompletionSource<T> renewal;
        var mine = false;
        lock (gate)
        {
            if (failedAt is { } at && time.GetUtcNow() - at < Pause)
            {
                throw new HttpRequestException("The sign-in server didn't answer a moment ago.");
            }
            if (underWay is not { Task.IsCompleted: false })
            {
                underWay = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
                mine = true;
            }
            renewal = underWay;
        }
        if (mine)
        {
            _ = FinishAsync(renewal, renew);
        }
        try
        {
            var renewed = await renewal.Task.WaitAsync(Wait, time);
            lock (gate)
            {
                failedAt = null;
            }
            return renewed;
        }
        catch (Exception ex) when (ex is TimeoutException or HttpRequestException)
        {
            lock (gate)
            {
                failedAt = time.GetUtcNow();
            }
            throw ex as HttpRequestException ?? new HttpRequestException("The sign-in server didn't answer in time.", ex);
        }
    }

    private static async Task FinishAsync(TaskCompletionSource<T> renewal, Func<Task<T>> renew)
    {
        try
        {
            renewal.SetResult(await renew());
        }
        catch (Exception ex)
        {
            renewal.SetException(ex);
            // Seen: everyone may have stopped waiting by now.
            _ = renewal.Task.Exception;
        }
    }
}
