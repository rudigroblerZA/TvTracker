using Identity.API.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Identity.UnitTests;

/// <summary>
/// The start-up seeders' retry: it comes back when the work goes through, and stops quietly when the service does.
/// </summary>
public class KeycloakRetryTests
{
    [Fact]
    public async Task Work_that_goes_through_runs_once()
    {
        var runs = 0;

        await KeycloakRetry.RunAsync(NullLogger.Instance, "seed the realm", () => { runs++; return Task.CompletedTask; }, TestContext.Current.CancellationToken);

        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task A_failure_while_stopping_is_passed_on_not_retried()
    {
        using var stopping = new CancellationTokenSource();
        var runs = 0;

        await Assert.ThrowsAsync<HttpRequestException>(() => KeycloakRetry.RunAsync(NullLogger.Instance, "seed the realm", () =>
        {
            runs++;
            stopping.Cancel();
            throw new HttpRequestException("Keycloak is going away.");
        }, stopping.Token));

        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task Stopping_during_the_wait_ends_the_retry()
    {
        using var stopping = new CancellationTokenSource();
        var runs = 0;

        var run = KeycloakRetry.RunAsync(NullLogger.Instance, "seed the realm", () =>
        {
            runs++;
            throw new HttpRequestException("Keycloak is still starting.");
        }, stopping.Token);
        stopping.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(1, runs);
    }
}
