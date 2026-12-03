namespace TvTracker.UI.Services;

/// <summary>
/// Sends the changes made offline once there is a connection, oldest first, and keeps <see cref="ConnectionState"/>
/// saying how many wait and how many the service wouldn't take. The phone's sync service calls it when the
/// connection returns, at start-up and, while changes wait, every so often.
/// </summary>
public sealed class OfflineChanges(IOfflineStore store, TrackingClient api, ConnectionState connection)
{
    /// <summary>
    /// Counts what is waiting, without sending any of it: for the banner, before there is a connection to send on.
    /// </summary>
    public async Task<int> CountAsync()
    {
        var count = (await store.GetQueueAsync()).Count;
        connection.SetPending(count);
        return count;
    }

    /// <summary>
    /// Sends what is waiting and returns how many are left: none when all were sent or refused, the rest when the
    /// service asked for a later try or couldn't be reached. Throws <see cref="SignInRequiredException"/> when the
    /// session has ended; the queue is kept for after the next sign-in.
    /// </summary>
    public async Task<int> SendAsync(CancellationToken ct = default)
    {
        var queue = await store.GetQueueAsync();
        var left = queue.Count;
        connection.SetPending(left);
        var refused = 0;
        try
        {
            foreach (var change in queue)
            {
                // Any client can send it again: the request names its own.
                var outcome = await api.ReplayAsync(change.Request, ct);
                connection.ReportOnline();
                if (outcome == Replayed.Later)
                {
                    break;
                }
                await store.RemoveAsync(change);
                connection.SetPending(--left);
                refused += outcome == Replayed.Refused ? 1 : 0;
            }
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null)
        {
            // No connection after all. What was sent is out of the queue; the rest keeps its order.
            connection.ReportOffline();
        }
        finally
        {
            connection.ReportRefused(refused);
        }
        return left;
    }
}
