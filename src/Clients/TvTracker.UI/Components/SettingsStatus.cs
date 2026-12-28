using TvTracker.UI.Services;

namespace TvTracker.UI.Components;

/// <summary>
/// What became of the last thing done on the Settings page, said once at the top of it whichever section did it:
/// the page hands this to its sections, and they read and change through it.
/// </summary>
public sealed class SettingsStatus
{
    public string? Error { get; private set; }

    public string? Saved { get; private set; }

    /// <summary>
    /// Raised when either changes, for the page to draw them.
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// A section's first read. A failure is said; what is already said stays, since the sections read side by side.
    /// </summary>
    public async Task LoadAsync(Func<Task> read)
    {
        try
        {
            await read();
        }
        catch (Exception ex) when (ex is HttpRequestException or SignInRequiredException)
        {
            Fail(ErrorNotice.Describe(ex));
        }
    }

    /// <summary>
    /// A change the member asked for: what was said before goes, and its failure is said, as
    /// <paramref name="validationHint"/> when the service found what was sent wrong. When all it found wrong is
    /// <paramref name="explainedField"/>, whose reasons only the service knows, its own words are said instead.
    /// </summary>
    public async Task RunAsync(Func<Task> change, string? validationHint = null, string? explainedField = null)
    {
        (Error, Saved) = (null, null);
        try
        {
            await change();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.BadRequest && validationHint is not null)
        {
            Error = (explainedField is null ? null : ErrorNotice.OnlyProblemWith(explainedField, ex)) ?? validationHint;
        }
        catch (Exception ex) when (ex is HttpRequestException or SignInRequiredException)
        {
            Error = ErrorNotice.Describe(ex);
        }
        Changed?.Invoke();
    }

    public void Say(string saved)
    {
        Saved = saved;
        Changed?.Invoke();
    }

    public void Fail(string error)
    {
        Error = error;
        Changed?.Invoke();
    }
}
