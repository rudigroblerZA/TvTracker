using System.Net;
using System.Net.Http.Json;
using Financials.API.Apis;
using Financials.API.Services;
using Microsoft.EntityFrameworkCore;
using TvTracker.IntegrationEvents;

namespace Financials.IntegrationTests;

/// <summary>
/// Affiliate programs where the development test network runs (<see cref="TestNetworkApp"/>): the starter programs an
/// admin can add, and test programs, which take the network's link and key and so can be clicked and sold through.
/// The tests add to one table of programs, so each says what it relies on being there.
/// </summary>
public sealed class AffiliateTestNetworkApiTests : IClassFixture<TestNetworkApp>, IDisposable
{
    private const string Programs = "/api/v1/affiliates/programs";

    private readonly TestNetworkApp app;
    private readonly HttpClient admin;

    public AffiliateTestNetworkApiTests(TestNetworkApp app)
    {
        this.app = app;
        admin = app.Admin();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => admin.Dispose();

    [Fact]
    public async Task Starter_programs_are_added_once_for_each_main_service_that_has_no_program_of_its_own()
    {
        using var own = await admin.PutAsJsonAsync($"{Programs}/hulu-deal",
            new SaveAffiliateProgramRequest(["hulu"], [], "https://hulu.example/?u={url}&c={click}", "a-key-the-network-sends", "USD", Test: false), Ct);
        app.Bus.Clear();

        using var first = await admin.PostAsync($"{Programs}/starters", null, Ct);
        using var again = await admin.PostAsync($"{Programs}/starters", null, Ct);

        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(StarterPrograms.All.Count - 1, await FinancialsApp.ReadAsync<int>(first));
        Assert.Equal(0, await FinancialsApp.ReadAsync<int>(again));
        var page = await FinancialsApp.GetAsync<AffiliateProgramsDto>(admin, Programs);
        var starters = page.Programs.Where(p => p.Name.EndsWith("-test", StringComparison.Ordinal)).ToList();
        Assert.Equal(StarterPrograms.All.Where(s => s.Service != "Hulu").Select(s => s.Name).Order(), starters.Select(p => p.Name).Order());
        Assert.All(starters, p => Assert.Equal((true, true, true, "", false, "USD"), (p.Test, p.Enabled, p.Usable, p.Template, p.HasPostbackKey, p.Currency)));
        // The catalog is told each time, so the links it builds follow.
        var told = app.Bus.Of<AffiliateProgramsChangedIntegrationEvent>().ToList();
        Assert.Equal(2, told.Count);
        Assert.Contains(told[^1].Programs, p => p.Name == "netflix-test" && p.Template.Contains("/dev/affiliate-network?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_test_networks_catch_all_is_listed_with_the_programs_settings_cant_change_and_never_its_key()
    {
        using var list = await admin.GetAsync(Programs, Ct);
        var body = await list.Content.ReadAsStringAsync(Ct);
        var page = (await list.Content.ReadFromJsonAsync<AffiliateProgramsDto>(Ct))!;

        Assert.True(page.TestNetwork);
        Assert.Equal(["configured-prime", AffiliateNetworks.TestNetworkName], page.Others.Select(p => p.Name));
        var network = page.Others[^1];
        Assert.Equal((AffiliateSources.TestNetwork, true, true), (network.Source, network.Test, network.Valid));
        Assert.Equal(["*"], network.Services);
        Assert.DoesNotContain(TestNetworkApp.NetworkKey, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_test_program_is_usable_and_takes_a_sale_reported_with_the_test_networks_key()
    {
        var name = $"prog-{Guid.NewGuid():N}"[..24];
        using var saved = await admin.PutAsJsonAsync($"{Programs}/{name}", new SaveAffiliateProgramRequest(["Mubi"], [], null, null, "USD", Test: true), Ct);
        var click = await app.ClickAsync(name, service: "Mubi");

        using var wrongKey = await app.Visitor.GetAsync($"/api/v1/affiliates/postback/{name}?click={click}&amount=2&key=not-the-networks-key", Ct);
        using var answer = await app.Visitor.GetAsync($"/api/v1/affiliates/postback/{name}?click={click}&amount=2&key={TestNetworkApp.NetworkKey}", Ct);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.True(Assert.Single((await FinancialsApp.GetAsync<AffiliateProgramsDto>(admin, Programs)).Programs, p => p.Name == name).Usable);
        Assert.Equal(HttpStatusCode.NotFound, wrongKey.StatusCode);
        Assert.Equal("ok", await FinancialsApp.ReadAsync<string>(answer));
    }

    [Fact]
    public async Task The_test_networks_own_name_cant_be_taken_or_deleted()
    {
        using var saved = await admin.PutAsJsonAsync($"{Programs}/{AffiliateNetworks.TestNetworkName}",
            new SaveAffiliateProgramRequest(["Netflix"], [], null, null, "USD", Test: true), Ct);
        using var deleted = await admin.DeleteAsync($"{Programs}/{AffiliateNetworks.TestNetworkName}", Ct);

        Assert.Equal("That name is the test network's own.", await FinancialsApp.ProblemAsync(saved, "program"));
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        Assert.Contains((await FinancialsApp.GetAsync<AffiliateProgramsDto>(admin, Programs)).Others, p => p.Name == AffiliateNetworks.TestNetworkName);
    }
}
