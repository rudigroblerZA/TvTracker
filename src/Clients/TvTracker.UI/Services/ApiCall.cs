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
