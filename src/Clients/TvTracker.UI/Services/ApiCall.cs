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
}
