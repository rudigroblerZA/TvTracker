namespace TvTracker.Tests;

/// <summary>
/// What every test can say without naming it (a static using in tests/Directory.Build.props).
/// </summary>
internal static class TestRun
{
    /// <summary>
    /// Cancelled when the test run is: passed to whatever takes a token, so a run that is stopped stops.
    /// </summary>
    public static CancellationToken Ct => TestContext.Current.CancellationToken;
}
