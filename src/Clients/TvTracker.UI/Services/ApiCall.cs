using TvTracker.UI.Components;

namespace TvTracker.UI.Services;

/// <summary>
/// A call to the services made from a page, with what a page does when one fails: say why, in words, where the
/// page shows its errors.
/// </summary>
public static class ApiCall
{
    /// <summary>
    /// Runs <paramref name="call"/>. Null when it went through; otherwise what went wrong, as
    /// <see cref="ErrorNotice.Describe"/> puts it, for the page's notice. Only what a service call fails with is
    /// caught (no connection, a refusal, a session that has ended): anything else is a bug and is thrown on.
    /// </summary>
    public static async Task<string?> TryAsync(Func<Task> call)
    {
        try
        {
            await call();
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or SignInRequiredException)
        {
            return ErrorNotice.Describe(ex);
        }
    }

    /// <summary>
    /// Loads what a page is about. The answer and nothing to say when there is one; otherwise no answer and what
    /// to say in the page's notice: why the call failed (as <see cref="TryAsync"/> puts it), or
    /// <paramref name="unavailable"/> when the service had nothing to give (a 404 the clients read as null, as when
    /// its side of the feature is off). So a page is never left waiting on an answer that isn't coming.
    /// </summary>
    public static async Task<(T? Value, string? Error)> LoadAsync<T>(Func<Task<T?>> load, string unavailable) where T : class
    {
        T? value = null;
        var error = await TryAsync(async () => value = await load());
        return error is not null ? (null, error) : (value, value is null ? unavailable : null);
    }

    /// <summary>
    /// Runs <paramref name="call"/> for something the page works without (an extra section, a hint, a filter): true
    /// when it went through. When it fails as a service call does (no connection, a refusal, a session that has
    /// ended), false, and nothing is said: the page carries on without it, and its own calls say what is wrong.
    /// Anything else is a bug and is thrown on.
    /// </summary>
    public static async Task<bool> OptionalAsync(Func<Task> call)
    {
        try
        {
            await call();
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or SignInRequiredException)
        {
            return false;
        }
    }

    /// <summary>
    /// What <paramref name="load"/> answers, for something the page works without; null when it fails as a service
    /// call does (see <see cref="OptionalAsync(Func{Task})"/>), as when there is nothing to show.
    /// </summary>
    public static async Task<T?> OptionalAsync<T>(Func<Task<T?>> load) where T : class
    {
        try
        {
            return await load();
        }
        catch (Exception ex) when (ex is HttpRequestException or SignInRequiredException)
        {
            return null;
        }
    }
}
