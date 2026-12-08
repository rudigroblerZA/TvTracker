using System.Net;
using System.Net.Http.Json;
using Financials.API.Apis;
using Financials.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker;
using TvTracker.IntegrationEvents;

namespace Financials.IntegrationTests;

/// <summary>
/// The affiliate programs an admin sets up in Settings, asked over HTTP (<see cref="FinancialsApp"/>): who may see
/// and change them, what a saved program is stored as, what is refused and why, and that Catalog.API is told of each
/// change. No test network runs here, so test programs can be kept but not used. Each test saves programs under names
/// of its own.
/// </summary>
public sealed class AffiliateProgramsApiTests : IClassFixture<FinancialsApp>, IDisposable
{
    private const string Programs = "/api/v1/affiliates/programs";
    private const string Template = "https://net.example/c?u={url}&sub={click}";
    private const string Key = "a-key-the-network-sends";

    private readonly FinancialsApp app;
    private readonly HttpClient admin;
    private readonly HttpClient member;

    public AffiliateProgramsApiTests(FinancialsApp app)
    {
        this.app = app;
        admin = app.Admin();
        member = app.ClientFor($"member-{Guid.NewGuid():N}", "Ines");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        admin.Dispose();
        member.Dispose();
    }

    private static string NewName() => $"prog-{Guid.NewGuid():N}"[..24];

    private static SaveAffiliateProgramRequest Program(string? template = Template, string? key = Key, string? currency = "USD", bool test = false,
        bool enabled = true, bool isNew = false, IReadOnlyList<string>? services = null, IReadOnlyList<string>? regions = null) =>
        new(services ?? ["Netflix"], regions ?? [], template, key, currency, test, enabled, isNew);

    private Task<HttpResponseMessage> SaveAsync(string name, SaveAffiliateProgramRequest program) =>
        admin.PutAsJsonAsync($"{Programs}/{Uri.EscapeDataString(name)}", program, Ct);

    private async Task<AffiliateProgramRecord?> StoredAsync(string name)
    {
        await using var db = app.Context();
        return await db.AffiliatePrograms.AsNoTracking().SingleOrDefaultAsync(p => p.Name == name, Ct);
    }

    // --- Who may ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_visitor_is_asked_to_sign_in_and_a_member_is_told_there_is_nothing_there()
    {
        var name = NewName();
        (HttpMethod Method, string Url)[] routes =
        [
            (HttpMethod.Get, Programs), (HttpMethod.Put, $"{Programs}/{name}"), (HttpMethod.Delete, $"{Programs}/{name}"),
            (HttpMethod.Post, $"{Programs}/starters"), (HttpMethod.Get, "/api/v1/affiliates/report")
        ];

        foreach (var (method, url) in routes)
        {
            using var asVisitor = await app.Visitor.SendAsync(Request(method, url), Ct);
            using var asMember = await member.SendAsync(Request(method, url), Ct);

            Assert.Equal((url, HttpStatusCode.Unauthorized), (url, asVisitor.StatusCode));
            Assert.Equal((url, HttpStatusCode.NotFound), (url, asMember.StatusCode));
        }
        Assert.Null(await StoredAsync(name));

        static HttpRequestMessage Request(HttpMethod method, string url) =>
            new(method, url) { Content = method == HttpMethod.Put ? JsonContent.Create(Program()) : null };
    }

    [Fact]
    public async Task With_affiliate_links_switched_off_the_programs_and_the_report_are_gone_for_an_admin_too()
    {
        app.Off.Add(FeatureFlags.Affiliates);
        try
        {
            using var fresh = app.Admin();
            using var list = await fresh.GetAsync(Programs, Ct);
            using var report = await fresh.GetAsync("/api/v1/affiliates/report", Ct);

            Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, report.StatusCode);
        }
        finally
        {
            app.Off.Remove(FeatureFlags.Affiliates);
        }
    }

    // --- Saving -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_saved_program_is_stored_tidied_listed_without_its_key_and_sent_on_to_the_catalog()
    {
        var name = NewName();
        var now = app.Time.GetUtcNow();
        app.Bus.Clear();

        using var saved = await SaveAsync(name.ToUpperInvariant(), Program(
            template: $"  {Template} ", key: $"  {Key}  ", currency: " usd ", services: [" Netflix ", "netflix", " "], regions: [" us ", "US", "gb"]));

        Assert.Equal(name, await FinancialsApp.ReadAsync<string>(saved));
        var row = await StoredAsync(name);
        Assert.NotNull(row);
        Assert.Equal(["Netflix"], row.Services);
        Assert.Equal(["US", "GB"], row.Regions);
        Assert.Equal((Template, Key, "USD", false, true), (row.Template, row.PostbackKey, row.Currency, row.Test, row.Enabled));
        Assert.Equal((now.UtcDateTime, now.UtcDateTime), (row.CreatedAtUtc, row.UpdatedAtUtc));

        using var list = await admin.GetAsync(Programs, Ct);
        var body = await list.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(Key, body, StringComparison.Ordinal);
        var listed = Assert.Single((await list.Content.ReadFromJsonAsync<AffiliateProgramsDto>(Ct))!.Programs, p => p.Name == name);
        Assert.Equal((Template, true, "USD", false, true, true), (listed.Template, listed.HasPostbackKey, listed.Currency, listed.Test, listed.Enabled, listed.Usable));

        var told = app.Bus.Of<AffiliateProgramsChangedIntegrationEvent>().Last();
        Assert.Equal(now, told.AsOfUtc);
        var link = Assert.Single(told.Programs, p => p.Name == name);
        Assert.Equal((Template, "USD", true), (link.Template, link.Currency, link.Enabled));
        Assert.Equal(["US", "GB"], link.Regions);
    }

    [Theory]
    [InlineData("bad_name", "Netflix", "", Template, Key, "USD", "A name is 1 to 64 lower-case letters, digits and hyphens: it's what the network's postback names.")]
    [InlineData("-leading-hyphen", "Netflix", "", Template, Key, "USD", "A name is 1 to 64 lower-case letters, digits and hyphens: it's what the network's postback names.")]
    [InlineData("a-name-that-runs-on-for-more-than-the-sixty-four-characters-a-name-has", "Netflix", "", Template, Key, "USD",
        "A name is 1 to 64 lower-case letters, digits and hyphens: it's what the network's postback names.")]
    [InlineData("Test-Network", "Netflix", "", Template, Key, "USD", "That name is the test network's own.")]
    [InlineData("refused-1", "", "", Template, Key, "USD", "Give at least one service, as where-to-watch names it (or * for all).")]
    [InlineData("refused-2", " , ", "", Template, Key, "USD", "Give at least one service, as where-to-watch names it (or * for all).")]
    [InlineData("refused-3", "Netflix", "USA", Template, Key, "USD", "A region is a two-letter country code.")]
    [InlineData("refused-4", "Netflix", "US,G", Template, Key, "USD", "A region is a two-letter country code.")]
    [InlineData("refused-5", "Netflix", "", Template, Key, "US", "A currency is three letters, like USD.")]
    [InlineData("refused-6", "Netflix", "", Template, Key, "U5D", "A currency is three letters, like USD.")]
    [InlineData("refused-7", "Netflix", "", "http://net.example/c?u={url}&sub={click}", Key, "USD",
        "The link must be an https address, with {url} where the service's link goes and {click} for the click id.")]
    [InlineData("refused-8", "Netflix", "", "net.example/c?u={url}&sub={click}", Key, "USD",
        "The link must be an https address, with {url} where the service's link goes and {click} for the click id.")]
    [InlineData("refused-9", "Netflix", "", "", Key, "USD", "The link must be an https address, with {url} where the service's link goes and {click} for the click id.")]
    [InlineData("refused-10", "Netflix", "", "https://net.example/c?sub={click}", Key, "USD", "The link needs {url}, where the service's own link goes.")]
    [InlineData("refused-11", "Netflix", "", "https://net.example/c?u={url}", Key, "USD",
        "The link needs {click}, the click id the network sends back with a sale: without it no sale can be matched.")]
    [InlineData("refused-12", "Netflix", "", Template, null, "USD", "Give a postback key: the secret the network sends with each sale.")]
    [InlineData("refused-13", "Netflix", "", Template, "   ", "USD", "Give a postback key: the secret the network sends with each sale.")]
    [InlineData("refused-14", "Netflix", "", Template, "fifteen-chars-0", "USD", "A postback key is 16 to 256 characters.")]
    public async Task A_program_that_couldnt_work_is_refused_and_says_why(string name, string services, string regions, string template, string? key,
        string currency, string expected)
    {
        using var refused = await SaveAsync(name, Program(template, key, currency, services: services.Split(','), regions: regions.Split(',')));

        Assert.Equal(expected, await FinancialsApp.ProblemAsync(refused, "program"));
        Assert.Null(await StoredAsync(name.ToLowerInvariant()));
    }

    [Fact]
    public async Task A_link_or_a_key_or_a_service_longer_than_its_column_is_refused()
    {
        var name = NewName();

        using var link = await SaveAsync(name, Program(template: Template + new string('x', 1025 - Template.Length)));
        using var key = await SaveAsync(name, Program(key: new string('k', 257)));
        using var service = await SaveAsync(name, Program(services: [new string('s', 129)]));

        Assert.Equal("The link is at most 1,024 characters.", await FinancialsApp.ProblemAsync(link, "program"));
        Assert.Equal("A postback key is 16 to 256 characters.", await FinancialsApp.ProblemAsync(key, "program"));
        Assert.Equal("Give at least one service, as where-to-watch names it (or * for all).", await FinancialsApp.ProblemAsync(service, "program"));
        Assert.Null(await StoredAsync(name));
    }

    [Theory]
    [InlineData("U1")]
    [InlineData("1!")]
    [InlineData("ÅÄ")]
    public async Task A_region_that_isnt_two_letters_is_refused(string region)
    {
        var name = NewName();

        using var refused = await SaveAsync(name, Program(regions: [region]));

        Assert.Equal("A region is a two-letter country code.", await FinancialsApp.ProblemAsync(refused, "program"));
        Assert.Null(await StoredAsync(name));
    }

    [Fact]
    public async Task The_longest_name_link_and_key_a_program_may_have_are_kept_whole()
    {
        var name = new string('n', 64);
        var template = Template + new string('x', 1024 - Template.Length);
        var key = new string('k', 256);

        using var saved = await SaveAsync(name, Program(template, key, services: ["*"]));

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var row = await StoredAsync(name);
        Assert.Equal((template, key), (row!.Template, row.PostbackKey));
        using var deleted = await admin.DeleteAsync($"{Programs}/{name}", Ct);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
    }

    [Fact]
    public async Task Adding_a_program_under_a_name_that_is_taken_is_refused_and_the_one_there_stays()
    {
        var name = NewName();
        using var first = await SaveAsync(name, Program(isNew: true));

        using var again = await SaveAsync(name, Program(template: "https://other.example/?u={url}&c={click}", isNew: true));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal($"There's a program named {name} already: edit that one, or pick another name.", await FinancialsApp.ProblemAsync(again, "program"));
        Assert.Equal(Template, (await StoredAsync(name))!.Template);
    }

    [Fact]
    public async Task Editing_without_a_key_keeps_the_one_it_has_and_a_new_key_replaces_it()
    {
        var name = NewName();
        var created = app.Time.GetUtcNow().UtcDateTime;
        using var first = await SaveAsync(name, Program());
        app.Time.Advance(TimeSpan.FromMinutes(5));

        using var edited = await SaveAsync(name, Program(template: "https://other.example/?u={url}&c={click}", key: null, enabled: false));
        var kept = await StoredAsync(name);
        using var rekeyed = await SaveAsync(name, Program(key: "another-key-from-the-network"));
        var replaced = await StoredAsync(name);

        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(("https://other.example/?u={url}&c={click}", Key, false), (kept!.Template, kept.PostbackKey, kept.Enabled));
        Assert.Equal((created, created.AddMinutes(5)), (kept.CreatedAtUtc, kept.UpdatedAtUtc));
        Assert.Equal(HttpStatusCode.OK, rekeyed.StatusCode);
        Assert.Equal("another-key-from-the-network", replaced!.PostbackKey);
    }

    [Fact]
    public async Task A_switched_off_program_is_kept_and_shown_as_not_in_use()
    {
        var name = NewName();

        using var saved = await SaveAsync(name, Program(enabled: false));

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var listed = Assert.Single((await FinancialsApp.GetAsync<AffiliateProgramsDto>(admin, Programs)).Programs, p => p.Name == name);
        Assert.Equal((false, false), (listed.Enabled, listed.Usable));
        var link = Assert.Single(app.Bus.Of<AffiliateProgramsChangedIntegrationEvent>().Last().Programs, p => p.Name == name);
        Assert.False(link.Enabled);
    }

    [Fact]
    public async Task A_test_program_keeps_no_link_or_key_of_its_own_and_isnt_usable_where_no_test_network_runs()
    {
        var name = NewName();

        using var saved = await SaveAsync(name, Program(template: "https://ignored.example/?u={url}&c={click}", key: "a-key-that-is-ignored", test: true));

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var row = await StoredAsync(name);
        Assert.Equal(("", null, true), (row!.Template, row.PostbackKey, row.Test));
        var page = await FinancialsApp.GetAsync<AffiliateProgramsDto>(admin, Programs);
        Assert.False(page.TestNetwork);
        var listed = Assert.Single(page.Programs, p => p.Name == name);
        Assert.Equal(("", false, true, false), (listed.Template, listed.HasPostbackKey, listed.Enabled, listed.Usable));
    }

    [Fact]
    public async Task A_test_program_needs_no_link_and_no_key()
    {
        var name = NewName();

        using var saved = await SaveAsync(name, Program(template: null, key: null, test: true));

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.True((await StoredAsync(name))!.Test);
    }

    [Fact]
    public async Task A_test_program_made_live_needs_a_link_and_a_key()
    {
        var name = NewName();
        using var test = await SaveAsync(name, Program(template: null, key: null, test: true));

        using var withoutKey = await SaveAsync(name, Program(key: null));
        using var live = await SaveAsync(name, Program());

        Assert.Equal("Give a postback key: the secret the network sends with each sale.", await FinancialsApp.ProblemAsync(withoutKey, "program"));
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        var row = await StoredAsync(name);
        Assert.Equal((Template, Key, false), (row!.Template, row.PostbackKey, row.Test));
    }

    // --- Deleting -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Deleting_a_program_removes_it_and_tells_the_catalog_and_deleting_it_again_finds_nothing()
    {
        var name = NewName();
        using var saved = await SaveAsync(name, Program());
        app.Bus.Clear();

        using var deleted = await admin.DeleteAsync($"{Programs}/{name.ToUpperInvariant()}", Ct);
        using var again = await admin.DeleteAsync($"{Programs}/{name}", Ct);

        Assert.Equal(name, await FinancialsApp.ReadAsync<string>(deleted));
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Null(await StoredAsync(name));
        var told = Assert.Single(app.Bus.Of<AffiliateProgramsChangedIntegrationEvent>());
        Assert.DoesNotContain(told.Programs, p => p.Name == name);
    }

    // --- Configuration's programs and the test network ----------------------------------------------------------------

    [Fact]
    public async Task Configurations_programs_are_listed_apart_without_their_link_or_key()
    {
        using var list = await admin.GetAsync(Programs, Ct);
        var body = await list.Content.ReadAsStringAsync(Ct);
        var page = (await list.Content.ReadFromJsonAsync<AffiliateProgramsDto>(Ct))!;

        var configured = Assert.Single(page.Others);
        Assert.Equal(("configured-prime", "GBP", true, AffiliateSources.Configuration, false),
            (configured.Name, configured.Currency, configured.Valid, configured.Source, configured.Test));
        Assert.Equal(["Prime Video"], configured.Services);
        Assert.DoesNotContain(page.Programs, p => p.Name == "configured-prime");
        Assert.DoesNotContain("the-configured-programs-key", body, StringComparison.Ordinal);
        Assert.DoesNotContain("prime.example", body, StringComparison.Ordinal);
        Assert.Equal("/financials/api/v1/affiliates/postback/{name}?click={click}&transaction={id}&amount={commission}&key={key}", page.PostbackUrl);
    }

    [Fact]
    public async Task A_program_saved_under_a_configured_ones_name_takes_its_place_until_it_is_deleted()
    {
        using var saved = await SaveAsync("configured-prime", Program(services: ["Prime Video"]));
        var replaced = await FinancialsApp.GetAsync<AffiliateProgramsDto>(admin, Programs);
        using var deleted = await admin.DeleteAsync($"{Programs}/configured-prime", Ct);
        var back = await FinancialsApp.GetAsync<AffiliateProgramsDto>(admin, Programs);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Empty(replaced.Others);
        Assert.Single(replaced.Programs, p => p.Name == "configured-prime");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Single(back.Others, p => p.Name == "configured-prime");
    }

    [Fact]
    public async Task Starter_programs_arent_added_where_no_test_network_runs()
    {
        using var refused = await admin.PostAsync($"{Programs}/starters", null, Ct);

        Assert.Equal("The test network isn't running here, so test programs wouldn't be used.", await FinancialsApp.ProblemAsync(refused, "program"));
        await using var db = app.Context();
        Assert.False(await db.AffiliatePrograms.AnyAsync(p => p.Name == "netflix-test", Ct));
    }
}
