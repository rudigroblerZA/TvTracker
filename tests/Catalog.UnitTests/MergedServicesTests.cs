using System.Text.RegularExpressions;
using TvTracker.IntegrationEvents;

namespace Catalog.UnitTests;

/// <summary>
/// A service that became part of another is named in two places: <see cref="MergedServices.Queues"/>, by which its
/// queue is taken over and its dead letters replayed, and <c>scripts/deploy.sh</c>, which stops its container and
/// drops its database. One without the other leaves a queue filling or a database behind, so they must agree.
/// </summary>
public sealed partial class MergedServicesTests
{
    [Fact]
    public void The_deploy_script_names_the_services_whose_queues_are_taken_over_and_no_others()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "deploy.sh"));
        var list = MergedServicesLine().Match(script);
        Assert.True(list.Success, "scripts/deploy.sh no longer has a merged_services=\"old:into ...\" line.");

        // "notifications:social" is the Notifications.API queue, taken over by Social.API's.
        var inScript = list.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split(':'))
            .ToDictionary(pair => Queue(pair[0]), pair => Queue(pair[1]));

        Assert.Equal(MergedServices.Queues.OrderBy(q => q.Key), inScript.OrderBy(q => q.Key));
    }

    private static string Queue(string service) => $"{char.ToUpperInvariant(service[0])}{service[1..]}.API";

    [GeneratedRegex("^merged_services=\"([a-z: ]+)\"$", RegexOptions.Multiline)]
    private static partial Regex MergedServicesLine();
}
