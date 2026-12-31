using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace TvTracker.UI.Services;

/// <summary>
/// Thrown when the API says the user isn't signed in (or the session expired).
/// </summary>
public sealed class SignInRequiredException() : Exception("Please sign in again.");

/// <summary>
/// Shared HTTP plumbing for the typed API clients: bearer tokens, JSON, 404-as-null,
/// and (on mobile) serving cached responses and queueing changes while offline.
/// </summary>
public abstract class ApiClientBase(
    IHttpClientFactory httpClientFactory, IAccessTokenProvider tokens, IOfflineStore offline, ConnectionState connection, ClientInfo client)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// What is saved for a read the service answered with nothing.
    /// </summary>
    private const string Nothing = "null";

    /// <summary>
    /// GET; returns null on 404. With <paramref name="cacheForOffline"/>, the last response is served when offline.
    /// </summary>
    /// <param name="withPending">Brings a saved answer up to date with the changes still queued, so that what was
    /// done offline shows as done: given the saved answer (null when there is none) and what is waiting.</param>
    /// <param name="slow">A read known to take its time (the data export): it isn't given up on after <see cref="ReadWait"/>.</param>
    protected async Task<T?> GetAsync<T>(string client, string url, CancellationToken ct, bool cacheForOffline = false,
        Func<T?, Waiting, Task<T?>>? withPending = null, bool slow = false)
    {
        var cacheKey = $"{client}:{url}";
        try
        {
            using var response = await SendWaitingAsync(client, HttpMethod.Get, url, null, ct, slow ? null : ReadWait);

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent)
            {
                // "Nothing" is an answer too (not followed, not rated), and is kept as one: without it a page that
                // asks would fail offline for want of a saved answer, though it knew there was nothing to show.
                connection.ReportOnline();
                if (cacheForOffline && offline.IsEnabled)
                {
                    await offline.StoreResponseAsync(cacheKey, Nothing);
                }
                return default;
            }
            await EnsureSuccessAsync(response);

            var json = await response.Content.ReadAsStringAsync(ct);
            connection.ReportOnline();

            if (cacheForOffline && offline.IsEnabled)
            {
                await offline.StoreResponseAsync(cacheKey, json);
            }

            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null && offline.IsEnabled)
        {
            // Whatever was asked for: a page that keeps nothing still says why it is empty.
            connection.ReportOffline();
            if (!cacheForOffline)
            {
                throw;
            }
            var json = await offline.GetResponseAsync(cacheKey);
            var saved = json is null ? default : JsonSerializer.Deserialize<T>(json, JsonOptions);
            if (withPending is not null)
            {
                saved = await withPending(saved, new Waiting([.. (await offline.GetQueueAsync()).Select(c => c.Request)], offline, DateTimeOffset.UtcNow));
            }
            // Never asked while there was a connection, and nothing queued says what it would be: there is no answer.
            if (json is null && saved is null)
            {
                throw;
            }
            return saved;
        }
    }

    /// <summary>
    /// Sends a change and returns the response body (or null). With <paramref name="queueIfOffline"/>, a change made
    /// while offline is queued and replayed later; the method then returns null.
    /// </summary>
    /// <param name="onSent">Run once the service has taken the change, with its answer, and not for one queued: where
    /// a client brings the answer saved for the matching read up to date (<see cref="ResaveAsync"/>).</param>
    protected async Task<TResult?> SendAsync<TResult>(string client, HttpMethod method, string url, object? body, CancellationToken ct, bool queueIfOffline = false,
        Func<TResult?, Task>? onSent = null)
    {
        var (result, sent) = await SendOrQueueAsync<TResult>(client, method, url, body, queueIfOffline, ct);
        if (sent && onSent is not null)
        {
            await onSent(result);
        }
        return result;
    }

    /// <summary>
    /// Rewrites the answer saved for a read after a change the service took, so that a page opened offline later
    /// shows the change and not the answer from before it (a show as not followed, though it was followed since).
    /// Given what is saved, null for nothing or never read.
    /// </summary>
    protected async Task ResaveAsync<T>(string client, string url, Func<T?, T?> changed)
    {
        if (!offline.IsEnabled)
        {
            return;
        }
        var key = $"{client}:{url}";
        var was = await offline.GetResponseAsync(key) is { } json ? JsonSerializer.Deserialize<T>(json, JsonOptions) : default;
        await offline.StoreResponseAsync(key, JsonSerializer.Serialize(changed(was), JsonOptions));
    }

    private async Task<(TResult? Result, bool Sent)> SendOrQueueAsync<TResult>(string client, HttpMethod method, string url, object? body, bool queueIfOffline, CancellationToken ct)
    {
        var json = body is null ? null : JsonSerializer.Serialize(body, body.GetType(), JsonOptions);
        try
        {
            using var response = await SendWaitingAsync(client, method, url, json, ct);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return (default, false);
            }
            await EnsureSuccessAsync(response);
            connection.ReportOnline();

            if (response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0)
            {
                return (default, true);
            }

            return (await response.Content.ReadFromJsonAsync<TResult>(JsonOptions, ct), true);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null && queueIfOffline && offline.IsEnabled)
        {
            connection.ReportOffline();
            await offline.EnqueueAsync(new PendingRequest(client, method.Method, url, json, DateTimeOffset.UtcNow));
            connection.SetPending((await offline.GetQueueAsync()).Count);
            return (default, false);
        }
    }

    protected Task SendAsync(string client, HttpMethod method, string url, object? body, CancellationToken ct, bool queueIfOffline = false, Func<Task>? onSent = null) =>
        SendAsync<JsonElement?>(client, method, url, body, ct, queueIfOffline, onSent is null ? null : _ => onSent());

    /// <summary>
    /// Replays a queued offline change. Used by the mobile app's sync service.
    /// </summary>
    public async Task<Replayed> ReplayAsync(PendingRequest pending, CancellationToken ct)
    {
        using var request = await CreateRequestAsync(new HttpMethod(pending.Method), pending.Url, pending.Body, ct);
        using var response = await httpClientFactory.CreateClient(ApiClients.For(pending.Client)).SendAsync(request, ct);

        if (response.StatusCode is HttpStatusCode.Unauthorized)
        {
            throw new SignInRequiredException();
        }
        // A 429 (a long queue replayed at once), a timeout or a service in trouble keeps it, and the rest after it, for
        // the next try.
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500)
        {
            return Replayed.Later;
        }
        // Taking away what is already gone is done. Any other 4xx means the change no longer applies (the list was
        // deleted, the plan has no room): it leaves the queue, and the person is told.
        return response.IsSuccessStatusCode || (response.StatusCode == HttpStatusCode.NotFound && pending.Method == "DELETE")
            ? Replayed.Done
            : Replayed.Refused;
    }

    /// <summary>
    /// Sends a request. A change (anything but a GET) answered 429 (a rate limit, ClientRateLimiting) waits the
    /// Retry-After it gives and is tried again, up to <see cref="RateLimitRetries"/> times, so a long run of changes (a
    /// history import's statuses) slows down instead of failing. A read fails at once instead: a page or a search box
    /// waiting half a minute is worse than an error, and its answer would arrive after newer ones. A wait longer than
    /// <see cref="MaxRateLimitWait"/> is left to the caller.
    /// </summary>
    private async Task<HttpResponseMessage> SendWaitingAsync(string client, HttpMethod method, string url, string? json, CancellationToken ct, TimeSpan? limit = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = await CreateRequestAsync(method, url, json, ct);
            var response = await SendWithinAsync(client, request, limit, ct);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || method == HttpMethod.Get || attempt == RateLimitRetries
                || RetryAfter(response, DateTimeOffset.UtcNow) is not { } wait || wait > MaxRateLimitWait)
            {
                return response;
            }
            response.Dispose();
            await Task.Delay(wait, ct);
        }
    }

    /// <summary>
    /// How long a page waits for a read before it says the service can't be reached (or, on the phone, shows what it
    /// saved). A service that has stopped answering would otherwise hold the page for as long as the host's own limit:
    /// 30 seconds on the web, 100 on the phone. A change isn't cut short: it may have been made.
    /// </summary>
    protected virtual TimeSpan ReadWait => TimeSpan.FromSeconds(10);

    /// <summary>
    /// Sends a request; one with no answer in time (<paramref name="limit"/>, or the client's own) fails as one that
    /// never got through does. Getting the token is outside the limit: a refresh cut off half way could lose the session.
    /// </summary>
    private async Task<HttpResponseMessage> SendWithinAsync(string client, HttpRequestMessage request, TimeSpan? limit, CancellationToken ct)
    {
        using var timed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (limit is { } wait)
        {
            timed.CancelAfter(wait);
        }
        try
        {
            return await httpClientFactory.CreateClient(client).SendAsync(request, timed.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException($"{client} didn't answer in time.", ex);
        }
    }

    internal const int RateLimitRetries = 3;
    internal static readonly TimeSpan MaxRateLimitWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a 429 asks to wait: its seconds, or until its date, never less than nothing (a date already past, or a
    /// clock a little ahead of the server's, means now).
    /// </summary>
    internal static TimeSpan? RetryAfter(HttpResponseMessage response, DateTimeOffset now) =>
        (response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date is { } at ? at - now : null)) is { } wait
            ? wait < TimeSpan.Zero ? TimeSpan.Zero : wait
            : null;

    private async Task<HttpRequestMessage> CreateRequestAsync(HttpMethod method, string url, string? json, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, url);
        var token = await tokens.GetAccessTokenAsync(ct);
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (client.Address is { } address)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", address);
        }
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new SignInRequiredException();
        }

        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException(
                $"{(int)response.StatusCode} {response.ReasonPhrase}: {Truncate(detail)}", null, response.StatusCode);
        }
    }

    private static string Truncate(string s) => s.Length > 1000 ? s[..1000] : s;
}

/// <summary>
/// What a saved answer is brought up to date from while offline: the changes still queued, oldest first, and the
/// other answers the phone has saved (a show's title for one followed offline, a season's episodes for what is next).
/// </summary>
public sealed class Waiting(IReadOnlyList<PendingRequest> queue, IOfflineStore saved, DateTimeOffset now)
{
    public IReadOnlyList<PendingRequest> Queue => queue;

    /// <summary>
    /// When the saved answer is being read: what has aired is judged by it, as the service judges by its own clock.
    /// </summary>
    public DateTimeOffset Now => now;

    /// <summary>
    /// The answer saved for a read, as its client asked for it; null when it was never read, or answered nothing.
    /// </summary>
    public async Task<T?> SavedAsync<T>(string client, string url) where T : class =>
        await saved.GetResponseAsync($"{client}:{url}") is { } json ? JsonSerializer.Deserialize<T>(json, ApiClientBase.JsonOptions) : null;
}

/// <summary>
/// What became of a queued change sent again: done, refused by the service for good, or to be tried later.
/// </summary>
public enum Replayed
{
    Done,
    Refused,
    Later
}

/// <summary>
/// Whether the last API call reached the server, and what is still to be told about changes made offline; the
/// layout's banner shows it (<c>ConnectionBanner</c>). The phone keeps one for the whole app, so that what its
/// background sync finds is seen on the page. It also says when the member's sign-in ended by itself.
/// </summary>
public sealed class ConnectionState
{
    public bool IsOffline { get; private set; }

    /// <summary>
    /// Changes made offline that are still waiting to be sent.
    /// </summary>
    public int Pending { get; private set; }

    /// <summary>
    /// Changes made offline that the service wouldn't take when they were sent, until the person has seen so.
    /// </summary>
    public int Refused { get; private set; }

    /// <summary>
    /// The sign-in ended without the member signing out (it ran out, or was ended elsewhere). The host says so as it
    /// makes them a signed-out visitor, so the page shows what a visitor sees and the banner says why.
    /// </summary>
    public bool SessionEnded { get; private set; }

    public event Action? Changed;

    public void ReportSessionEnded() => SetSessionEnded(true);

    /// <summary>
    /// Signed in again, or signed out on purpose.
    /// </summary>
    public void ClearSessionEnded() => SetSessionEnded(false);

    private void SetSessionEnded(bool ended)
    {
        if (SessionEnded != ended)
        {
            SessionEnded = ended;
            Changed?.Invoke();
        }
    }

    public void ReportOnline() => Set(false);

    public void ReportOffline() => Set(true);

    public void SetPending(int count)
    {
        if (Pending != count)
        {
            Pending = count;
            Changed?.Invoke();
        }
    }

    public void ReportRefused(int count)
    {
        if (count > 0)
        {
            Refused += count;
            Changed?.Invoke();
        }
    }

    public void DismissRefused()
    {
        if (Refused != 0)
        {
            Refused = 0;
            Changed?.Invoke();
        }
    }

    private void Set(bool offline)
    {
        if (IsOffline != offline)
        {
            IsOffline = offline;
            Changed?.Invoke();
        }
    }
}
