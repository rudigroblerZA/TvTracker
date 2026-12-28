using System.Text.Json.Nodes;

namespace Identity.UnitTests;

/// <summary>
/// The realm every new Keycloak starts from, a deployment's included (<c>TvTracker.AppHost/Realms</c>).
/// </summary>
public class RealmFileTests
{
    [Fact]
    public async Task People_are_sent_back_only_to_this_machine_or_the_app()
    {
        // A deployment's own address is added as it starts (AllowRedirectAsync). One written here would be trusted by
        // every deployment, whoever has it.
        var realm = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "tvtracker-realm.json"), Ct))!;

        var addresses = realm["clients"]!.AsArray()
            .SelectMany(c => (c!["redirectUris"]?.AsArray().Select(r => r!.GetValue<string>()) ?? [])
                .Concat((c["attributes"]?["post.logout.redirect.uris"]?.GetValue<string>() ?? "").Split("##", StringSplitOptions.RemoveEmptyEntries)))
            .ToList();

        Assert.NotEmpty(addresses);
        Assert.All(addresses, a => Assert.Matches("^(https?://localhost:[0-9]+/|tvtracker://)", a));
    }
}
