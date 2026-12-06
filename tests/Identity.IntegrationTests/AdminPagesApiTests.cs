using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Identity.API.Apis;
using TvTracker.IntegrationEvents;

namespace Identity.IntegrationTests;

/// <summary>
/// The admin's pages asked over HTTP (<see cref="IdentityApp"/>): the app's branding, which anyone reads and only an
/// admin saves, and the feature flags page, which writes overrides beside a flagd.json of the class's own. Each flags
/// test changes a flag no other test does.
/// </summary>
public sealed class AdminPagesApiTests : IClassFixture<IdentityApp>, IDisposable
{
    private const string Flagd = """
        {
          "flags": {
            "always-on": { "state": "ENABLED", "variants": { "on": true, "off": false }, "defaultVariant": "on", "metadata": { "description": "On for everyone", "name": "Always" } },
            "always-off": { "state": "ENABLED", "variants": { "on": true, "off": false }, "defaultVariant": "off" },
            "for-plans": { "state": "ENABLED", "variants": { "on": true, "off": false }, "defaultVariant": "on" },
            "to-reset": { "state": "ENABLED", "variants": { "on": true, "off": false }, "defaultVariant": "on" },
            "switched-off": { "state": "DISABLED", "variants": { "on": true, "off": false }, "defaultVariant": "on" },
            "untouched": { "state": "ENABLED", "variants": { "on": true, "off": false }, "defaultVariant": "on" }
          }
        }
        """;

    private readonly IdentityApp app;
    private readonly HttpClient admin;
    private readonly HttpClient member;

    public AdminPagesApiTests(IdentityApp app)
    {
        this.app = app;
        admin = app.Admin();
        member = app.ClientFor($"member-{Guid.NewGuid():N}", "Ines");
        var flagd = Path.Combine(app.FlagsDirectory, "flagd.json");
        if (!File.Exists(flagd))
        {
            File.WriteAllText(flagd, Flagd);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        admin.Dispose();
        member.Dispose();
    }

    [Fact]
    public async Task An_admin_saves_the_branding_tidied_and_anyone_reads_it()
    {
        using var saved = await admin.PutAsJsonAsync("/api/v1/admin/branding",
            new BrandingDto("  Couch Log ", "#C2410C", "Couch Log Ltd", " hello@couchlog.test ", "   ", null, "England and Wales"), Ct);

        var expected = new BrandingDto("Couch Log", "#c2410c", "Couch Log Ltd", "hello@couchlog.test", null, null, "England and Wales");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(expected, await saved.Content.ReadFromJsonAsync<BrandingDto>(Ct));
        Assert.Equal(expected, await IdentityApp.GetAsync<BrandingDto>(app.Visitor, "/api/v1/branding"));
    }

    [Fact]
    public async Task Branding_that_doesnt_fit_is_refused_and_says_why()
    {
        var before = await IdentityApp.GetAsync<BrandingDto>(app.Visitor, "/api/v1/branding");
        var blank = new BrandingDto(null, null, null, null, null, null, null);

        using var colour = await admin.PutAsJsonAsync("/api/v1/admin/branding", blank with { AccentColor = "orange" }, Ct);
        using var name = await admin.PutAsJsonAsync("/api/v1/admin/branding", blank with { AppName = new string('a', 41) }, Ct);
        using var email = await admin.PutAsJsonAsync("/api/v1/admin/branding", blank with { ContactEmail = "not an address" }, Ct);

        Assert.Equal("The accent colour is six hex digits after a #, like #c2410c.", await ProblemAsync(colour, "branding"));
        Assert.Equal("The app's name is at most 40 characters.", await ProblemAsync(name, "branding"));
        Assert.Equal("The contact address doesn't look like an email address.", await ProblemAsync(email, "branding"));
        Assert.Equal(before, await IdentityApp.GetAsync<BrandingDto>(app.Visitor, "/api/v1/branding"));
    }

    [Fact]
    public async Task Someone_who_isnt_an_admin_cant_save_the_branding()
    {
        var before = await IdentityApp.GetAsync<BrandingDto>(app.Visitor, "/api/v1/branding");

        using var refused = await member.PutAsJsonAsync("/api/v1/admin/branding", new BrandingDto("Mine Now", null, null, null, null, null, null), Ct);

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(before, await IdentityApp.GetAsync<BrandingDto>(app.Visitor, "/api/v1/branding"));
    }

    [Fact]
    public async Task The_flags_page_lists_what_flagd_json_says_in_key_order()
    {
        var flags = await IdentityApp.GetAsync<List<FlagDto>>(admin, "/api/v1/admin/flags");

        Assert.Equal(flags.Select(f => f.Key).Order(StringComparer.Ordinal), flags.Select(f => f.Key));
        Assert.Equal(new FlagDto("always-on", "On for everyone", true, false, null, true, null, "Always"), Single(flags, "always-on"), FlagComparer.Instance);
        Assert.Equal(new FlagDto("untouched", null, true, false, null, true), Single(flags, "untouched"), FlagComparer.Instance);
        // A flag flagd has disabled is off, whatever its default variant.
        Assert.Equal((false, false), (Single(flags, "switched-off").Default, Single(flags, "switched-off").On));
    }

    [Fact]
    public async Task The_flags_page_isnt_there_for_someone_who_isnt_an_admin()
    {
        using var list = await member.GetAsync("/api/v1/admin/flags", Ct);
        using var set = await member.PutAsJsonAsync("/api/v1/admin/flags/untouched", new SetFlagRequest(false), Ct);

        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, set.StatusCode);
        Assert.Null(Single(await IdentityApp.GetAsync<List<FlagDto>>(admin, "/api/v1/admin/flags"), "untouched").Override);
    }

    [Fact]
    public async Task Turning_a_flag_on_is_an_override_written_beside_flagd_json_which_stays_as_it_was()
    {
        using var set = await admin.PutAsJsonAsync("/api/v1/admin/flags/always-off", new SetFlagRequest(true), Ct);
        var flag = await set.Content.ReadFromJsonAsync<FlagDto>(Ct);

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal((false, (bool?)true, true), (flag!.Default, flag.Override, flag.On));
        var written = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(app.FlagsDirectory, FlagsApi.OverridesFile), Ct))!["flags"]!["always-off"]!;
        Assert.Equal(("ENABLED", "on"), (written["state"]!.GetValue<string>(), written["defaultVariant"]!.GetValue<string>()));
        Assert.Equal($"Turned on on the flags page by {IdentityApp.AdminUsername}", written["metadata"]!["description"]!.GetValue<string>());
        Assert.Equal(Flagd, await File.ReadAllTextAsync(Path.Combine(app.FlagsDirectory, "flagd.json"), Ct));
    }

    [Fact]
    public async Task A_flag_can_be_kept_to_some_plans_and_naming_every_plan_is_the_same_as_naming_none()
    {
        using var some = await admin.PutAsJsonAsync("/api/v1/admin/flags/for-plans", new SetFlagRequest(true, [" Family ", Plans.Plus, "family"]), Ct);
        var limited = await some.Content.ReadFromJsonAsync<FlagDto>(Ct);
        var written = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(app.FlagsDirectory, FlagsApi.OverridesFile), Ct))!["flags"]!["for-plans"]!;
        using var every = await admin.PutAsJsonAsync("/api/v1/admin/flags/for-plans", new SetFlagRequest(true, [.. Plans.All]), Ct);
        var open = await every.Content.ReadFromJsonAsync<FlagDto>(Ct);

        Assert.Equal([Plans.Family, Plans.Plus], limited!.Plans!.Order(StringComparer.Ordinal));
        Assert.True(limited.On);
        Assert.NotNull(written["targeting"]);
        Assert.Null(open!.Plans);
        Assert.Equal((bool?)true, open.Override);
    }

    [Fact]
    public async Task Plans_that_dont_exist_or_none_at_all_are_refused()
    {
        using var unknown = await admin.PutAsJsonAsync("/api/v1/admin/flags/untouched", new SetFlagRequest(true, ["platinum"]), Ct);
        using var none = await admin.PutAsJsonAsync("/api/v1/admin/flags/untouched", new SetFlagRequest(true, []), Ct);

        Assert.Equal($"One or more of: {string.Join(", ", Plans.All)}.", await ProblemAsync(unknown, "plans"));
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Null(Single(await IdentityApp.GetAsync<List<FlagDto>>(admin, "/api/v1/admin/flags"), "untouched").Override);
    }

    [Fact]
    public async Task A_flag_that_isnt_in_flagd_json_cant_be_set()
    {
        using var set = await admin.PutAsJsonAsync("/api/v1/admin/flags/no-such-flag", new SetFlagRequest(true), Ct);

        Assert.Equal(HttpStatusCode.NotFound, set.StatusCode);
        Assert.DoesNotContain(await IdentityApp.GetAsync<List<FlagDto>>(admin, "/api/v1/admin/flags"), f => f.Key == "no-such-flag");
    }

    [Fact]
    public async Task Taking_an_override_away_goes_back_to_what_flagd_json_says()
    {
        using var off = await admin.PutAsJsonAsync("/api/v1/admin/flags/to-reset", new SetFlagRequest(false), Ct);
        var overridden = await off.Content.ReadFromJsonAsync<FlagDto>(Ct);

        using var reset = await admin.PutAsJsonAsync("/api/v1/admin/flags/to-reset", new SetFlagRequest(null), Ct);
        var back = await reset.Content.ReadFromJsonAsync<FlagDto>(Ct);

        Assert.Equal(((bool?)false, false), (overridden!.Override, overridden.On));
        Assert.Equal(((bool?)null, true), (back!.Override, back.On));
        var written = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(app.FlagsDirectory, FlagsApi.OverridesFile), Ct))!["flags"]!.AsObject();
        Assert.False(written.ContainsKey("to-reset"));
    }

    private static FlagDto Single(List<FlagDto> flags, string key) => Assert.Single(flags, f => f.Key == key);

    /// <summary>
    /// The one message a refusal gives under <paramref name="field"/>; fails unless the answer is a 400.
    /// </summary>
    private static async Task<string> ProblemAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>(Ct);
        return Assert.Single(problem!["errors"]![field]!.AsArray())!.GetValue<string>();
    }

    // A record's own equality compares the plans by reference.
    private sealed class FlagComparer : IEqualityComparer<FlagDto>
    {
        public static readonly FlagComparer Instance = new();

        public bool Equals(FlagDto? x, FlagDto? y) =>
            x is not null && y is not null && x with { Plans = null } == y with { Plans = null }
            && (x.Plans ?? []).SequenceEqual(y.Plans ?? []);

        public int GetHashCode(FlagDto obj) => obj.Key.GetHashCode(StringComparison.Ordinal);
    }
}
